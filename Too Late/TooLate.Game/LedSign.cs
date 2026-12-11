using System;
using System.Collections.Generic;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Rendering.Colors;
using Stride.Rendering.Lights;
using Stride.Rendering.Materials;
using Stride.Rendering.Materials.ComputeColors;

namespace TooLate;

/// <summary>
/// An LED dot-matrix sign like a shop's message board: lines of glowing 5x7 text (lines too long for the panel scroll as
/// a marquee) over a row of chevrons chasing down at whatever is below it, in a dark metal housing, with a small red
/// light so the sign tints what it points at. Its entity's origin is the panel's center; the lit face looks along +Z.
/// </summary>
/// <remarks>
/// The dots are drawn on the CPU into a texture shown through an emissive material, redrawn only when a dot changes
/// (the marquee and chevrons step a dozen times a second). Every mip level is drawn directly, down to one texel per dot,
/// so the grid stays a steady glow from far away instead of shimmering.
/// </remarks>
internal sealed class LedSign
{
    // Texels per dot at full resolution; Mips levels take it down to one texel per dot.
    private const int DotTexels = 8;
    private const int Mips = 4;
    private const int GlyphRows = 7;
    private const int Margin = 1;
    private const int LineGap = 2;
    // Two chevrons stacked in the arrow rows (3 rows each, one apart), 7 dots wide.
    private const int ArrowRows = 7;
    private const int ArrowArm = 3;
    private const int ChevronRows = 3;
    // Columns of blank between the end of a scrolling line and its next pass.
    private const int ScrollGap = 18;
    private const float ScrollSpeed = 13f;
    private const float ArrowStep = 0.13f;
    // Brightness of the lit levels: text is full, the chevrons fade out behind the lit one.
    private static readonly float[] Levels = { 0f, 0.2f, 0.42f, 0.7f, 1f };
    private static readonly byte[] ChevronTrail = { 4, 2, 1 };
    private const byte Full = 4;
    // Dot diameter relative to the pitch.
    private const float DotSize = 0.78f;
    private static readonly Color3 HotColor = new(1f, 0.26f, 0.06f);
    private static readonly Color3 EdgeColor = new(0.8f, 0.05f, 0.01f);
    // An unlit LED behind its red lens: just enough to show the grid in the dark.
    private static readonly Color3 UnlitColor = new(0.006f, 0.0007f, 0.0003f);
    private static readonly Color3 GlowColor = new(1f, 0.22f, 0.06f);

    private static readonly Dictionary<char, byte[]> Font = BuildFont();

    private readonly GraphicsContext graphics;
    private readonly Texture texture;
    private readonly Material faceMaterial;
    private readonly LightComponent glow;
    private readonly int columns;
    private readonly int rows;
    private readonly bool arrows;
    private readonly float brightness;
    private readonly float glowIntensity;
    private readonly byte[] dots;
    private readonly byte[] shown;
    private readonly Color[][] pixels = new Color[Mips][];
    private readonly Color[][] sprites = new Color[Levels.Length * Mips][];
    private readonly int[] deadDots;
    private readonly Random random = new(7);
    private List<byte[]> lines = new();
    private float time;
    private float nextDropout = 3f;
    private float dropoutEnd;
    private int dropoutColumn, dropoutRow, dropoutWidth, dropoutHeight;
    private float nextDip = 5f;
    private float dipEnd;

    public Entity Entity { get; }

