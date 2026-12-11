using System;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Graphics;
using Stride.Graphics.GeometricPrimitives;
using Stride.Rendering;
using Stride.Rendering.Colors;
using Stride.Rendering.Lights;
using Stride.Rendering.Materials;
using Stride.Rendering.Materials.ComputeColors;
using Buffer = Stride.Graphics.Buffer;

namespace TooLate;

/// <summary>
/// A ring of glowing LEDs lying flat around the foot of something small (the tutorial's battery) so it stands out in
/// the dark: a low dark band with small red-orange LED domes on it, a glow chasing round them and a small light that
/// lights the object from below. Its entity's origin is the ring's center on the surface it lies on; local +Y is up.
/// </summary>
/// <remarks>
/// Under a centimeter tall and without colliders, so it never hides or blocks what it surrounds. Each LED has its own
/// material so the chase only changes an emissive intensity per frame.
/// </remarks>
internal sealed class LedRing
{
    // Band cross-section: a flattened torus, BandWidth wide and BandHeight tall.
    private const float BandWidth = 0.008f;
    private const float BandHeight = 0.0045f;
    private const float LedRadius = 0.0032f;
    private const float LedSquash = 0.65f;
    private const float LedSpacing = 0.016f;
    // Seconds per turn of the chase, and how quickly the glow fades behind its head (per radian).
    private const float ChasePeriod = 1.8f;
    private const float TailFade = 1.6f;
    private const float Idle = 0.35f;
    // Same red-orange as the sign's lit dots.
    private static readonly Color4 LedColor = new(1f, 0.32f, 0.09f, 1f);
    private static readonly Color3 GlowColor = new(1f, 0.3f, 0.1f);

    private readonly Material[] leds;
    private readonly LightComponent glow;
    private readonly float brightness;
    private readonly float glowIntensity;
    private float time;

    public Entity Entity { get; }

    /// <param name="radius">Radius of the circle of LEDs, in meters.</param>
    /// <param name="brightness">Emissive intensity of an LED at the head of the chase.</param>
    /// <param name="glowIntensity">Intensity of the small light that lights the object inside the ring.</param>
    /// <param name="glowRadius">Reach of that light in meters.</param>
    public LedRing(GraphicsDevice device, float radius, float brightness = 30f, float glowIntensity = 0.03f, float glowRadius = 0.4f)
    {
        this.brightness = brightness;
        this.glowIntensity = glowIntensity;
        Entity = new Entity("LED Ring");

        var band = Material.New(device, new MaterialDescriptor
        {
            Attributes =
            {
                Diffuse = new MaterialDiffuseMapFeature(new ComputeColor(new Color4(0.03f, 0.029f, 0.028f, 1f))),
                DiffuseModel = new MaterialDiffuseLambertModelFeature(),
            },
        });
        // Lifted half a millimeter so its underside never flickers into the table top.
        var bandEntity = new Entity("LED Ring Band")
        {
            Transform = { Position = new Vector3(0f, BandHeight * 0.5f + 0.0005f, 0f), Scale = new Vector3(1f, BandHeight / BandWidth, 1f) },
        };
        bandEntity.Add(new ModelComponent(MakeModel(device, GeometricPrimitive.Torus.New(radius, BandWidth * 0.5f, 48), band)) { IsShadowCaster = false });
        Entity.AddChild(bandEntity);

        var dome = GeometricPrimitive.Sphere.New(LedRadius, 12);
        var count = Math.Clamp((int)MathF.Round(MathUtil.TwoPi * radius / LedSpacing), 16, 24);
        leds = new Material[count];
        for (var i = 0; i < count; i++)
        {
            leds[i] = Material.New(device, new MaterialDescriptor
            {
                Attributes =
                {
                    Diffuse = new MaterialDiffuseMapFeature(new ComputeColor(new Color4(0.05f, 0.012f, 0.008f, 1f))),
                    DiffuseModel = new MaterialDiffuseLambertModelFeature(),
                    Emissive = new MaterialEmissiveMapFeature(new ComputeColor(LedColor)) { Intensity = new ComputeFloat(brightness * Idle) },
                },
            });
            var angle = MathUtil.TwoPi * i / count;
            var led = new Entity("LED")
            {
                Transform =
                {
                    Position = new Vector3(MathF.Cos(angle) * radius, BandHeight + 0.0005f, MathF.Sin(angle) * radius),
                    Scale = new Vector3(1f, LedSquash, 1f),
                },
            };
            led.Add(new ModelComponent(MakeModel(device, dome, leds[i])) { IsShadowCaster = false });
            Entity.AddChild(led);
        }

        // In front of the object (toward +Z, where the player comes from) and just above the ring: a light in the
        // middle would sit inside the object and only light its insides.
        var glowEntity = new Entity("LED Ring Glow") { Transform = { Position = new Vector3(0f, 0.05f, radius * 1.4f) } };
        glow = new LightComponent
        {
            Type = new LightPoint { Radius = glowRadius, Color = new ColorRgbProvider(GlowColor) },
            Intensity = glowIntensity,
        };
        glowEntity.Add(glow);
        Entity.AddChild(glowEntity);
    }

    /// <summary>Animations (chase, flicker); call every frame while it can be seen.</summary>
    public void Update(float dt)
    {
        time += dt;
        // A bright head running round with a fading tail, over a slow breathing of the whole ring.
        var breath = 0.9f + 0.1f * MathF.Sin(time * 2.1f);
        var head = MathUtil.TwoPi * (time / ChasePeriod % 1f);
        for (var i = 0; i < leds.Length; i++)
        {
            var behind = head - MathUtil.TwoPi * i / leds.Length;
            if (behind < 0f) behind += MathUtil.TwoPi;
            var level = Idle + (1f - Idle) * MathF.Exp(-behind * TailFade);
            leds[i].Passes[0].Parameters.Set(MaterialKeys.EmissiveIntensity, brightness * level * breath);
        }
        glow.Intensity = glowIntensity * breath;
    }

    private static Model MakeModel(GraphicsDevice device, GeometricMeshData<VertexPositionNormalTexture> data, Material material)
    {
        var bounds = BoundingBox.FromPoints(Array.ConvertAll(data.Vertices, v => v.Position));
        var mesh = new Mesh
        {
            Draw = new MeshDraw
            {
                PrimitiveType = PrimitiveType.TriangleList,
                DrawCount = data.Indices.Length,
                VertexBuffers = new[]
                {
                    new VertexBufferBinding(Buffer.Vertex.New(device, data.Vertices, GraphicsResourceUsage.Immutable),
                        VertexPositionNormalTexture.Layout, data.Vertices.Length),
                },
                IndexBuffer = new IndexBufferBinding(Buffer.Index.New(device, data.Indices), true, data.Indices.Length),
            },
            BoundingBox = bounds,
            BoundingSphere = BoundingSphere.FromBox(bounds),
            MaterialIndex = 0,
        };
        var model = new Model { BoundingBox = bounds, BoundingSphere = mesh.BoundingSphere };
        model.Meshes.Add(mesh);
        model.Materials.Add(new MaterialInstance(material));
        return model;
    }
}
