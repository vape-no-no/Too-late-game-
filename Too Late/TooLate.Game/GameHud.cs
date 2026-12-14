using System;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Graphics;
using Stride.Rendering;
using Stride.UI;
using Stride.UI.Controls;
using Stride.UI.Panels;

namespace TooLate;

/// <summary>
/// Screen-space HUD built in code (owned by <see cref="GameManager"/>): a small battery icon (no numbers — the
/// player is never told how much time is left), crosshair, round intro and the win/lose screens.
/// </summary>
internal sealed class GameHud
{
    // Battery icon geometry (virtual 1280x720 units).
    private const float IconWidth = 44f;
    private const float IconHeight = 20f;
    private const float IconBorder = 2f;
    private const float IconGap = 2f;
    private const float FillWidth = IconWidth - 2f * (IconBorder + IconGap);

    private static readonly Color Bone = new Color(226, 218, 196);
    private static readonly Color Dim = new Color(150, 144, 132);
    private static readonly Color Amber = new Color(232, 150, 48);
    private static readonly Color Blood = new Color(196, 28, 22);

    private readonly Border iconBody;
    private readonly Border iconNub;
    private readonly Border iconFill;

    private readonly StackPanel batteryIcon;
    private readonly Grid root;
    private readonly Border crosshair;
    private readonly StackPanel introPanel;
    private readonly TextBlock introTitle;
    private readonly TextBlock introControls;

    private readonly Border endScreen;
    private readonly TextBlock endTitle;
    private readonly TextBlock endSubtitle;
    private readonly TextBlock endHint;
    private readonly TextBlock fpsText;
    private readonly FilamentTitle deathTitle;

    // Last values pushed to the UI, so per-frame calls only touch elements (and invalidate layout) on real changes.
    private float shownFill = -1f;
    private Color shownFillColor;
    private Color shownFrameColor;
    private float shownIntro = -1f;
    private int shownFps = -1;

    /// <summary>Entity holding the UI; add it to the scene.</summary>
    public Entity Entity { get; }

    /// <param name="deathTitle">The "TOO LATE" title of the game over screen.</param>
    public GameHud(SpriteFont font, SpriteFont titleFont, FilamentTitle deathTitle, SpriteFont fpsFont)
    {
        this.deathTitle = deathTitle;
        // ---- Battery icon (bottom left): body with a charge bar, plus the + terminal nub ----
        iconFill = new Border
        {
            Width = FillWidth,
            Height = IconHeight - 2f * (IconBorder + IconGap),
            Margin = new Thickness(IconGap, IconGap, IconGap, IconGap),
            HorizontalAlignment = HorizontalAlignment.Left,
            BackgroundColor = Bone,
        };
        iconBody = new Border
        {
            Width = IconWidth,
            Height = IconHeight,
            BorderThickness = new Thickness(IconBorder, IconBorder, IconBorder, IconBorder),
            BorderColor = Dim,
            BackgroundColor = new Color(0, 0, 0, 120),
            Content = iconFill,
        };
        iconNub = new Border
        {
            Width = 4,
            Height = 8,
            VerticalAlignment = VerticalAlignment.Center,
            BackgroundColor = Dim,
        };
        batteryIcon = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(44, 0, 0, 40),
            Children = { iconBody, iconNub },
        };

        // ---- Crosshair ----
        crosshair = new Border
        {
            Width = 4,
            Height = 4,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            BackgroundColor = new Color(90, 90, 90, 90), // UI colors are premultiplied alpha
        };

