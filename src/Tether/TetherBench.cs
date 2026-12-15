#if TETHER_BENCH
using System;
using FarseerPhysics;
using HarmonyLib;
using FarseerPhysics.Dynamics;
using Microsoft.Xna.Framework;
using static PetraptorCrew.TetherRules;
namespace PetraptorCrew;

public static class TetherBench
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }
    private static void Close(float actual, float expected, string reason) =>
        Check(Math.Abs(actual - expected) < .0001f, $"{reason} actual={actual} expected={expected}");

    private const float Dt = 1f / 60f;

    // Historical control: Tick applied a spring before both animations wrote locomotion.
    private static float Legacy(bool wall)
    {
        var w = new World(Vector2.Zero);
        var a = w.CreateCircle(.2f, 1, Vector2.Zero, BodyType.Dynamic);
        var b = w.CreateCircle(.2f, 1, new Vector2(4, 0), BodyType.Dynamic);
        a.Mass = 40; b.Mass = 80;
        Body door = w.CreateRectangle(.2f, 2, 1, new Vector2(2,0));
        door.Enabled = wall;
        float pull = 0;
        for (int i = 0; i < 120; i++)
        {
            bool hit = w.RayCast(a.Position, b.Position).Exists(f => f.Body == door);
            pull = hit ? 0 : Pull(b.Position.X - a.Position.X - 4, b.LinearVelocity.X - a.LinearVelocity.X,
                a.Mass, b.Mass, pull, Dt);
            a.ApplyForce(new Vector2(pull, 0), a.WorldCenter);
            b.ApplyForce(new Vector2(-pull, 0), b.WorldCenter);
            a.LinearVelocity = new Vector2(-4, 0);
            b.LinearVelocity = new Vector2(4, 0);
            w.Step(Dt);
        }
        return Vector2.Distance(a.Position, b.Position);
    }

    public static string Run()
    {
        float oldFree = Legacy(false), oldBlocked = Legacy(true);
        Check(oldFree > 19 && oldBlocked > 19.99f, "expected the old implementation to exceed 4 m");
        for (int mask = 0; mask < 16; mask++)
            Check(CanIssue((mask&1)!=0, (mask&2)!=0, (mask&4)!=0, (mask&8)!=0) == (mask == 1), "single mint ticket");
        Check(Decide(true, true, false, true, false, false) == Transfer.Direct, "switch hands");
        Check(Decide(true, false, true, false, true, false) == Transfer.Direct, "give");
        Check(Decide(true, false, true, true, true, false) == Transfer.Reject, "second tether");
        Check(Decide(true, false, true, false, false, false) == Transfer.Reject, "too far");
        Check(Decide(true, false, false, false, true, false) == Transfer.Reject, "ineligible recipient");
        Check(Decide(false, true, true, false, true, false) == Transfer.Reject, "invalid actor");
        Check(Decide(true, false, false, false, true, true) == Transfer.Recall, "nested return");
        Check(CheckIds("pet1", "h1", "pet1", "h1", false, true) == Binding.Wait, "delayed pet register");
        Check(CheckIds("pet1", "h1", "pet1", "", true, false) == Binding.Wait, "delayed control owner");
        Check(CheckIds("pet1", "h1", "pet1", "h1", true, true) == Binding.Bind, "stable ids");
        Check(CheckIds("pet1", "h1", "pet1", "h2", true, true) == Binding.Reject, "wrong human");
        Check(CheckIds("pet1", "h1", "pet2", "h1", true, true) == Binding.Reject, "wrong dragon");
        Close(Target(3.25f), 3.5f, "step");
        Close(Target(-1), 2, "min"); Close(Target(999), 8, "max");
        Close(ReadLength("NaN"), 8, "corrupt"); Close(ReadLength("4.375"), 4.375f, "saved paid length");
        Close(Reel(5, 2, 0, false, true), 5, "pause");
        Close(Reel(5, 2, 1, false, false), 5, "both incapacitated");
        Close(Reel(5, 2, 1, true, true), 5, "blocked");
        Close(Reel(5, 8, 1, true, true), 7, "blocked payout");
        Close(Pull(-1, 500, 10, 100, 900, 1), 0, "slack");
        Close(Pull(1, -100, 10, 100, 0, 1), 0, "no compression");
        Close(Pull(400, 400, 1000, 1000, 5000, 1), 1800, "force ceiling");
        var baseline = Burden(2, 50, 800, true, false);
        var rescue = Burden(2, 50, 800, true, true);
        Close(baseline, 160, "tow"); Close(rescue, baseline / 2, "rescue");
        Close(Burden(-2, 50, 800, true, true), 0, "never add energy");
        Close(Burden(2, 50, 800, false, true), 0, "passive");
        Close(Burden(2, 50, 20, true, true), 3.5f, "rescue at cap");
        // Distinct hidden physics spaces, same pair of world points on a 3-4-5 triangle.
        var boatA = new TetherFrame(new Vector2(1100, -100), new Vector2(3, 0));
        var boatB = new TetherFrame(new Vector2(-425, 30), new Vector2(-2, 0));
        TetherFrame sea = default;
        Vector2 p = boatA.World(new Vector2(-1000, 150));
        Vector2 q = boatB.World(new Vector2(528, 24));
        Close(Vector2.Distance(p, q), 5, "two boats");
        Close(Vector2.Distance(p, sea.World(new Vector2(103, 54))), 5, "boat to sea");
        Close(Vector2.Distance(boatA.Local(p), boatA.Local(q)), 5, "same boat ray");
        Close(Vector2.Distance(boatB.Local(p), boatB.Local(q)), 5, "opposite boat ray");
        Close((boatA.Speed(new Vector2(2,0)) - boatB.Speed(new Vector2(7,0))).Length(), 0, "co-moving boats");
        Close((sea.Speed(Vector2.Zero) - boatA.Speed(Vector2.Zero)).Length(), 3, "current relative to boat");
        var h = new Harmony("ptc.tether.isolated.bench");
        h.Patch(TetherConstraint.StepMethod, prefix: new HarmonyMethod(typeof(TetherBench), nameof(BeforeStep)) { priority = Priority.Last });
        try
        {
            return FormattableString.Invariant($"Legacy 120 steps free={oldFree:F5}m wall={oldBlocked:F5}m\n") +
                Active(false) + Active(true) + Tow(true) + Tow(false) +
                BrakeTests() + Sweep() + MovementTests() + PoweredInput() + ReelTests() + StressTests() + FrameTest() +
                FormattableString.Invariant($"PASS Farseer 60Hz rules+controller E5={baseline:F1}->{rescue:F1}N hookCalls={calls}");
        }
        finally { h.UnpatchSelf(); }
    }

    private static Rig current;
    private static int calls;
    private static void BeforeStep(World __instance, float __0)
    {
        var r = current;
        if (r == null || r.W != __instance) return;
        calls++;
        r.Blocked = r.W.RayCast(r.A.Position, r.B.Position).Exists(f => f.Body == r.Door);
        var solver = new TetherConstraint(r.A, r.B, r.FrameA, r.FrameB, __0);
        r.Last = solver.Solve(ref r.Paid, r.Target, 1, r.Blocked, r.Powered, r.Last, r.Towing, r.Rescue);
    }

    private sealed class Rig
    {
        internal readonly World W = new World(Vector2.Zero);
        internal readonly Body A, B, Door;
        internal TetherFrame FrameA, FrameB;
        internal TetherConstraint.Result Last;
        internal bool Blocked, Powered = true, Towing, Rescue;
        internal float Paid, Target;
        internal float Span => Vector2.Distance(FrameA.World(A.Position), FrameB.World(B.Position));
        internal float Energy => .5f * (A.Mass * A.LinearVelocity.LengthSquared() + B.Mass * B.LinearVelocity.LengthSquared());
        internal Vector2 Momentum => A.Mass * A.LinearVelocity + B.Mass * B.LinearVelocity;

        internal Rig(float distance = 4, float paid = 4, bool wall = false)
        {
            Paid = Target = paid;
            A = W.CreateCircle(.2f, 1, Vector2.Zero, BodyType.Dynamic);
            B = W.CreateCircle(.2f, 1, new Vector2(distance, 0), BodyType.Dynamic);
            A.Mass = 40; B.Mass = 80;
            Door = W.CreateRectangle(.2f, 2, 1, new Vector2(distance / 2, 0));
            Door.Enabled = wall;
        }

        internal void Step()
        {
            int count = calls;
            current = this;
            try { W.Step(Dt); }
            finally { current = null; }
            Check(calls == count + 1, "missing or duplicate step hook");
        }
    }

    private static string Active(bool wall)
    {
        var r = new Rig(wall: wall);
        float peak = 0, two = 0, maxEnergy = 0, error = 0;
        for (int i = 0; i < 1200; i++)
        {
            // Full rewrite on every step, including both ends. This is test input only.
            r.A.LinearVelocity = new Vector2(-4, 0);
            r.B.LinearVelocity = new Vector2(4, 0);
            var momentum = r.Momentum;
            float energy = r.Energy;
            r.Step();
            Check(r.Blocked == wall && r.Last.ImpulseA > 0 && r.Last.ImpulseB > 0, "active limit");
            Check(r.Energy <= energy + .001f && r.Last.PullForce == 0, "limit added energy");
            if (!wall) error = Math.Max(error, (r.Momentum - momentum).Length());
            else Check(r.A.LinearVelocity.Length() + r.B.LinearVelocity.Length() < .0001f, "wall tow");
            if (i == 119) two = r.Span;
            peak = Math.Max(peak, r.Span);
            maxEnergy = Math.Max(maxEnergy, r.Energy);
        }
        Check(peak < 4.001f && error < .001f, $"active wall={wall} peak={peak} dp={error}");
        return FormattableString.Invariant($"Active wall={wall} 2s={two:F6}m 20sMax={peak:F6}m KE=960->{maxEnergy:F4}J") +
            (wall ? "\n" : FormattableString.Invariant($" momentumError={error:G4}\n"));
    }

    private static string Tow(bool pet)
    {
        var r = new Rig(3.95f);
        float peak = 0;
        for (int i = 0; i < 600; i++)
        {
            if (pet) r.A.LinearVelocity = new Vector2(-4,0);
            else r.B.LinearVelocity = new Vector2(4,0);
            float energy = r.Energy;
            r.Step();
            Check(r.Energy <= energy + .01f, "unpowered tow gained energy");
            peak = Math.Max(peak, r.Span);
        }
        float travel = pet ? 3.95f - r.B.Position.X : r.A.Position.X;
        Check(peak <= 4.001f && travel > 35, $"tow peak={peak} travel={travel}");
        return FormattableString.Invariant($"Tow driver={(pet ? "A" : "B")} 10sMax={peak:F6}m passiveTravel={travel:F4}m\n");
    }

    private static string BrakeTests()
    {
        var r = new Rig(3.98f, 4, true);
        r.A.LinearVelocity = new Vector2(-4, 0);
        r.Step();
        Close(r.Span, 4, "use remaining slack");
        Close(r.B.LinearVelocity.Length(), 0, "no reaction through a wall");
        r.A.LinearVelocity = new Vector2(-4, 3);
        r.Step();
        Vector2 sliding = r.A.LinearVelocity;
        Check(sliding.X >= -.0001f && sliding.Y > 2.999f && r.Last.ImpulseB == 0, $"slide {sliding}");
        r = new Rig(wall: true);
        r.A.LinearVelocity = new Vector2(2,0);
        r.B.LinearVelocity = new Vector2(-1,0);
        r.Step();
        Close(r.A.LinearVelocity.X, 2, "inward A"); Close(r.B.LinearVelocity.X,-1,"inward B");
        r = new Rig(6, 4, true);
        r.A.LinearVelocity = new Vector2(-3,0);
        r.Step();
        Close(r.Span, 6, "existing stretch cannot grow or snap back through wall");
        r.Target = 8;
        r.Step();
        Close(r.Paid, 4 + Rate * Dt, "wall payout");
        r = new Rig(2, 4);
        r.A.LinearVelocity = new Vector2(-3, 1);
        r.Step();
        Close(r.A.LinearVelocity.X, -3, "slack velocity");
        Close(r.Last.ImpulseA + r.Last.ImpulseB + r.Last.PullForce + r.Last.Drag, 0, "slack");
        r = new Rig(6, 4) { Powered = false, Target = 2 };
        for (int i = 0; i < 120; i++) r.Step();
        Close(r.Paid, 4, "disabled winch"); Close(r.Energy, 0, "disabled pair launch");
        return FormattableString.Invariant($"Wall (-4,3)->({sliding.X:F5},{sliding.Y:F5})m/s inward=(2,-1) idleKE={r.Energy:F4}J slack=0\n");
    }

    private static string Sweep()
    {
        // Deterministic passive, 2-D coverage. Include pre-existing stretch and slack
        // crossings. Compare the actual engine state before and after each full step.
        var random = new Random(1204);
        float Sample(float range) => (float)(random.NextDouble() * 2 - 1) * range;
        float gain = 0, drift = 0, momentum = 0;
        int samples = 0;
        foreach (bool wall in new[] { false, true })
        {
            var r = new Rig(wall: wall) { Powered = false };
            for (int i = 0; i < 1024; i++)
            {
                r.A.Position = Vector2.Zero;
                r.B.Position = new Vector2(4 + Sample(.15f), 0);
                r.A.Mass = 55 + Sample(45);
                r.B.Mass = 100 + Sample(90);
                r.A.LinearVelocity = new Vector2(Sample(9), Sample(8));
                r.B.LinearVelocity = new Vector2(Sample(9), Sample(8));
                float ke = r.Energy, limit = Math.Max(r.Paid, r.Span);
                var p = r.Momentum;
                r.Step();
                Check(r.Blocked == wall, "sweep obstruction");
                gain = Math.Max(gain, r.Energy - ke);
                drift = Math.Max(drift, r.Span - limit);
                if (!wall) momentum = Math.Max(momentum, (r.Momentum - p).Length());
                samples++;
            }
        }
        Check(gain < .005f && drift < .00001f && momentum < .001f, $"passive gain={gain} drift={drift} dp={momentum}");
        return FormattableString.Invariant($"Passive samples={samples} maxGain={gain:G4}J maxOver={drift:G4}m momentumError={momentum:G4}\n");
    }

    private static string MovementTests()
    {
        float groundPeak = 0, swimPeak = 0, tangentPeak = 0;
        foreach (bool wall in new[] { false, true })
        {
            var ground = new Rig(wall: wall);
            ground.W.Gravity = new Vector2(0, -9.81f);
            ground.W.CreateRectangle(200, .2f, 1, new Vector2(0,-.3f));
            var swim = new Rig(wall: wall);
            var turn = new Rig(wall: wall);
            turn.A.Mass = turn.B.Mass = 60;
            for (int i = 0; i < 600; i++)
            {
                ground.A.LinearVelocity = new Vector2(-4, ground.A.LinearVelocity.Y);
                ground.B.LinearVelocity = new Vector2(4, ground.B.LinearVelocity.Y);
                ground.Step();
                groundPeak = Math.Max(groundPeak, ground.Span);
                swim.A.LinearVelocity = Vector2.Lerp(swim.A.LinearVelocity, new Vector2(-4,0), .5f);
                swim.B.LinearVelocity = Vector2.Lerp(swim.B.LinearVelocity, new Vector2(4,0), .5f);
                swim.Step();
                swimPeak = Math.Max(swimPeak, swim.Span);
                var axis = Vector2.Normalize(turn.B.Position - turn.A.Position);
                var tangent = new Vector2(-axis.Y, axis.X);
                turn.A.LinearVelocity = -3 * tangent;
                turn.B.LinearVelocity = 3 * tangent;
                float energy = turn.Energy;
                turn.Step();
                Check(turn.Blocked == wall && turn.Energy <= energy + .001f, "tangential sweep energy");
                Check(Vector2.Dot(turn.B.LinearVelocity, tangent) > 2.998f, "tangential freedom");
                tangentPeak = Math.Max(tangentPeak, turn.Span);
            }
        }
        Check(Math.Max(groundPeak, Math.Max(swimPeak, tangentPeak)) < 4.002f,
            $"motion ground={groundPeak} swim={swimPeak} tangent={tangentPeak}");
        return FormattableString.Invariant($"Motion 10sMax ground={groundPeak:F6}m swim={swimPeak:F6}m tangent={tangentPeak:F6}m\n");
    }

    private static string PoweredInput()
    {
        float peak = 0;
        foreach (bool wall in new[] { false, true })
        {
            var r = new Rig(wall: wall);
            r.A.LinearDamping = .7f; r.B.LinearDamping = .3f;
            for (int i = 0; i < 600; i++)
            {
                r.A.LinearVelocity = new Vector2(-3,0);
                r.B.LinearVelocity = new Vector2(3,0);
                r.A.ApplyForce(new Vector2(-900,0));
                r.B.ApplyForce(new Vector2(800,0));
                r.Step();
                peak = Math.Max(peak, r.Span);
            }
        }
        Check(peak < 4.001f, $"sustained external force peak={peak}");
        var regular = new Rig { Towing = true };
        var rescue = new Rig { Towing = true, Rescue = true };
        foreach (var rig in new[] { regular, rescue })
        {
            rig.A.LinearVelocity = new Vector2(-4,0);
            rig.Step();
        }
        Close(regular.Last.ImpulseA, rescue.Last.ImpulseA, "E5 changed impulse");
        Close(rescue.Last.Drag, regular.Last.Drag / 2, "E5 applied drag");
        Check(rescue.Last.Drag > 0 && rescue.Energy > regular.Energy, "E5 physical response");
        return FormattableString.Invariant($"Drive+forces+damping 10sMax={peak:F6}m E5drag={regular.Last.Drag:F3}->{rescue.Last.Drag:F3}N\n");
    }

    private static string ReelTests()
    {
        var r = new Rig(8, 8, true) { Target = 2 };
        float peak = 0, error = 0, atTarget = 0;
        for (int i = 0; i < 420; i++)
        {
            if (i == 60) r.Door.Enabled = false;
            r.Step();
            if (i < 60) { Check(r.Blocked, "wall"); Close(r.Paid, 8, "blocked reel"); Close(r.Energy, 0, "blocked motor"); }
            if (i == 119) Close(r.Paid, 6, "one second");
            if (i == 179) Close(r.Paid, 4, "two seconds");
            if (i == 239) { Close(r.Paid, 2, "three seconds"); atTarget = r.Span; }
            peak = Math.Max(peak, r.Last.PullForce);
            error = Math.Max(error, r.Momentum.Length());
        }
        Check(peak > 0 && peak <= 800.01f && error < .01f && r.Span <= 2.01f, $"reel {r.Span}, peak={peak}, dp={error}");
        Check(r.A.Position.X > 0 && r.B.Position.X < 8 && r.A.Position.X < r.B.Position.X, "bidirectional winch");
        return FormattableString.Invariant($"Reel blocked=60 paid={r.Paid:F4}m span3s={atTarget:F4}m span6s={r.Span:F4}m peak={peak:F4}N momentumError={error:G5}\n");
    }

    private static string StressTests()
    {
        // Continue walking out at both ends during and after take-up. Shut the door
        // in mid-stroke. It must not transmit the motor, even on the first blocked step.
        var r = new Rig(8, 8) { Target = 2 };
        r.A.Mass = r.B.Mass = 60;
        float peakOver = 0, atTarget = 0;
        for (int i = 0; i < 420; i++)
        {
            if (i == 60) r.Door.Enabled = true;
            if (i == 120) r.Door.Enabled = false;
            r.A.LinearVelocity = new Vector2(-4,0);
            r.B.LinearVelocity = new Vector2(4,0);
            float before = r.Energy;
            r.Step();
            if (i >= 60 && i < 120)
            {
                Check(r.Blocked && r.Last.PullForce == 0, "door closed during reel");
                Close(r.Paid, 6, "door froze winch");
                Close(r.Energy, 0, "door moved an endpoint");
            }
            Check(r.Energy <= before + .001f, "reel increased active energy");
            if (i == 239) atTarget = r.Span;
            peakOver = Math.Max(peakOver, r.Span - r.Paid);
        }
        var idle = new Rig(6, 4);
        for (int i = 0; i < 60; i++) idle.Step();
        Check(peakOver < .01f && idle.Energy == 0, $"active reel error={peakOver} spanAt2={atTarget} final={r.Span} idle={idle.Energy}J");
        // Ground locomotion can also replace both horizontal speeds with zero every step.
        var held = new Rig(8, 8) { Target = 2 };
        int steps = 0;
        while (steps < 1800 && held.Span > 2.005f)
        {
            held.A.LinearVelocity = held.B.LinearVelocity = Vector2.Zero;
            held.Step();
            steps++;
        }
        Check(held.Span <= 2.005f && steps >= 180, $"stalled winch span={held.Span} at {steps}");
        return FormattableString.Invariant($"Active reel+door peakOver={peakOver:F6}m span={atTarget:F6}m staticOverlengthKE={idle.Energy:G5}J held={held.Span:F5}m@{steps}steps\n");
    }

    private static string FrameTest()
    {
        var r = new Rig(104, 4);
        float peak = 0;
        for (int i = 0; i < 600; i++)
        {
            void SetFrames(float t)
            {
                r.FrameA = new TetherFrame(new Vector2(100 + 3*t, 0), new Vector2(3, 0));
                r.FrameB = new TetherFrame(new Vector2(-2*t, 0), new Vector2(-2, 0));
            }
            SetFrames(i * Dt);
            r.A.LinearVelocity = new Vector2(-7,0);
            r.B.LinearVelocity = new Vector2(6,0);
            r.Step();
            SetFrames((i+1) * Dt);
            peak = Math.Max(peak, r.Span);
        }
        Check(peak < 4.002f, $"moving frames {peak}");
        return FormattableString.Invariant($"Cross-frame 10sMax={peak:F6}m\n");
    }
}
#endif