    /// <param name="width">Panel width in meters.</param>
    /// <param name="height">Panel height in meters.</param>
    /// <param name="arrows">Reserves the bottom rows for chevrons chasing down at what is below the sign.</param>
    /// <param name="dotPitch">
    /// Meters between dots; 0 fits two lines of text (and the chevrons) to the height, so the width sets how many
    /// characters fit without scrolling (105 dots for "THIS IS THE BATTERY").
    /// </param>
    /// <param name="brightness">Emissive intensity of a fully lit dot.</param>
    /// <param name="glowIntensity">Intensity of the red light in front of the panel that tints what is below it.</param>
    /// <param name="glowRadius">Reach of that light in meters.</param>
    /// <param name="hangLength">Length of the two rods the sign hangs from (to the ceiling); 0 for a wall-mounted sign.</param>
    public LedSign(GraphicsDevice device, GraphicsContext graphics, float width, float height, bool arrows = true,
        float dotPitch = 0f, float brightness = 6f, float glowIntensity = 0.7f, float glowRadius = 1.5f, float hangLength = 0f)
    {
        this.graphics = graphics;
        this.arrows = arrows;
        this.brightness = brightness;
        this.glowIntensity = glowIntensity;

        var neededRows = 2 * Margin + 2 * GlyphRows + LineGap + (arrows ? LineGap + ArrowRows : 0);
        var pitch = dotPitch > 0f ? dotPitch : height / neededRows;
        rows = Math.Max(GlyphRows, (int)(height / pitch + 0.01f));
        columns = Math.Max(1, (int)MathF.Round(width / pitch));
        dots = new byte[rows * columns];
        shown = new byte[rows * columns];
        Array.Fill(shown, byte.MaxValue);

        // A couple of dead LEDs and a weak one, as on any board that has hung somewhere for years.
        var wear = new Random(1234);
        deadDots = new int[3];
        for (var i = 0; i < deadDots.Length; i++) deadDots[i] = wear.Next(dots.Length);

        for (var m = 0; m < Mips; m++)
        {
            var cell = DotTexels >> m;
            pixels[m] = new Color[columns * cell * rows * cell];
            for (var level = 0; level < Levels.Length; level++) sprites[level * Mips + m] = DotSprite(cell, Levels[level]);
        }
        texture = Texture.New2D(device, columns * DotTexels, rows * DotTexels, Mips, PixelFormat.R8G8B8A8_UNorm_SRgb);

        Entity = new Entity("LED Sign");
        var housing = Material.New(device, new MaterialDescriptor
        {
            Attributes =
            {
                Diffuse = new MaterialDiffuseMapFeature(new ComputeColor(new Color4(0.035f, 0.034f, 0.033f, 1f))),
                DiffuseModel = new MaterialDiffuseLambertModelFeature(),
            },
        });
        var screws = Material.New(device, new MaterialDescriptor
        {
            Attributes =
            {
                Diffuse = new MaterialDiffuseMapFeature(new ComputeColor(new Color4(0.09f, 0.085f, 0.08f, 1f))),
                DiffuseModel = new MaterialDiffuseLambertModelFeature(),
            },
        });
        // The texture covers the face exactly: the face box's world-aligned UVs run 0..width, 0..height from the top left.
        faceMaterial = Material.New(device, new MaterialDescriptor
        {
            Attributes =
            {
                Diffuse = new MaterialDiffuseMapFeature(new ComputeColor(new Color4(0.012f, 0.008f, 0.008f, 1f))),
                DiffuseModel = new MaterialDiffuseLambertModelFeature(),
                Emissive = new MaterialEmissiveMapFeature(new ComputeTextureColor(texture)
                {
                    Scale = new Vector2(1f / width, 1f / height),
                    AddressModeU = TextureAddressMode.Clamp,
                    AddressModeV = TextureAddressMode.Clamp,
                    Filtering = TextureFilter.Anisotropic,
                })
                {
                    Intensity = new ComputeFloat(brightness),
                },
            },
        });

        const float faceDepth = 0.01f;
        const float border = 0.03f;
        const float depth = 0.07f;
        const float lip = 0.025f;
        var face = new Entity("LED Face") { Transform = { Position = new Vector3(0f, 0f, -faceDepth * 0.5f) } };
        face.Add(new ModelComponent(LevelBuilder.BoxModel(device, new Vector3(width, height, faceDepth), faceMaterial,
            uvOrigin: new Vector3(width * 0.5f, -height * 0.5f, 0f))));
        Entity.AddChild(face);

        // Back box, then a bezel standing a little proud of the face (slightly larger so their sides never coincide).
        var outer = new Vector2(width + 2f * border, height + 2f * border);
        Entity.AddChild(LevelBuilder.Box(device, "LED Housing", new Vector3(0f, 0f, -faceDepth - depth * 0.5f),
            new Vector3(outer.X, outer.Y, depth), housing, collider: false));
        var bezel = border + 0.002f;
        var lipZ = 0.012f - lip * 0.5f;
        Entity.AddChild(LevelBuilder.Box(device, "LED Bezel Top", new Vector3(0f, (height + bezel) * 0.5f, lipZ),
            new Vector3(width + 2f * bezel, bezel, lip), housing, collider: false));
        Entity.AddChild(LevelBuilder.Box(device, "LED Bezel Bottom", new Vector3(0f, -(height + bezel) * 0.5f, lipZ),
            new Vector3(width + 2f * bezel, bezel, lip), housing, collider: false));
        Entity.AddChild(LevelBuilder.Box(device, "LED Bezel Left", new Vector3(-(width + bezel) * 0.5f, 0f, lipZ),
            new Vector3(bezel, height, lip), housing, collider: false));
        Entity.AddChild(LevelBuilder.Box(device, "LED Bezel Right", new Vector3((width + bezel) * 0.5f, 0f, lipZ),
            new Vector3(bezel, height, lip), housing, collider: false));
        for (var i = 0; i < 4; i++)
        {
            var corner = new Vector3((i % 2 == 0 ? -1f : 1f) * (width + bezel) * 0.5f, (i < 2 ? -1f : 1f) * (height + bezel) * 0.5f, 0.014f);
            Entity.AddChild(LevelBuilder.Box(device, "LED Screw", corner, new Vector3(0.009f, 0.009f, 0.004f), screws, collider: false));
        }
        if (hangLength > 0f)
        {
            for (var side = -1; side <= 1; side += 2)
            {
                var rod = new Vector3(side * (width * 0.5f - 0.12f), outer.Y * 0.5f + hangLength * 0.5f, -faceDepth - depth * 0.5f);
                Entity.AddChild(LevelBuilder.Box(device, "LED Hanger", rod, new Vector3(0.008f, hangLength, 0.008f), screws, collider: false));
            }
        }

        var glowEntity = new Entity("LED Glow") { Transform = { Position = new Vector3(0f, -height * 0.5f - 0.15f, 0.2f) } };
        glow = new LightComponent
        {
            Type = new LightPoint { Radius = glowRadius, Color = new ColorRgbProvider(GlowColor) },
            Intensity = glowIntensity,
        };
        glowEntity.Add(glow);
        Entity.AddChild(glowEntity);

        Redraw();
    }

