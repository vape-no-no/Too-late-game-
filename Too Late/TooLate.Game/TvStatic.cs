using System;
using Stride.Audio;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Graphics;
using Stride.Media;
using Stride.Rendering;
using Stride.Rendering.Colors;
using Stride.Rendering.Lights;
using Stride.Rendering.Materials;
using Stride.Rendering.Materials.ComputeColors;

namespace TooLate;

/// <summary>
/// An old TV that switches itself on to a dead channel: black-and-white analog snow with rolling noise bands, a faint
/// flickering cool light on what is in front of it and the hiss of the static, then it switches off again. Put it on
/// the TV's "... Static Screen" child entity, next to the screen's model and an <see cref="AudioEmitterComponent"/>.
/// <see cref="GameManager"/> switches every TV on together (<see cref="TurnOn"/>): now and then in a round, or from the
/// mod menu.
/// </summary>
/// <remarks>
/// The screen model is a thin curved panel just in front of the TV's glass, texture coordinates 0..1 from the top left
/// of the picture; it is hidden while the TV is off. The snow is drawn on the CPU into a small texture shown through an
/// emissive material (the model's first material is replaced when the game starts), redrawn <see cref="FrameRate"/>
/// times a second and every frame while the picture opens or collapses. The light is made at runtime,
/// <see cref="LightDistance"/> in front of the middle of the screen, without shadows. The hiss is the emitter's sound
/// <see cref="SoundName"/>, looped at the TV (3D) and silent while the game is paused (<see cref="GameAudio.Paused"/>).
/// </remarks>
public class TvStatic : SyncScript
{
    // Power on: a bright line opens into the picture, which flares and settles. Power off: the picture collapses into a
    // line, then a dot that fades.
    private const float PowerOnTime = 0.6f;
    private const float CollapseLineTime = 0.09f;
    private const float CollapseDotTime = 0.17f;
    private const float PowerOffTime = 0.45f;
    // The picture's average brightness that counts as "normal" for the light (the snow's mean is about this).
    private const float MeanLevel = 0.28f;

    /// <summary>Width of the snow picture in texels (analog snow is coarse: about 160 x 120 reads right on a small CRT).</summary>
    public int PictureWidth { get; set; } = 160;
    /// <summary>Height of the snow picture in texels (scan lines).</summary>
    public int PictureHeight { get; set; } = 120;
    /// <summary>New snow frames per second.</summary>
    public float FrameRate { get; set; } = 30f;
    /// <summary>Emissive intensity of white snow (it glows in the dark room).</summary>
    public float Brightness { get; set; } = 3f;
    /// <summary>Intensity of the light in front of the screen at the snow's normal brightness.</summary>
    public float LightIntensity { get; set; } = 1.2f;
    /// <summary>Reach (meters) of the light in front of the screen.</summary>
    public float LightRadius { get; set; } = 2.5f;
    /// <summary>
    /// How far (meters) in front of the middle of the screen the light is (far enough that the TV's own front isn't
    /// lit more than the room).
    /// </summary>
    public float LightDistance { get; set; } = 0.6f;
    /// <summary>Color of the screen's light (the cool white of a black-and-white tube).</summary>
    public Color3 LightColor { get; set; } = new(0.74f, 0.84f, 1f);
    /// <summary>Name of the looping hiss in the entity's <see cref="AudioEmitterComponent"/> sounds.</summary>
    public string SoundName { get; set; } = "Static";
    /// <summary>Volume of the hiss, 0 to 1.</summary>
    public float Volume { get; set; } = 1f;
    /// <summary>
    /// Distance (meters) from the TV beyond which the hiss is not heard at all; it fades out over the last 40 % of it
    /// (the 3D sound alone carries through the walls into the other room).
    /// </summary>
    public float HearingRange { get; set; } = 14f;

    private enum Phase { Off, PowerOn, On, PowerOff }

    private ModelComponent screen;
    private Texture texture;
    private Material material;
    private LightComponent light;
    private AudioEmitterSoundController hiss;
    private uint[] pixels;
    private float[] vignette;
    private static readonly uint[] SrgbGray = BuildSrgbGray();
    private uint seed;
    private readonly Random random = new();
    private float pitch = 1f;

    private Phase phase;
    private float phaseTime;   // seconds into the current phase
    private float remaining;   // seconds left before the picture collapses
    private float time;        // seconds the picture has run (drives the rolling bands)
    private float nextFrame;
    private float lastLevel;   // average brightness of the frame on screen
    private Band[] bands = Array.Empty<Band>();
    private float hissLevel;

    private struct Band
    {
        public float Center, Speed, Width, Strength, Smear;
    }

