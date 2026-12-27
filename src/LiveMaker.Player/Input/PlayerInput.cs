using System.Numerics;

namespace LiveMaker.Player;

public sealed record PlayerInput(Vector2 Mouse, bool MouseInside, bool LeftPressed, bool LeftReleased, bool RightPressed,
    float Wheel, IReadOnlyList<int> PressedKeys, IReadOnlyList<int> ReleasedKeys, IReadOnlyList<int> DownKeys, string Text, string Composition, int CompositionCursor,
    bool RightDown = false, bool RightReleased = false);
