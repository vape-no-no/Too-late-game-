using System;
using System.Collections.Generic;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Rendering;
using Stride.Rendering.Materials;
using Stride.Rendering.Materials.ComputeColors;

namespace TooLate;

/// <summary>
/// A ring of glowing LEDs lying flat around the foot of something small (the tutorial's battery) so it stands out in
/// the dark: a glow chases round the LEDs over a slow breathing of the whole ring, and a small light (<see cref="Glow"/>)
/// lights the object from below. Put it on the ring's entity: its origin is the ring's center on the surface it lies
/// on, local +Y up.
/// </summary>
/// <remarks>
/// Every child entity with a model, except <see cref="Band"/>, is an LED; when the game starts they are spread evenly
/// round a circle of <see cref="Radius"/> (in child order, the order of the chase) and each gets its own copy of the
/// LED material so the chase only changes an emissive intensity per frame.
/// </remarks>
public class LedRing : SyncScript
{
    // The band model's radius; the band is scaled to the ring's Radius.
    private const float BandRadius = 0.05f;
    private static readonly Color4 LedDiffuse = new(0.05f, 0.012f, 0.008f, 1f);
    // Same red-orange as the sign's lit dots.
    private static readonly Color4 LedColor = new(1f, 0.32f, 0.09f, 1f);

    /// <summary>Radius of the circle of LEDs, in meters.</summary>
    public float Radius { get; set; } = 0.05f;
    /// <summary>Emissive intensity of an LED at the head of the chase.</summary>
    public float Brightness { get; set; } = 30f;
    /// <summary>Brightness of the LEDs away from the chase, relative to <see cref="Brightness"/>.</summary>
    public float IdleLevel { get; set; } = 0.35f;
    /// <summary>Seconds per turn of the chase.</summary>
    public float ChasePeriod { get; set; } = 1.8f;
    /// <summary>How quickly the glow fades behind the head of the chase (per radian).</summary>
    public float TailFade { get; set; } = 1.6f;
    /// <summary>Intensity of the <see cref="Glow"/> light, before the ring's breathing.</summary>
    public float GlowIntensity { get; set; } = 0.03f;
    /// <summary>The dark band the LEDs sit on; scaled to <see cref="Radius"/>.</summary>
    public Entity Band { get; set; }
    /// <summary>Entity with the small light that lights the object inside the ring.</summary>
    public Entity Glow { get; set; }

    private readonly List<Material> leds = new();
    private LightComponent glow;

    public override void Start()
    {
        if (Band != null) Band.Transform.Scale = new Vector3(Radius / BandRadius, 1f, Radius / BandRadius);
        glow = Glow?.Get<LightComponent>();

        var children = new List<Entity>();
        foreach (var child in Entity.Transform.Children)
            if (child.Entity != Band && child.Entity.Get<ModelComponent>() != null) children.Add(child.Entity);
        for (var i = 0; i < children.Count; i++)
        {
            var angle = MathUtil.TwoPi * i / children.Count;
            var transform = children[i].Transform;
            transform.Position = new Vector3(MathF.Cos(angle) * Radius, transform.Position.Y, MathF.Sin(angle) * Radius);
            var material = Material.New(GraphicsDevice, new MaterialDescriptor
            {
                Attributes =
                {
                    Diffuse = new MaterialDiffuseMapFeature(new ComputeColor(LedDiffuse)),
                    DiffuseModel = new MaterialDiffuseLambertModelFeature(),
                    Emissive = new MaterialEmissiveMapFeature(new ComputeColor(LedColor)) { Intensity = new ComputeFloat(Brightness * IdleLevel) },
                },
            });
            children[i].Get<ModelComponent>().Materials[0] = material;
            leds.Add(material);
        }
    }

    public override void Update()
    {
        var time = (float)Game.UpdateTime.Total.TotalSeconds;
        // A bright head running round with a fading tail, over a slow breathing of the whole ring.
        var breath = 0.9f + 0.1f * MathF.Sin(time * 2.1f);
        var head = MathUtil.TwoPi * (time / ChasePeriod % 1f);
        for (var i = 0; i < leds.Count; i++)
        {
            var behind = head - MathUtil.TwoPi * i / leds.Count;
            if (behind < 0f) behind += MathUtil.TwoPi;
            var level = IdleLevel + (1f - IdleLevel) * MathF.Exp(-behind * TailFade);
            leds[i].Passes[0].Parameters.Set(MaterialKeys.EmissiveIntensity, Brightness * level * breath);
        }
        if (glow != null) glow.Intensity = GlowIntensity * breath;
    }
}