    /// <summary>Text shown on the sign, one string per line; lower case shows as upper case.</summary>
    public void SetLines(params string[] text)
    {
        lines = new List<byte[]>(text.Length);
        foreach (var line in text) lines.Add(Render(line));
        Redraw();
    }

    /// <summary>Animations (scrolling, arrows, flicker); call every frame while it can be seen.</summary>
    public void Update(float dt)
    {
        time += dt;
        Flicker();
        Redraw();
    }

    // Draws the dots and uploads them when any dot changed.
    private void Redraw()
    {
        Compose();
        if (dots.AsSpan().SequenceEqual(shown)) return;
        dots.CopyTo(shown, 0);
        for (var m = 0; m < Mips; m++)
        {
            var cell = DotTexels >> m;
            var stride = columns * cell;
            var target = pixels[m];
            for (var r = 0; r < rows; r++)
            {
                for (var c = 0; c < columns; c++)
                {
                    var sprite = sprites[dots[r * columns + c] * Mips + m];
                    var start = r * cell * stride + c * cell;
                    for (var y = 0; y < cell; y++) sprite.AsSpan(y * cell, cell).CopyTo(target.AsSpan(start + y * stride, cell));
                }
            }
            texture.SetData(graphics.CommandList, target, 0, m);
        }
    }

    private void Compose()
    {
        Array.Clear(dots);
        var textBottom = rows - Margin - (arrows ? LineGap + ArrowRows : 0);
        var block = lines.Count * GlyphRows + Math.Max(0, lines.Count - 1) * LineGap;
        var top = Margin + Math.Max(0, (textBottom - Margin - block) / 2);
        var scroll = (int)(time * ScrollSpeed);
        foreach (var line in lines)
        {
            if (top + GlyphRows > textBottom) break;
            if (line.Length <= columns - 2 * Margin)
            {
                var left = (columns - line.Length) / 2;
                for (var x = 0; x < line.Length; x++) Column(left + x, top, line[x]);
            }
            else
            {
                // Marquee: enters from the right, leaves to the left, and comes round again after a gap.
                var period = line.Length + ScrollGap;
                for (var c = 0; c < columns; c++)
                {
                    var x = (c + scroll) % period;
                    if (x < line.Length) Column(c, top, line[x]);
                }
            }
            top += GlyphRows + LineGap;
        }

        if (arrows)
        {
            // Sequential chase like a road sign's arrows: the top chevron flashes, then the one below, each fading out
            // behind, then a dark beat. Fixed shapes, so a glance at any moment shows clean v shapes.
            var arrowTop = rows - Margin - ArrowRows;
            var chevrons = (ArrowRows + 1) / (ChevronRows + 1);
            var step = (int)(time / ArrowStep) % (chevrons + ChevronTrail.Length);
            var count = Math.Max(1, (columns / 36) | 1);
            for (var i = 0; i < chevrons; i++)
            {
                var age = step - i;
                if (age < 0 || age >= ChevronTrail.Length) continue;
                var level = ChevronTrail[age];
                for (var a = 0; a < count; a++)
                {
                    var center = columns * (2 * a + 1) / (2 * count);
                    for (var dx = -ArrowArm; dx <= ArrowArm; dx++)
                    {
                        var c = center + dx;
                        if (c < 0 || c >= columns) continue;
                        for (var j = 0; j < ChevronRows; j++)
                        {
                            var k = ArrowArm - j - Math.Abs(dx);
                            if (k is 0 or 1) dots[(arrowTop + i * (ChevronRows + 1) + j) * columns + c] = level;
                        }
                    }
                }
            }
        }

        foreach (var dead in deadDots) dots[dead] = 0;
        if (time < dropoutEnd)
        {
            for (var r = dropoutRow; r < Math.Min(rows, dropoutRow + dropoutHeight); r++)
            for (var c = dropoutColumn; c < Math.Min(columns, dropoutColumn + dropoutWidth); c++)
                dots[r * columns + c] = 0;
        }
    }