    /// <summary>True from <see cref="TurnOn"/> until the TV is dark again.</summary>
    public bool IsOn => phase != Phase.Off;

    public TvStatic()
    {
        // After GameManager (20), so its switching and this frame's pause state are in before the TV updates.
        Priority = 25;
    }

    public override void Start()
    {
        screen = Entity.Get<ModelComponent>();
        if (screen?.Model == null)
        {
            Log.Error($"TvStatic on \"{Entity.Name}\": needs a ModelComponent with the screen model.");
            return;
        }
        screen.Enabled = false;

        var width = Math.Max(16, PictureWidth);
        var height = Math.Max(16, PictureHeight);
        pixels = new uint[width * height];
        vignette = new float[width * height];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            // A tube is brightest in the middle and falls off toward the corners.
            var u = (x + 0.5f) / width * 2f - 1f;
            var v = (y + 0.5f) / height * 2f - 1f;
            vignette[y * width + x] = MathUtil.Clamp(1f - 0.22f * (u * u + v * v) - 0.18f * u * u * v * v, 0f, 1f);
        }
        seed = (uint)random.Next(1, int.MaxValue);
        texture = Texture.New2D(GraphicsDevice, width, height, PixelFormat.R8G8B8A8_UNorm_SRgb);
        material = Material.New(GraphicsDevice, new MaterialDescriptor
        {
            Attributes =
            {
                // Matte black glass; all of the picture is light.
                Diffuse = new MaterialDiffuseMapFeature(new ComputeColor(new Color4(0.01f, 0.01f, 0.01f, 1f))),
                DiffuseModel = new MaterialDiffuseLambertModelFeature(),
                Emissive = new MaterialEmissiveMapFeature(new ComputeTextureColor(texture)
                {
                    AddressModeU = TextureAddressMode.Clamp,
                    AddressModeV = TextureAddressMode.Clamp,
                    Filtering = TextureFilter.Linear,
                })
                {
                    Intensity = new ComputeFloat(Brightness),
                },
            },
        });
        screen.Materials[0] = material;

        // The light, in front of the middle of the screen (the model looks along +Z).
        var bounds = screen.Model.BoundingBox;
        var lightEntity = new Entity("TV Static Light") { Transform = { Position = bounds.Center + new Vector3(0f, 0f, bounds.Maximum.Z - bounds.Center.Z + LightDistance) } };
        light = new LightComponent
        {
            Type = new LightPoint { Radius = LightRadius, Color = new ColorRgbProvider(LightColor) },
            Intensity = 0f,
            Enabled = false,
        };
        lightEntity.Add(light);
        Entity.AddChild(lightEntity);

