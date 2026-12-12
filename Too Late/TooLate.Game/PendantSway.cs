using System;
using Stride.Core.Mathematics;
using Stride.Engine;

namespace TooLate;

/// <summary>
/// Sways a hanging thing (the tutorial hallway's dead bulbs on their cords) in a slow draft. Put it on the entity the
/// thing hangs from: its origin is the pivot at the top and its children swing with it.
/// </summary>
public class PendantSway : SyncScript
{
    /// <summary>Largest swing back and forth (about the X axis), in degrees.</summary>
    public float SwingX { get; set; } = 2.005f;
    /// <summary>Largest swing from side to side (about the Z axis), in degrees.</summary>
    public float SwingZ { get; set; } = 1.26f;
    /// <summary>Speed of the back and forth swing, in radians per second.</summary>
    public float SpeedX { get; set; } = 1.3f;
    /// <summary>Speed of the side to side swing, in radians per second.</summary>
    public float SpeedZ { get; set; } = 0.83f;
    /// <summary>Starting point of the back and forth swing, in radians, so several pendants don't swing in step.</summary>
    public float PhaseX { get; set; }
    /// <summary>Starting point of the side to side swing, in radians.</summary>
    public float PhaseZ { get; set; }

    private Quaternion rest;

    public override void Start() => rest = Entity.Transform.Rotation;

    public override void Update()
    {
        var time = (float)Game.UpdateTime.Total.TotalSeconds;
        Entity.Transform.Rotation =
            Quaternion.RotationX(MathUtil.DegreesToRadians(SwingX) * MathF.Sin(time * SpeedX + PhaseX))
            * Quaternion.RotationZ(MathUtil.DegreesToRadians(SwingZ) * MathF.Sin(time * SpeedZ + PhaseZ))
            * rest;
    }
}