    private void Column(int c, int top, byte bits)
    {
        if (c < 0 || c >= columns) return;
        for (var r = 0; r < GlyphRows; r++)
            if ((bits & (1 << r)) != 0) dots[(top + r) * columns + c] = Full;
    }

    // A faint unsteady supply: slight wavering, now and then a short dip of the whole board, and a few dots dropping out.
    private void Flicker()
    {
        if (time >= nextDropout)
        {
            dropoutEnd = time + 0.06f + 0.18f * random.NextSingle();
            nextDropout = time + 2f + 5f * random.NextSingle();
            dropoutWidth = 1 + random.Next(3);
            dropoutHeight = 1 + random.Next(4);
            dropoutColumn = random.Next(columns);
            dropoutRow = random.Next(rows);
        }
        if (time >= nextDip)
        {
            dipEnd = time + 0.04f + 0.06f * random.NextSingle();
            nextDip = time + 3f + 6f * random.NextSingle();
        }
        var level = 1f + 0.02f * MathF.Sin(time * 47f) + 0.015f * MathF.Sin(time * 13.3f + 1f);
        if (time < dipEnd) level *= 0.8f;
        faceMaterial.Passes[0].Parameters.Set(MaterialKeys.EmissiveIntensity, brightness * level);
        glow.Intensity = glowIntensity * level;
    }

    /// <summary>A line of text as dot columns (bit r = row r from the top), one blank column between characters.</summary>
    private static byte[] Render(string text)
    {
        var columns = new List<byte>(text.Length * 6);
        foreach (var ch in text)
        {
            if (columns.Count > 0) columns.Add(0);
            if (!Font.TryGetValue(char.ToUpperInvariant(ch), out var glyph)) glyph = Font['?'];
            columns.AddRange(glyph);
        }
        return columns.ToArray();
    }

    // One dot of a given brightness (0 = unlit) in a cell of cell x cell texels, supersampled so the small mips are
    // true averages of the round dot rather than aliased.
    private static Color[] DotSprite(int cell, float level)
    {
        var sprite = new Color[cell * cell];
        var samples = Math.Max(4, 16 / cell);
        for (var y = 0; y < cell; y++)
        {
            for (var x = 0; x < cell; x++)
            {
                var sum = new Color3();
                for (var j = 0; j < samples; j++)
                for (var i = 0; i < samples; i++)
                {
                    var u = (x + (i + 0.5f) / samples) / cell * 2f - 1f;
                    var v = (y + (j + 0.5f) / samples) / cell * 2f - 1f;
                    var d = MathF.Sqrt(u * u + v * v) / DotSize;
                    if (d >= 1f) continue;
                    sum += level > 0f ? Color3.Lerp(HotColor, EdgeColor, d * d) * level : UnlitColor * (1f - 0.4f * d);
                }
                var linear = sum * (1f / (samples * samples));
                var srgb = new Color4(linear, 1f).ToSRgb();
                sprite[y * cell + x] = new Color(srgb.R, srgb.G, srgb.B, 1f);
            }
        }
        return sprite;
    }