        // ---- Round intro (top center, fades out) ----
        introTitle = Text(titleFont, "", 34, Bone);
        introTitle.HorizontalAlignment = HorizontalAlignment.Center;
        introControls = Text(font, "", 15, Dim);
        introControls.HorizontalAlignment = HorizontalAlignment.Center;
        introControls.Margin = new Thickness(0, 10, 0, 0);
        introPanel = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 110, 0, 0),
            Children = { introTitle, introControls },
        };

        // ---- End screens (opaque: the UI is blended before tonemapping, so see-through black can't hide the beam) ----
        endTitle = Text(titleFont, "You found the battery!", 64, Bone);
        endTitle.HorizontalAlignment = HorizontalAlignment.Center;
        deathTitle.Element.Margin = new Thickness(0, 0, 0, 24); // its layout slot is just the letters, no line spacing
        endSubtitle = Text(font, "", 26, Bone);
        endSubtitle.HorizontalAlignment = HorizontalAlignment.Center;
        endSubtitle.Margin = new Thickness(0, 6, 0, 0);
        endHint = Text(font, "", 22, Dim);
        endHint.HorizontalAlignment = HorizontalAlignment.Center;
        endHint.Margin = new Thickness(0, 56, 0, 0);
        endScreen = new Border
        {
            BackgroundColor = Color.Black,
            Visibility = Visibility.Collapsed,
            Content = new StackPanel
            {
                Orientation = Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { endTitle, deathTitle.Element, endSubtitle, endHint },
            },
        };

        // ---- FPS counter (top right, terminal green, above everything incl. menus) ----
        fpsText = Text(fpsFont, "", 18, new Color(0, 255, 65));
        fpsText.HorizontalAlignment = HorizontalAlignment.Right;
        fpsText.VerticalAlignment = VerticalAlignment.Top;
        fpsText.Margin = new Thickness(0, 10, 16, 0);
        fpsText.Visibility = Visibility.Collapsed;

        // All children share the single grid cell and position themselves by alignment + margin.
        root = new Grid
        {
            Children = { batteryIcon, crosshair, introPanel, endScreen, fpsText },
        };

        Entity = new Entity("HUD");
        Entity.Add(new UIComponent
        {
            Page = new UIPage { RootElement = root },
            Resolution = new Vector3(1280, 720, 1000),
            ResolutionStretch = ResolutionStretch.FixedHeightAdaptableWidth,
            IsFullScreen = true,
        });
    }

    /// <summary>Updates the battery icon. <paramref name="time"/> drives the low-battery blink.</summary>
    public void SetBattery(float fraction, float time)
    {
        fraction = MathUtil.Clamp(fraction, 0f, 1f);

        // Quantized to half a UI unit so the layout is only invalidated when the bar visibly changes.
        var fill = MathF.Ceiling(FillWidth * fraction * 2f) * 0.5f;
        if (fill != shownFill)
        {
            shownFill = fill;
            iconFill.Width = fill;
            iconFill.Visibility = fill > 0f ? Visibility.Visible : Visibility.Hidden;
        }

        var color = fraction > 0.3f ? Bone : fraction > 0.1f ? Amber : Blood;
        if (color != shownFillColor)
        {
            shownFillColor = color;
            iconFill.BackgroundColor = color;
        }
        // Blink when nearly empty.
        iconFill.Opacity = fraction <= 0.1f ? 0.5f + 0.5f * MathF.Abs(MathF.Sin(time * 5f)) : 1f;

        var frame = fraction > 0f ? Dim : Blood;
        if (frame != shownFrameColor)
        {
            shownFrameColor = frame;
            iconBody.BorderColor = frame;
            iconNub.BackgroundColor = frame;
        }
    }

    /// <summary>Adds full-screen UI drawn on top of the HUD (the menus); the FPS counter stays above it.</summary>
    public void AddOverlay(UIElement overlay)
    {
        // Draw order follows the order children were added (Insert still appends visually), so re-add the counter last.
        root.Children.Remove(fpsText);
        root.Children.Add(overlay);
        root.Children.Add(fpsText);
    }

    public bool FpsVisible
    {
        set => SetVisibility(fpsText, value ? Visibility.Visible : Visibility.Collapsed);
    }

    /// <summary>Shows the average frame rate; the text is only rebuilt when the number changes.</summary>
    public void SetFps(int fps)
    {
        if (fps == shownFps) return;
        shownFps = fps;
        fpsText.Text = fps.ToString(System.Globalization.CultureInfo.InvariantCulture) + " FPS";
    }

    public bool BatteryVisible
    {
        set => batteryIcon.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public bool CrosshairVisible
    {
        set => crosshair.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public float IntroOpacity
    {
        set
        {
            if (value == shownIntro) return;
            shownIntro = value;
            introPanel.Opacity = value;
            SetVisibility(introPanel, value > 0.001f ? Visibility.Visible : Visibility.Collapsed);
        }
    }

    /// <summary>The intro's big line: the round's goal (or the tutorial's).</summary>
    public string IntroTitle
    {
        set => introTitle.Text = value;
    }

    public void ShowEnd(bool won, string subtitle)
    {
        SetVisibility(endTitle, won ? Visibility.Visible : Visibility.Collapsed);
        SetVisibility(deathTitle.Element, won ? Visibility.Collapsed : Visibility.Visible);
        if (!won) deathTitle.Restart();
        endSubtitle.Text = subtitle;
        endScreen.Opacity = 0f;
        endScreen.Visibility = Visibility.Visible;
    }

    /// <summary>Fades the end screen in (<paramref name="opacity"/> 0..1) and animates the game over title.</summary>
    public void UpdateEnd(float opacity, float dt)
    {
        endScreen.Opacity = opacity;
        if (deathTitle.Element.Visibility == Visibility.Visible) deathTitle.Update(dt);
    }

    private static void SetVisibility(UIElement element, Visibility visibility)
    {
        if (element.Visibility != visibility) element.Visibility = visibility;
    }

    public void HideEnd() => endScreen.Visibility = Visibility.Collapsed;

    /// <summary>The intro's controls line and the end screens' "Press ... to start another round" with the current keys.</summary>
    public void SetControls(string introLine, string restartKey)
    {
        introControls.Text = introLine;
        endHint.Text = $"Press {restartKey} to start another round, Esc for the main menu";
    }

    public static string FormatTime(float seconds)
    {
        var total = (int)MathF.Round(Math.Max(seconds, 0f));
        return $"{total / 60}:{total % 60:00}";
    }

    private static TextBlock Text(SpriteFont font, string text, float size, Color color) => new TextBlock
    {
        Font = font,
        Text = text,
        TextSize = size,
        TextColor = color,
    };
}
