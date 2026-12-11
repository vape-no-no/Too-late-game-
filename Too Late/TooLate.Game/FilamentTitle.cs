using System;
using Stride.Core.Mathematics;
using Stride.Graphics;
using Stride.Rendering.Sprites;
using Stride.UI;
using Stride.UI.Controls;
using Stride.UI.Panels;

namespace TooLate;

/// <summary>
/// The "TOO LATE" title of the game over screen: thin letters glowing like the filament of the flashlight's dying bulb.
/// They sputter on, glow hot for a moment, then cool through orange to a dim red ember that stays, breathing and
/// dipping now and then like a loose contact. Drawn as three additive layers of one pre-blurred image (sharp core,
/// glow, wide halo), each tinted by the filament's heat every frame.
/// </summary>
internal sealed class FilamentTitle
{
    /// <summary>Width of the letters on screen, in UI units (the UI is 1280x720).</summary>
    private const float TextWidth = 700f;
    /// <summary>Seconds the bulb sputters before it glows steadily.</summary>
    private const float IgniteTime = 1.2f;
    /// <summary>When the hot filament starts cooling, and how long it takes to become an ember.</summary>
    private const float CoolStart = 2.4f;
    private const float CoolTime = 5f;

    // Light of each layer (core, glow, halo) at heat 0 (ember), 0.5 (cooling) and 1 (hot), linear.
    private static readonly Color3[][] Stages =
    {
        Layer(1f, new Color(190, 60, 20), new Color(255, 170, 90), new Color(255, 236, 200)),
        Layer(0.9f, new Color(150, 35, 10), new Color(255, 100, 25), new Color(255, 150, 50)),
        Layer(0.55f, new Color(110, 20, 5), new Color(230, 60, 10), new Color(255, 100, 20)),
    };

    private readonly ImageElement[] layers = new ImageElement[3]; // core, glow, halo
    private readonly Random random = new();

    private float time;
    // Sputtering while it ignites, then short dips every few seconds.
    private float sputter;
    private float stepLeft;
    private float dipIn;
    private float dipLeft;
    private float dipLevel;

    public UIElement Element { get; }

    /// <param name="source">
    /// The layers as the R (core), G (glow) and B (halo) channels of an uncompressed sRGB color texture; only read here,
    /// the caller may unload it after.
    /// </param>
    public FilamentTitle(GraphicsDevice device, GraphicsContext graphics, Texture source)
    {
        if (source.Format != PixelFormat.R8G8B8A8_UNorm_SRgb)
            throw new InvalidOperationException($"FilamentTitle: the title layers must be an uncompressed sRGB color texture, not {source.Format}.");
        var width = source.Width;
        var height = source.Height;
        var texels = source.GetData<Color>(graphics.CommandList);

        var core = new Color[texels.Length];
        var glow = new Color[texels.Length];
        var halo = new Color[texels.Length];
        int left = width, right = 0, top = height, bottom = 0;
        for (var i = 0; i < texels.Length; i++)
        {
            // Gray light with alpha 0: premultiplied blending adds it to whatever is behind.
            var t = texels[i];
            core[i] = new Color(t.R, t.R, t.R, (byte)0);
            glow[i] = new Color(t.G, t.G, t.G, (byte)0);
            halo[i] = new Color(t.B, t.B, t.B, (byte)0);
            if (t.R < 128) continue; // outside the letters themselves
            var x = i % width;
            var y = i / width;
            left = Math.Min(left, x);
            right = Math.Max(right, x);
            top = Math.Min(top, y);
            bottom = Math.Max(bottom, y);
        }

        // The layout slot is just the letters; the layers are drawn larger, so the glow spills over the lines around.
        var scale = TextWidth / (right - left + 1);
        var spill = new Thickness(-left * scale, -top * scale, -(width - 1 - right) * scale, -(height - 1 - bottom) * scale);
        var grid = new Grid
        {
            Width = TextWidth,
            Height = (bottom - top + 1) * scale,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var data = new[] { core, glow, halo };
        for (var i = layers.Length - 1; i >= 0; i--)
        {
            layers[i] = new ImageElement
            {
                Source = new SpriteFromTexture
                {
                    Texture = Texture.New2D(device, width, height, PixelFormat.R8G8B8A8_UNorm_SRgb, data[i]),
                    IsTransparent = true,
                },
                StretchType = StretchType.Fill,
                Width = width * scale,
                Height = height * scale,
                Margin = spill,
            };
            grid.Children.Add(layers[i]);
        }
        Element = grid;
        Restart();
    }

    /// <summary>Dark again; the next updates light it up from the start.</summary>
    public void Restart()
    {
        time = 0f;
        sputter = 0f;
        stepLeft = 0f;
        dipLeft = 0f;
        dipIn = 3f + 4f * random.NextSingle();
        Update(0f);
    }

    /// <summary>Advances the filament; call every frame while it is on screen.</summary>
    public void Update(float dt)
    {
        time += dt;
        var heat = 1f - SmoothStep(CoolStart, CoolStart + CoolTime, time);
        var power = Power(dt, heat);
        var t = heat * 2f;
        for (var i = 0; i < layers.Length; i++)
        {
            var stages = Stages[i];
            var light = (t < 1f ? Color3.Lerp(stages[0], stages[1], t) : Color3.Lerp(stages[1], stages[2], t - 1f)) * power;
            var tint = new Color3(Math.Min(light.R, 1f), Math.Min(light.G, 1f), Math.Min(light.B, 1f)).ToSRgb();
            layers[i].Color = new Color(tint.R, tint.G, tint.B, 1f);
        }
    }

    /// <summary>How much of the filament's light gets through right now (0..1).</summary>
    private float Power(float dt, float heat)
    {
        if (time < IgniteTime)
        {
            // The bulb sputters on: random flashes, more and more of them.
            stepLeft -= dt;
            if (stepLeft <= 0f)
            {
                stepLeft = 0.04f + 0.08f * random.NextSingle();
                var on = random.NextSingle() < 0.3f + 0.65f * time / IgniteTime;
                sputter = on ? 0.4f + 0.6f * random.NextSingle() : 0f;
            }
            return sputter;
        }

        if (dipLeft > 0f)
        {
            dipLeft -= dt;
            return dipLevel;
        }
        dipIn -= dt;
        if (dipIn <= 0f)
        {
            dipIn = 3f + 4f * random.NextSingle();
            dipLeft = 0.05f + 0.2f * random.NextSingle();
            dipLevel = 0.3f + 0.4f * random.NextSingle();
        }

        // A faint shimmer while hot; once cooled, the ember breathes slowly.
        var shimmer = 1f - 0.03f * MathF.Sin(time * 31f) * MathF.Sin(time * 17f);
        var breath = 1f - (1f - heat) * 0.18f * (0.5f + 0.5f * MathF.Sin(time * 2.1f));
        return shimmer * breath;
    }

    /// <summary>One layer's light at the three heats; <paramref name="weight"/> is the layer's share of the glow.</summary>
    private static Color3[] Layer(float weight, Color ember, Color cooling, Color hot) => new[]
    {
        ember.ToColor3().ToLinear() * (weight * 0.55f),
        cooling.ToColor3().ToLinear() * (weight * 0.8f),
        hot.ToColor3().ToLinear() * (weight * 1.15f),
    };

    private static float SmoothStep(float from, float to, float x)
    {
        var t = MathUtil.Clamp((x - from) / (to - from), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}