    private static Dictionary<char, byte[]> BuildFont()
    {
        // 5x7 glyphs, rows top to bottom; each is trimmed to its lit columns so narrow ones (I, 1, punctuation) take less room.
        var rows = new Dictionary<char, string>
        {
            ['A'] = "01110 10001 10001 11111 10001 10001 10001",
            ['B'] = "11110 10001 10001 11110 10001 10001 11110",
            ['C'] = "01110 10001 10000 10000 10000 10001 01110",
            ['D'] = "11100 10010 10001 10001 10001 10010 11100",
            ['E'] = "11111 10000 10000 11110 10000 10000 11111",
            ['F'] = "11111 10000 10000 11110 10000 10000 10000",
            ['G'] = "01110 10001 10000 10111 10001 10001 01111",
            ['H'] = "10001 10001 10001 11111 10001 10001 10001",
            ['I'] = "01110 00100 00100 00100 00100 00100 01110",
            ['J'] = "00111 00010 00010 00010 00010 10010 01100",
            ['K'] = "10001 10010 10100 11000 10100 10010 10001",
            ['L'] = "10000 10000 10000 10000 10000 10000 11111",
            ['M'] = "10001 11011 10101 10101 10001 10001 10001",
            ['N'] = "10001 10001 11001 10101 10011 10001 10001",
            ['O'] = "01110 10001 10001 10001 10001 10001 01110",
            ['P'] = "11110 10001 10001 11110 10000 10000 10000",
            ['Q'] = "01110 10001 10001 10001 10101 10010 01101",
            ['R'] = "11110 10001 10001 11110 10100 10010 10001",
            ['S'] = "01111 10000 10000 01110 00001 00001 11110",
            ['T'] = "11111 00100 00100 00100 00100 00100 00100",
            ['U'] = "10001 10001 10001 10001 10001 10001 01110",
            ['V'] = "10001 10001 10001 10001 10001 01010 00100",
            ['W'] = "10001 10001 10001 10101 10101 10101 01010",
            ['X'] = "10001 10001 01010 00100 01010 10001 10001",
            ['Y'] = "10001 10001 10001 01010 00100 00100 00100",
            ['Z'] = "11111 00001 00010 00100 01000 10000 11111",
            ['0'] = "01110 10001 10011 10101 11001 10001 01110",
            ['1'] = "00100 01100 00100 00100 00100 00100 01110",
            ['2'] = "01110 10001 00001 00010 00100 01000 11111",
            ['3'] = "11111 00010 00100 00010 00001 10001 01110",
            ['4'] = "00010 00110 01010 10010 11111 00010 00010",
            ['5'] = "11111 10000 11110 00001 00001 10001 01110",
            ['6'] = "00110 01000 10000 11110 10001 10001 01110",
            ['7'] = "11111 00001 00010 00100 01000 01000 01000",
            ['8'] = "01110 10001 10001 01110 10001 10001 01110",
            ['9'] = "01110 10001 10001 01111 00001 00010 01100",
            ['.'] = "00000 00000 00000 00000 00000 01100 01100",
            [','] = "00000 00000 00000 00000 01100 00100 01000",
            ['!'] = "00100 00100 00100 00100 00100 00000 00100",
            ['?'] = "01110 10001 00001 00010 00100 00000 00100",
            [':'] = "00000 01100 01100 00000 01100 01100 00000",
            [';'] = "00000 01100 01100 00000 01100 00100 01000",
            ['\''] = "01100 00100 01000 00000 00000 00000 00000",
            ['"'] = "01010 01010 01010 00000 00000 00000 00000",
            ['-'] = "00000 00000 00000 11111 00000 00000 00000",
            ['+'] = "00000 00100 00100 11111 00100 00100 00000",
            ['='] = "00000 00000 11111 00000 11111 00000 00000",
            ['_'] = "00000 00000 00000 00000 00000 00000 11111",
            ['/'] = "00000 00001 00010 00100 01000 10000 00000",
            ['\\'] = "00000 10000 01000 00100 00010 00001 00000",
            ['('] = "00010 00100 01000 01000 01000 00100 00010",
            [')'] = "01000 00100 00010 00010 00010 00100 01000",
            ['['] = "01110 01000 01000 01000 01000 01000 01110",
            [']'] = "01110 00010 00010 00010 00010 00010 01110",
            ['<'] = "00010 00100 01000 10000 01000 00100 00010",
            ['>'] = "01000 00100 00010 00001 00010 00100 01000",
            ['#'] = "01010 01010 11111 01010 11111 01010 01010",
            ['%'] = "11000 11001 00010 00100 01000 10011 00011",
            ['&'] = "01100 10010 10100 01000 10101 10010 01101",
            ['*'] = "00000 00100 10101 01110 10101 00100 00000",
            ['@'] = "01110 10001 00001 01101 10101 10101 01110",
            ['$'] = "00100 01111 10100 01110 00101 11110 00100",
        };
        var font = new Dictionary<char, byte[]> { [' '] = new byte[3] };
        foreach (var (ch, glyph) in rows)
        {
            var lines = glyph.Split(' ');
            var columns = new byte[5];
            for (var r = 0; r < GlyphRows; r++)
            for (var c = 0; c < 5; c++)
                if (lines[r][c] == '1') columns[c] |= (byte)(1 << r);
            var first = Array.FindIndex(columns, b => b != 0);
            var last = Array.FindLastIndex(columns, b => b != 0);
            font[ch] = columns[first..(last + 1)];
        }
        return font;
    }
}
