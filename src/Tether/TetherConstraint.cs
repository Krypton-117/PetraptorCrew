using System;
using System.Reflection;
using FarseerPhysics.Dynamics;
using HarmonyLib;
using Microsoft.Xna.Framework;
using static PetraptorCrew.TetherRules;

namespace PetraptorCrew;

// One sample per world step. No persistent joint, transform correction or velocity setter.
// Both the client and the standalone Farseer bench use this exact solver.
internal readonly struct TetherConstraint
{
    // The single-argument Step forwards to this overload. Hook the actual non-inlined step once.
    internal static MethodInfo StepMethod => AccessTools.DeclaredMethod(typeof(World), nameof(World.Step),
        new[] { typeof(float), typeof(SolverIterations).MakeByRefType() });

    // Local Farseer Island.Solve integrates accumulated force, gravity and then damping.
    // Read only. The private field is specific to the pinned game/engine version.
    private static readonly AccessTools.FieldRef<Body, Vector2> Force = AccessTools.FieldRefAccess<Body, Vector2>("_force");
    private const float MaxDeltaV = 64f; // Ragdoll's per-axis speed guard, also bound exceptional impulses.
    private readonly Body a, b;
    private readonly float dt, invA, invB;
    private readonly Vector2 delta, localA, localB, relative;
    internal readonly Vector2 Direction;
    internal readonly float Distance, Predicted;

    private static Vector2 Predict(Body body, float dt, out float response)
    {
        float damping = Math.Clamp(1f - dt * body.LinearDamping, 0f, 1f);
        response = damping / body.Mass;
        Vector2 gravity = body.IgnoreGravity ? Vector2.Zero : body.World.Gravity * body.GravityScale;
        return (body.LinearVelocity + dt * (gravity + Force(body) / body.Mass)) * damping;
    }

    internal TetherConstraint(Body a, Body b, TetherFrame frameA, TetherFrame frameB, float dt)
    {
        this.a = a;
        this.b = b;
        this.dt = dt;
        delta = frameB.World(b.Position) - frameA.World(a.Position);
        Distance = delta.Length();
        Direction = Distance > .001f ? delta / Distance : Vector2.Zero;
        localA = Predict(a, dt, out invA);
        localB = Predict(b, dt, out invB);
        relative = frameB.Speed(localB) - frameA.Speed(localA);
        Predicted = (delta + relative * dt).Length();
    }

    internal readonly struct Result
    {
        internal readonly float PullForce, Drag, ImpulseA, ImpulseB, Before, After;
        internal readonly bool TakingUp;
        internal Result(float pull, float drag, float impulseA, float impulseB, float before, float after, bool takingUp)
        {
            TakingUp = takingUp;
            PullForce = pull; Drag = drag; ImpulseA = impulseA; ImpulseB = impulseB;
            Before = before; After = after;
        }
    }

    internal Result Solve(ref float paidMetres, float target, float metresPerUnit, bool blocked, bool powered,
        Result previous, bool towing, bool rescue)
    {
        float oldPaid = paidMetres;
        paidMetres = Reel(oldPaid, target, dt, blocked, powered);
        float paid = paidMetres / metresPerUnit;
        if (Distance <= .001f || (Distance < paid && Predicted <= paid)) return default;
        // A commanded reel can finish taking up its lag even after the spool reaches
        // target. No command is inferred just from loading a stretched line.
        float stretch = Distance - paid;
        bool takingUp = stretch > .0001f && (paidMetres < oldPaid || previous.TakingUp && target <= paidMetres);
        float before = Vector2.Dot(relative, Direction);
        if (blocked) return Brake(paid, before, takingUp);

        // Closest admissible relative step on the length disk. Using the predicted normal
        // includes tangential curvature. For existing extension we can redirect at most
        // half of incoming separation (also capped at reel speed) into closing motion.
        // At rest there is no such budget, regardless of the size of the old error.
        float recover = Math.Min(Rate, Math.Max(0, before) * .5f);
        float excess = Predicted - Math.Max(Distance - dt * recover, paid);
        float response = invA + invB;
        if (response <= 0f) return default;
        float impulse = excess > 0 ? Math.Min(excess / (dt * response), MaxDeltaV * Math.Min(a.Mass, b.Mass)) : 0;
        Vector2 j = impulse > 0 ? (delta + dt * relative) * (impulse / Predicted) : Vector2.Zero;
        float radial = before - Vector2.Dot(j, Direction) * response;

        // Only an explicit reel command may do positive work. Bound it independently
        // of the limit impulse. A passive or blocked cable cannot launch a resting pair.
        float pull = 0;
        if (powered && takingUp)
        {
            float speedError = radial + Math.Min(Rate, stretch / dt);
            float ceiling = Math.Max(0f, speedError) / (dt * response);
            pull = Math.Min(Pull(stretch, speedError, a.Mass, b.Mass, previous.PullForce, dt), ceiling);
        }
        if (impulse > 0)
        {
            a.ApplyLinearImpulse(j);
            b.ApplyLinearImpulse(-j);
        }
        if (pull > 0)
        {
            a.ApplyForce(Direction * pull, a.WorldCenter);
            b.ApplyForce(-Direction * pull, b.WorldCenter);
        }
        // Resistance sees the remaining outward motion, including the winch. It cannot
        // reverse a stopped pet. E5 never discounts the impulse or the reaction force.
        float outA = -Vector2.Dot(localA + invA * (j + dt * pull * Direction), Direction);
        float drag = Burden(outA, a.Mass, pull + impulse / dt, towing, rescue);
        if (drag > 0) a.ApplyForce(Direction * drag, a.WorldCenter);
        return new Result(pull, drag, impulse, impulse, before, radial - dt * (pull * response + drag * invA), takingUp);
    }

    private Result Brake(float paid, float before, bool takingUp)
    {
        // A wall cannot tow either body. Only remove its own outward speed, in its own
        // moving frame. The other end, even an immovable or unconscious one, gets no share.
        float outA = Math.Max(0, -Vector2.Dot(localA, Direction));
        float outB = Math.Max(0, Vector2.Dot(localB, Direction));
        float total = outA + outB;
        float fraction = 1f;
        if (Distance < paid && total > 0)
            fraction = Math.Clamp((before - (paid - Distance) / dt) / total, 0f, 1f);
        Vector2 stopA = Direction * (outA * fraction), stopB = -Direction * (outB * fraction);

        // A tangent in an Euler step is a chord error of order dt². Project only that
        // residual, using each body's own contribution. Never brake an idle endpoint.
        Vector2 next = delta + dt * (relative + stopB - stopA);
        float length = next.Length();
        float limit = Math.Max(Distance, paid);
        if (length > limit)
        {
            var normal = next / length;
            float roomA = Math.Max(0, -Vector2.Dot(localA + stopA, normal));
            float roomB = Math.Max(0, Vector2.Dot(localB + stopB, normal));
            if (roomA + roomB > 0)
            {
                float share = Math.Min(1, (length - limit) / (dt * (roomA + roomB)));
                stopA += normal * (share * roomA);
                stopB -= normal * (share * roomB);
            }
        }
        Vector2 jA = BrakeImpulse(stopA, invA, a.Mass), jB = BrakeImpulse(stopB, invB, b.Mass);
        if (jA != Vector2.Zero) a.ApplyLinearImpulse(jA);
        if (jB != Vector2.Zero) b.ApplyLinearImpulse(jB);
        return new Result(0, 0, jA.Length(), jB.Length(), before,
            before + Vector2.Dot(jB * invB - jA * invA, Direction), takingUp);
    }

    private static Vector2 BrakeImpulse(Vector2 stop, float response, float mass)
    {
        float speed = stop.Length();
        if (!(speed > 0 && response > 0)) return Vector2.Zero;
        return stop * Math.Min(1f / response, MaxDeltaV * mass / speed);
    }
}
