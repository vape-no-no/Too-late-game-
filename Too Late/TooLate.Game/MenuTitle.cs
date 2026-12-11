using System;
using Stride.Core.Mathematics;
using Stride.Graphics;
using Stride.Rendering.Sprites;
using Stride.UI;
using Stride.UI.Controls;

namespace TooLate;

/// <summary>
/// The main menu title: "TOO LATE" in worn paint, in the dark, visible only where a hand-held flashlight beam sweeping
/// over it hits it. The beam is its own light, separate from the flashlight lying on the floor behind the menu: it
/// searches back and forth across the words, trembles like a hand and stutters on its own now and then.
/// Each frame the lit image is computed on the CPU from the paint mask and uploaded to a dynamic texture.
/// </summary>
internal sealed class MenuTitle
{
    /// <summary>Width of the title on screen, in UI units (the UI is 1280x720).</summary>
    private const float DisplayWidth = 720f;
    /// <summary>Radius of the beam's bright hotspot, relative to the title's height.</summary>
    private const float HotspotRadius = 0.78f;
    /// <summary>Outer edge of the dim spill around the hotspot, in hotspot radii; beyond it the paint is unlit.</summary>
    private const float SpillEnd = 2.1f;
    /// <summary>Brightest point of the beam profile (its center), the top of the color table.</summary>
    private const float MaxLight = 1.1f;
    private const int ProfileSize = 512;
    private const int ColorSize = 1024;

    private static readonly Color3 Paint = new Color(214, 206, 188).ToColor3().ToLinear();
    private static readonly Color3 BeamColor = new(1f, 0.9f, 0.74f);

    private readonly GraphicsContext graphics;
    private readonly Texture texture;
    private readonly int width;
    private readonly int height;
    // Painted texels in row order: position and paint coverage (0..1).
    private readonly int[] paintIndex;
    private readonly ushort[] paintX;
    private readonly ushort[] paintY;
    private readonly float[] paintCoverage;
    private readonly Color[] pixels;
    /// <summary>Beam brightness by squared distance from its center (in hotspot radii), 0..<see cref="SpillEnd"/>².</summary>
    private readonly float[] profile = new float[ProfileSize];
    /// <summary>Lit paint by light amount 0..<see cref="MaxLight"/>: premultiplied, sRGB encoded.</summary>
    private readonly Color[] colors = new Color[ColorSize];
    private readonly Random random = new();

    private float time;
    // The beam's own flicker: steady, then every few seconds a short stutter of random dips.
    private float level = 1f;
    private float steadyLeft = 2.5f;
    private float stutterLeft;
    private float stutterStep;

    public UIElement Element { get; }

    /// <param name="mask">Paint coverage, uncompressed grayscale (R8); only read here, the caller may unload it after.</param>
    public MenuTitle(GraphicsDevice device, GraphicsContext graphics, Texture mask)
    {
        if (mask.Format != PixelFormat.R8_UNorm)
            throw new InvalidOperationException($"MenuTitle: the title mask must be an uncompressed grayscale texture, not {mask.Format}.");
        this.graphics = graphics;
        width = mask.Width;
        height = mask.Height;
        var coverage = mask.GetData<byte>(graphics.CommandList);

        var count = 0;
        foreach (var c in coverage) if (c != 0) count++;
        paintIndex = new int[count];
        paintX = new ushort[count];
        paintY = new ushort[count];
        paintCoverage = new float[count];
        for (int i = 0, n = 0; i < coverage.Length; i++)
        {
            if (coverage[i] == 0) continue;
            paintIndex[n] = i;
            paintX[n] = (ushort)(i % width);
            paintY[n] = (ushort)(i / width);
            paintCoverage[n++] = coverage[i] / 255f;
        }

        for (var i = 0; i < ProfileSize; i++) profile[i] = Profile(MathF.Sqrt(i * SpillEnd * SpillEnd / (ProfileSize - 1)));
        for (var i = 0; i < ColorSize; i++)
        {
            var light = i * MaxLight / (ColorSize - 1);
            var rgb = (Paint * BeamColor * light).ToSRgb();
            // Unlit paint is not drawn at all (the dark behind it shows), partly lit paint fades in.
            colors[i] = new Color(rgb.R, rgb.G, rgb.B, Math.Min(1f, light * 1.6f));
        }

        pixels = new Color[width * height];
        texture = Texture.New2D(device, width, height, PixelFormat.R8G8B8A8_UNorm_SRgb, TextureFlags.ShaderResource, 1,
            GraphicsResourceUsage.Dynamic);
        Element = new ImageElement
        {
            Source = new SpriteFromTexture { Texture = texture, IsTransparent = true },
            StretchType = StretchType.Fill,
            Width = DisplayWidth,
            Height = DisplayWidth * height / width,
        };
        Update(0f);
    }