        var emitter = Entity.Get<AudioEmitterComponent>();
        if (emitter != null && emitter.Sounds.TryGetValue(SoundName, out var sound) && sound != null)
        {
            hiss = emitter.AttachSound(sound);
            hiss.IsLooping = true;
        }
        else Log.Error($"TvStatic on \"{Entity.Name}\": no sound \"{SoundName}\" in its AudioEmitterComponent.");
        // Each set hisses a little differently, so two TVs in a room don't phase into one.
        pitch = 0.96f + 0.08f * (float)random.NextDouble();
    }

    public override void Cancel()
    {
        texture?.Dispose();
        texture = null;
    }

    /// <summary>
    /// Behind a loading screen: the picture and its light are drawn, silent and still, so their shaders are ready
    /// (<see cref="LoadingTour"/>). Does nothing while the TV is on.
    /// </summary>
    internal bool ShownForLoading
    {
        set
        {
            if (texture == null || IsOn) return;
            screen.Enabled = light.Enabled = value;
        }
    }

    /// <summary>
    /// Switches the TV on for <paramref name="seconds"/>, then it switches itself off. While it is already on, the time
    /// starts over.
    /// </summary>
    public void TurnOn(float seconds)
    {
        if (texture == null) return;
        remaining = Math.Max(seconds, 0f);
        if (phase is Phase.PowerOn or Phase.On) return;
        phase = Phase.PowerOn;
        phaseTime = 0f;
        time = 0f;
        nextFrame = 0f;
        NewBands();
        screen.Enabled = true;
        light.Enabled = true;
        hissLevel = 0f;
        if (hiss != null)
        {
            hiss.Stop();
            hiss.Pitch = pitch;
            hiss.Volume = 0f;
        }
    }

    /// <summary>
    /// Switches the TV off: the picture collapses into a fading dot, or with <paramref name="immediate"/> it is just dark
    /// (the round ended).
    /// </summary>
    public void TurnOff(bool immediate)
    {
        if (phase == Phase.Off) return;
        hiss?.Stop();
        if (immediate || texture == null) SetDark();
        else if (phase != Phase.PowerOff)
        {
            phase = Phase.PowerOff;
            phaseTime = 0f;
        }
    }

    public override void Update()
    {
        if (phase == Phase.Off) return;
        var paused = GameAudio.Paused;
        if (paused)
        {
            if (hiss is { PlayState: PlayState.Playing }) hiss.Pause();
            return; // the picture, the light and the time stand still with the game
        }

        var dt = (float)Game.UpdateTime.Elapsed.TotalSeconds;
        phaseTime += dt;
        time += dt;
        switch (phase)
        {
            case Phase.PowerOn:
                if (phaseTime >= PowerOnTime) phase = Phase.On;
                break;
            case Phase.On:
                remaining -= dt;
                if (remaining <= 0f) TurnOff(immediate: false);
                break;
            case Phase.PowerOff:
                if (phaseTime >= PowerOffTime)
                {
                    SetDark();
                    return;
                }
                break;
        }

        // The picture: new snow FrameRate times a second, every frame while it opens or collapses.
        if (phase != Phase.On || time >= nextFrame)
        {
            nextFrame = time + 1f / Math.Max(FrameRate, 1f);
            lastLevel = DrawFrame();
            texture.SetData(Game.GraphicsContext.CommandList, pixels);
        }

        var flare = Flare();
        material.Passes[0].Parameters.Set(MaterialKeys.EmissiveIntensity, Brightness * flare);
        light.Intensity = LightIntensity * flare * lastLevel / MeanLevel;

        UpdateHiss(dt);
    }

    // ---------------------------------------------------------------------
    private void SetDark()
    {
        phase = Phase.Off;
        screen.Enabled = false;
        light.Enabled = false;
        light.Intensity = 0f;
        hiss?.Stop();
    }

    /// <summary>The hiss: on with the picture (a quick fade in), gone with the power, fading out with distance.</summary>
    private void UpdateHiss(float dt)
    {
        if (hiss == null) return;
        if (phase == Phase.PowerOff)
        {
            if (hiss.PlayState != PlayState.Stopped) hiss.Stop();
            return;
        }
        hissLevel = Math.Min(1f, hissLevel + dt / 0.08f);
        var fade = 1f;
        if (GameAudio.ListenerPosition is { } listener && HearingRange > 0f)
        {
            var distance = Vector3.Distance(listener, Entity.Transform.WorldMatrix.TranslationVector);
            fade = MathUtil.Clamp((HearingRange - distance) / (0.4f * HearingRange), 0f, 1f);
        }
        hiss.Volume = MathUtil.Clamp(Volume * hissLevel * fade, 0f, 1f);
        if (hiss.PlayState != PlayState.Playing) hiss.Play();
    }

    /// <summary>Brightness factor of the picture as a whole: the power-on flare, the collapse to a hot dot, the dot fading.</summary>
    private float Flare()
    {
        switch (phase)
        {
            case Phase.PowerOn:
            {
                // A hot line first, then the opened picture flares and settles over the rest of the warm-up.
                var settle = MathUtil.Clamp((phaseTime - 0.12f) / (PowerOnTime - 0.12f), 0f, 1f);
                return MathUtil.Lerp(2.2f, 1f, MathUtil.SmoothStep(settle));
            }
            case Phase.PowerOff:
                if (phaseTime < CollapseLineTime) return 1f + 1.5f * phaseTime / CollapseLineTime;
                if (phaseTime < CollapseDotTime) return 2.5f;
                var fade = 1f - (phaseTime - CollapseDotTime) / (PowerOffTime - CollapseDotTime);
                return 2.5f * fade * fade;
            default:
                return 1f;
        }
    }

    /// <summary>How far the picture is open (0 = a line or dot, 1 = full), vertically and horizontally.</summary>
    private (float Height, float Width) Openness()
    {
        switch (phase)
        {
            case Phase.PowerOn:
                return (MathUtil.SmoothStep(MathUtil.Clamp((phaseTime - 0.04f) / 0.14f, 0f, 1f)), 1f);
            case Phase.PowerOff:
                if (phaseTime < CollapseLineTime)
                {
                    var t = phaseTime / CollapseLineTime;
                    return (1f - t * t, 1f);
                }
                var w = MathUtil.Clamp((phaseTime - CollapseLineTime) / (CollapseDotTime - CollapseLineTime), 0f, 1f);
                return (0f, 1f - w * w);
            default:
                return (1f, 1f);
        }
    }

    /// <summary>A couple of horizontal noise bands that roll slowly down the picture (the "no signal" sync drift).</summary>
    private void NewBands()
    {
        bands = new Band[1 + random.Next(2)];
        for (var i = 0; i < bands.Length; i++)
        {
            bands[i] = new Band
            {
                Center = (float)random.NextDouble(),
                Speed = 0.05f + 0.12f * (float)random.NextDouble(),
                Width = 0.03f + 0.07f * (float)random.NextDouble(),
                Strength = 0.25f + 0.45f * (float)random.NextDouble(),
                Smear = 0.55f + 0.3f * (float)random.NextDouble(),
            };
        }
    }

    /// <summary>
    /// One frame of snow into <see cref="pixels"/>; returns its average linear brightness (for the light). Every texel is
    /// fresh noise, smeared a little along the line like a real tuner's snow, shaped by the scan lines, the rolling hum
    /// bar and noise bands, the tube's falloff and, while switching, the opening or collapsing picture.
    /// </summary>
    private float DrawFrame()
    {
        var width = texture.Width;
        var height = texture.Height;
        var (openHeight, openWidth) = Openness();
        // Half the lit area in texels, never thinner than a line or a dot.
        var halfRows = Math.Max(openHeight * height * 0.5f, 0.7f);
        var halfColumns = Math.Max(openWidth * width * 0.5f, 1.2f);
        // While collapsed to a line or a dot the beam just glows: the snow washes out toward a flat white.
        var wash = 1f - MathUtil.Clamp(openHeight * 1.5f, 0f, 1f);
        var centerRow = height * 0.5f;
        var centerColumn = width * 0.5f;
        var lineFlicker = 0.1f;
        var sum = 0f;
        var s = seed;

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            var rowDistance = MathF.Abs(y + 0.5f - centerRow);
            if (rowDistance > halfRows + 0.5f)
            {
                Array.Fill(pixels, SrgbGray[0], row, width);
                continue;
            }
            var rowCover = MathUtil.Clamp(halfRows + 0.5f - rowDistance, 0f, 1f);

            var v = (y + 0.5f) / height;
            // The hum bar: a broad, slightly brighter band rolling slowly down the whole picture.
            var gain = 1f + 0.08f * MathF.Sin(MathUtil.TwoPi * (v - time * 0.31f));
            // Each scan line comes out a touch brighter or darker; every other line is the dimmer gap between lines.
            gain *= 1f - lineFlicker + 2f * lineFlicker * Next(ref s);
            if ((y & 1) == 1) gain *= 0.84f;
            var smear = 0.32f;
            foreach (var band in bands)
            {
                var d = v - (band.Center + band.Speed * time) % 1f;
                d -= MathF.Round(d); // wrapped, -0.5..0.5
                var g = MathF.Exp(-(d * d) / (band.Width * band.Width));
                gain *= 1f + band.Strength * g;
                smear = MathUtil.Lerp(smear, band.Smear, g);
            }
            gain *= rowCover;

            var previous = Next(ref s);
            for (var x = 0; x < width; x++)
            {
                var columnDistance = MathF.Abs(x + 0.5f - centerColumn);
                if (columnDistance > halfColumns + 0.5f)
                {
                    pixels[row + x] = SrgbGray[0];
                    continue;
                }
                var columnCover = MathUtil.Clamp(halfColumns + 0.5f - columnDistance, 0f, 1f);
                // Smeared noise, then pushed apart so the snow has deep blacks and sparkling whites.
                var n = MathUtil.Lerp(Next(ref s), previous, smear);
                previous = n;
                var c = MathUtil.Clamp((n - 0.18f) * 1.55f, 0f, 1f);
                var lum = MathUtil.Lerp(c * c, 0.9f, wash) * gain * columnCover * vignette[row + x];
                lum = MathUtil.Clamp(lum, 0f, 1f);
                sum += lum;
                pixels[row + x] = SrgbGray[(int)(lum * (SrgbGray.Length - 1) + 0.5f)];
            }
        }
        seed = s;
        return sum / (width * height);
    }

    /// <summary>xorshift32: a fast, good enough random value 0..1 for noise.</summary>
    private static float Next(ref uint s)
    {
        s ^= s << 13;
        s ^= s >> 17;
        s ^= s << 5;
        return (s >> 8) * (1f / 16777216f);
    }

    /// <summary>Linear brightness 0..1 (1024 steps) to an opaque gray RGBA8 texel in sRGB.</summary>
    private static uint[] BuildSrgbGray()
    {
        var table = new uint[1024];
        for (var i = 0; i < table.Length; i++)
        {
            var linear = i / (float)(table.Length - 1);
            var srgb = linear <= 0.0031308f ? 12.92f * linear : 1.055f * MathF.Pow(linear, 1f / 2.4f) - 0.055f;
            var b = (uint)MathF.Round(MathUtil.Clamp(srgb, 0f, 1f) * 255f);
            table[i] = 0xFF000000u | (b << 16) | (b << 8) | b;
        }
        return table;
    }
}
