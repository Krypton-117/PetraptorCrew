using Microsoft.Xna.Framework;

namespace PetraptorCrew;

// Submarine translation relative to hidden physics space. All fields use simulation units.
internal readonly struct TetherFrame
{
    private readonly Vector2 offset, velocity;
    internal TetherFrame(Vector2 offset, Vector2 velocity)
    {
        this.offset = offset;
        this.velocity = velocity;
    }
    internal Vector2 World(Vector2 local) => local + offset;
    internal Vector2 Speed(Vector2 local) => local + velocity;
    internal Vector2 Local(Vector2 world) => world - offset;
}