    /// <summary>Moves the beam and redraws the title; call every frame while it is on screen.</summary>
    public void Update(float dt)
    {
        time += dt;
        UpdateLevel(dt);
        var t = time;

        // Searching sweep across the words (slowing at the ends), a vertical bob and a slight hand tremor; the beam
        // widens as it moves off to the side, as if held in front of the middle of the title.
        var u = 0.5f + 0.4f * MathF.Sin(0.62f * t + 0.5f * MathF.Sin(0.21f * t)) + 0.035f * MathF.Sin(1.7f * t + 1.3f)
                + 0.004f * (MathF.Sin(23f * t) + MathF.Sin(31.7f * t + 2f));
        var v = 0.5f + 0.16f * MathF.Sin(0.83f * t + 1f) + 0.05f * MathF.Sin(2.3f * t)
                + 0.02f * (MathF.Sin(27.3f * t + 1f) + MathF.Sin(19.1f * t));
        var radius = HotspotRadius * height * (1f + 0.07f * MathF.Sin(0.37f * t + 2f));
        var side = MathF.Abs(u - 0.5f) * 2f;
        var radiusX = radius * (1.08f + 0.3f * side * side);

        var cx = u * width;
        var cy = v * height;
        var sx = 1f / (radiusX * radiusX);
        var sy = 1f / (radius * radius);
        var end = SpillEnd * SpillEnd;
        var toProfile = (ProfileSize - 1) / end;
        var toColor = (ColorSize - 1) * level / MaxLight;
        for (var n = 0; n < paintIndex.Length; n++)
        {
            var dx = paintX[n] - cx;
            var dy = paintY[n] - cy;
            var r2 = dx * dx * sx + dy * dy * sy;
            pixels[paintIndex[n]] = r2 >= end ? default
                : colors[(int)(profile[(int)(r2 * toProfile)] * paintCoverage[n] * toColor)];
        }
        texture.SetData(graphics.CommandList, pixels);
    }

    private void UpdateLevel(float dt)
    {
        if (stutterLeft > 0f)
        {
            stutterLeft -= dt;
            stutterStep -= dt;
            if (stutterLeft <= 0f)
            {
                level = 1f;
                steadyLeft = 3.5f + 4.5f * random.NextSingle();
            }
            else if (stutterStep <= 0f)
            {
                stutterStep = 0.03f + 0.06f * random.NextSingle();
                level = random.NextSingle() < 0.3f ? 0f : 0.15f + 0.6f * random.NextSingle();
            }
            return;
        }

        steadyLeft -= dt;
        // A tired battery: never quite steady.
        level = 0.94f + 0.06f * MathF.Sin(time * 7.3f) * MathF.Sin(time * 2.9f);
        if (steadyLeft > 0f) return;
        stutterLeft = 0.25f + 0.55f * random.NextSingle();
        stutterStep = 0f;
    }

    /// <summary>Beam brightness at distance <paramref name="r"/> from its center, in hotspot radii.</summary>
    private static float Profile(float r)
    {
        var hotspot = 1f - SmoothStep(0.82f, 1.02f, r);
        var ring = 1f + 0.2f * MathF.Exp(-MathF.Pow((r - 0.88f) / 0.07f, 2f)); // reflector ring at the hotspot edge
        var falloff = 0.8f + 0.2f * MathUtil.Clamp(1f - r * r, 0f, 1f);
        var spill = 0.09f * (1f - SmoothStep(1f, SpillEnd, r));
        return hotspot * ring * falloff + spill;
    }

    private static float SmoothStep(float from, float to, float x)
    {
        var t = MathUtil.Clamp((x - from) / (to - from), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}
