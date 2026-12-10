using System;
using System.Collections.Generic;
using Stride.Core.Mathematics;
using Stride.Graphics;
using Stride.Input;
using Stride.UI;
using Stride.UI.Controls;
using Stride.UI.Events;
using Stride.UI.Panels;

namespace TooLate;

/// <summary>
/// Main menu, pause overlay and settings panel, built in code and shown on top of <see cref="GameHud"/>.
/// <see cref="GameManager"/> decides which screen is visible and reacts to the button callbacks.
/// </summary>
internal sealed class GameMenu
{
    public enum Screen { None, Main, Pause, Settings }

    private const float SliderWidth = 620f;
    private const float ThumbWidth = 10f;
    /// <summary>Extra grab area left/right of the FOV track so dragging past either end still reaches 60/90.</summary>
    private const float SliderPad = 30f;

    private static readonly Color Bone = new Color(226, 218, 196);
    private static readonly Color Dim = new Color(150, 144, 132);
    private static readonly Color Faint = new Color(90, 86, 78);
    private static readonly Color Blood = new Color(196, 28, 22);
    private static readonly Color HoverBack = new Color(18, 18, 18, 18); // UI colors are premultiplied alpha

    private sealed class MenuButton
    {
        public Button Button;
        public TextBlock Label;
        public Border Underline;
        public Func<bool> IsSelected; // option buttons only
    }

    private readonly SpriteFont font;
    private readonly GameOptions options;
    private readonly Action optionsChanged;
    private readonly List<MenuButton> buttons = new();

    private readonly Border mainBackground;
    private readonly StackPanel mainContent;
    private readonly Border pauseDim;
    private readonly Border pausePanel;
    private readonly Border settingsPanel;

    private readonly Grid fovSlider;
    private readonly Border fovFill;
    private readonly Border fovThumb;
    private readonly TextBlock fovValue;
    private bool draggingFov;

    // "Show FPS" checkbox
    private readonly Button showFpsBox;
    private readonly Border showFpsFrame;
    private readonly Border showFpsTick;
    private readonly TextBlock showFpsLabel;

    /// <summary>Full-screen container for all menu screens; add it on top of the HUD.</summary>
    public UIElement Root { get; }
    public Screen Current { get; private set; } = Screen.None;
    /// <summary>True when the settings panel was opened from the pause overlay (Back returns there).</summary>
    public bool SettingsFromPause { get; private set; }

    /// <param name="optionsChanged">Called after the player changed a setting in <paramref name="options"/>.</param>
    public GameMenu(SpriteFont font, SpriteFont titleFont, GameOptions options, Action onStart, Action onResume,
        Action onMainMenu, Action onQuit, Action optionsChanged)
    {
        this.font = font;
        this.options = options;
        this.optionsChanged = optionsChanged;

        // ---- Main menu: plain, dark, like the end screens ----
        var title = Text(titleFont, "TOO LATE", 130, Blood);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        var tagline = Text(font, "Find a hidden battery around the room before your flashlight goes out", 20, Dim);
        tagline.HorizontalAlignment = HorizontalAlignment.Center;
        tagline.Margin = new Thickness(0, 4, 0, 56);
        mainContent = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                title, tagline,
                MainButton("Start Game", 30, onStart),
                MainButton("Settings Menu", 30, () => ShowSettings(fromPause: false)),
                MainButton("Quit", 30, onQuit),
            },
        };
        mainBackground = new Border { BackgroundColor = new Color(3, 3, 4), Visibility = Visibility.Collapsed };

        // ---- Pause overlay: centered panel, the game stays visible (slightly dimmed) around it ----
        pauseDim = new Border { BackgroundColor = new Color(0, 0, 0, 110), Visibility = Visibility.Collapsed };
        var pauseTitle = Text(titleFont, "PAUSED", 44, Bone);
        pauseTitle.HorizontalAlignment = HorizontalAlignment.Center;
        pauseTitle.Margin = new Thickness(0, 0, 0, 22);
        pausePanel = Panel(380, new StackPanel
        {
            Orientation = Orientation.Vertical,
            Children =
            {
                pauseTitle,
                MainButton("Resume", 26, onResume),
                MainButton("Settings", 26, () => ShowSettings(fromPause: true)),
                MainButton("Main Menu", 26, onMainMenu),
                MainButton("Quit", 26, onQuit),
            },
        });

        // ---- Settings ----
        var settingsTitle = Text(titleFont, "SETTINGS", 44, Bone);
        settingsTitle.HorizontalAlignment = HorizontalAlignment.Center;
        settingsTitle.Margin = new Thickness(0, 0, 0, 20);

        fovValue = Text(font, "", 22, Bone);
        fovValue.HorizontalAlignment = HorizontalAlignment.Right;
        var fovLabel = Text(font, "Field of view", 22, Dim);
        var fovHeader = new Grid { Width = SliderWidth, Children = { fovLabel, fovValue } };

        var fovTrack = new Border
        {
            Height = 4,
            Margin = new Thickness(SliderPad, 0, SliderPad, 0),
            BackgroundColor = Faint,
            VerticalAlignment = VerticalAlignment.Center,
        };
        fovFill = new Border
        {
            Height = 4,
            BackgroundColor = Bone,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
        fovThumb = new Border
        {
            Width = ThumbWidth,
            Height = 22,
            BackgroundColor = Bone,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
        fovSlider = new Grid
        {
            Width = SliderWidth + 2f * SliderPad,
            Height = 32,
            Margin = new Thickness(0, 4, 0, 18),
            CanBeHitByUser = true,
            Children = { fovTrack, fovFill, fovThumb },
        };
        fovSlider.TouchDown += (_, e) => { draggingFov = true; SetFovFromPointer(e); };
        fovSlider.TouchMove += (_, e) => { if (draggingFov) SetFovFromPointer(e); };
        fovSlider.TouchUp += (_, _) => draggingFov = false;

        var qualityRow = SettingRow("Quality",
            ("Low", () => SetQuality(QualityLevel.Low), () => options.Quality == QualityLevel.Low),
            ("Medium", () => SetQuality(QualityLevel.Medium), () => options.Quality == QualityLevel.Medium),
            ("High", () => SetQuality(QualityLevel.High), () => options.Quality == QualityLevel.High),
            ("Max", () => SetQuality(QualityLevel.Max), () => options.Quality == QualityLevel.Max));
        var windowRow = SettingRow("Window",
            ("Fullscreen", () => SetWindowMode(WindowMode.Fullscreen), () => options.WindowMode == WindowMode.Fullscreen),
            ("Fullscreen Borderless", () => SetWindowMode(WindowMode.FullscreenBorderless), () => options.WindowMode == WindowMode.FullscreenBorderless),
            ("Windowed", () => SetWindowMode(WindowMode.Windowed), () => options.WindowMode == WindowMode.Windowed));

        var fpsChoices = new (string, Action, Func<bool>)[GameOptions.FpsLimits.Length];
        for (var i = 0; i < fpsChoices.Length; i++)
        {
            var limit = GameOptions.FpsLimits[i];
            fpsChoices[i] = (limit == 0 ? "Unlimited" : limit.ToString(System.Globalization.CultureInfo.InvariantCulture),
                () => SetFpsLimit(limit), () => options.FpsLimit == limit);
        }
        var fpsRow = SettingRow("FPS limit", fpsChoices);

        // "Show FPS" checkbox: a small box with a filled tick when on, the label next to it; the whole line toggles.
        showFpsTick = new Border
        {
            Width = 10,
            Height = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            BackgroundColor = Bone,
        };
        showFpsFrame = new Border
        {
            Width = 20,
            Height = 20,
            VerticalAlignment = VerticalAlignment.Center,
            BorderThickness = new Thickness(2, 2, 2, 2),
            BorderColor = Dim,
            Content = showFpsTick,
        };
        showFpsLabel = Text(font, "Show FPS", 22, Dim);
        showFpsLabel.VerticalAlignment = VerticalAlignment.Center;
        showFpsLabel.Margin = new Thickness(12, 0, 0, 0);
        showFpsBox = new Button
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { showFpsFrame, showFpsLabel } },
            Padding = new Thickness(0, 6, 14, 6),
            BackgroundColor = Color.Transparent,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        showFpsBox.Click += (_, _) => SetShowFps(!options.ShowFps);
        var showFpsRow = new Grid { Width = SliderWidth, Children = { showFpsBox } };

        var back = MainButton("Back", 26, CloseSettings);
        back.Margin = new Thickness(0, 20, 0, 0);

        settingsPanel = Panel(SliderWidth + 2f * SliderPad + 80f, new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                settingsTitle,
                fovHeader, fovSlider,
                qualityRow, windowRow, fpsRow, showFpsRow,
                back,
            },
        });

        Root = new Grid
        {
            Children = { mainBackground, mainContent, pauseDim, pausePanel, settingsPanel },
        };
        Show(Screen.None);
    }

    /// <summary>Shows the main menu, the pause overlay or nothing (settings: <see cref="ShowSettings"/>).</summary>
    public void Show(Screen screen)
    {
        Current = screen;
        draggingFov = false;
        SetVisible(mainBackground, screen == Screen.Main);
        SetVisible(mainContent, screen == Screen.Main);
        SetVisible(pauseDim, screen == Screen.Pause);
        SetVisible(pausePanel, screen == Screen.Pause);
        SetVisible(settingsPanel, false);
    }

    public void ShowSettings(bool fromPause)
    {
        Current = Screen.Settings;
        SettingsFromPause = fromPause;
        SetVisible(mainBackground, !fromPause);
        SetVisible(mainContent, false);
        SetVisible(pauseDim, fromPause);
        SetVisible(pausePanel, false);
        SetVisible(settingsPanel, true);
        RefreshFov();
    }

    /// <summary>Back from the settings panel to the screen it was opened from.</summary>
    public void CloseSettings()
    {
        if (Current != Screen.Settings) return;
        options.Save();
        Show(SettingsFromPause ? Screen.Pause : Screen.Main);
    }

    /// <summary>Hover / selection styling; call every frame while a menu is open (only touches changed elements).</summary>
    public void Update(InputManager input)
    {
        if (Current == Screen.None) return;
        if (draggingFov && !input.IsMouseButtonDown(MouseButton.Left)) draggingFov = false; // released outside the slider

        foreach (var b in buttons)
        {
            if (!IsShown(b.Button)) continue;
            var hovered = b.Button.MouseOverState == MouseOverState.MouseOverElement;
            var selected = b.IsSelected?.Invoke() ?? false;
            var text = hovered || selected ? Bone : Dim;
            if (b.Label.TextColor != text) b.Label.TextColor = text;
            var back = hovered ? HoverBack : Color.Transparent;
            if (b.Button.BackgroundColor != back) b.Button.BackgroundColor = back;
            var underline = selected ? Visibility.Visible : Visibility.Hidden;
            if (b.Underline.Visibility != underline) b.Underline.Visibility = underline;
        }

        if (Current == Screen.Settings)
        {
            var hovered = showFpsBox.MouseOverState == MouseOverState.MouseOverElement;
            var color = hovered || options.ShowFps ? Bone : Dim;
            if (showFpsLabel.TextColor != color) showFpsLabel.TextColor = color;
            if (showFpsFrame.BorderColor != color) showFpsFrame.BorderColor = color;
            var tick = options.ShowFps ? Visibility.Visible : Visibility.Hidden;
            if (showFpsTick.Visibility != tick) showFpsTick.Visibility = tick;
        }
    }

    // =====================================================================
    private void SetFovFromPointer(TouchEventArgs e)
    {
        // The slider's world matrix is centered on it; both are in the UI's virtual-resolution space.
        var left = fovSlider.WorldMatrix.TranslationVector.X - fovSlider.ActualWidth * 0.5f + SliderPad;
        var t = MathUtil.Clamp((e.WorldPosition.X - left) / SliderWidth, 0f, 1f);
        var fov = MathF.Round(MathUtil.Lerp(GameOptions.MinFieldOfView, GameOptions.MaxFieldOfView, t));
        e.Handled = true;
        if (fov == options.FieldOfView) return;
        options.FieldOfView = fov;
        RefreshFov();
        optionsChanged();
    }

    private void RefreshFov()
    {
        var t = (options.FieldOfView - GameOptions.MinFieldOfView) / (GameOptions.MaxFieldOfView - GameOptions.MinFieldOfView);
        t = MathUtil.Clamp(t, 0f, 1f);
        fovFill.Width = SliderWidth * t;
        fovFill.Margin = new Thickness(SliderPad, 0, 0, 0);
        fovThumb.Margin = new Thickness(SliderPad + (SliderWidth - ThumbWidth) * t, 0, 0, 0);
        fovValue.Text = $"{options.FieldOfView:0}°";
    }

    private void SetQuality(QualityLevel quality)
    {
        if (options.Quality == quality) return;
        options.Quality = quality;
        optionsChanged();
    }

    private void SetWindowMode(WindowMode mode)
    {
        if (options.WindowMode == mode) return;
        options.WindowMode = mode;
        optionsChanged();
    }

    private void SetFpsLimit(int limit)
    {
        if (options.FpsLimit == limit) return;
        options.FpsLimit = limit;
        optionsChanged();
    }

    private void SetShowFps(bool show)
    {
        if (options.ShowFps == show) return;
        options.ShowFps = show;
        optionsChanged();
    }

    // =====================================================================
    private static bool IsShown(UIElement element)
    {
        for (var e = element; e != null; e = e.VisualParent)
            if (e.Visibility != Visibility.Visible) return false;
        return true;
    }

    private static void SetVisible(UIElement element, bool visible) =>
        element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    private Button MainButton(string text, float size, Action onClick)
    {
        var button = MakeButton(text, size, onClick, null);
        button.Width = 300;
        button.HorizontalAlignment = HorizontalAlignment.Center;
        return button;
    }

    /// <summary>One settings line: the label on the left, its choices (same selector style) on the right.</summary>
    private Grid SettingRow(string label, params (string Text, Action OnClick, Func<bool> IsSelected)[] items)
    {
        var choices = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        foreach (var item in items)
        {
            var button = MakeButton(item.Text, 21, item.OnClick, item.IsSelected);
            button.Margin = new Thickness(2, 0, 0, 0);
            choices.Children.Add(button);
        }
        var name = Text(font, label, 22, Dim);
        name.VerticalAlignment = VerticalAlignment.Center;
        return new Grid
        {
            Width = SliderWidth,
            Margin = new Thickness(0, 0, 0, 6),
            Children = { name, choices },
        };
    }

    private Button MakeButton(string text, float size, Action onClick, Func<bool> isSelected)
    {
        var label = Text(font, text, size, Dim);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        var underline = new Border
        {
            Height = 2,
            Margin = new Thickness(0, 3, 0, 0),
            BackgroundColor = Blood,
            Visibility = Visibility.Hidden,
        };
        var button = new Button
        {
            Content = new StackPanel { Orientation = Orientation.Vertical, Children = { label, underline } },
            Padding = new Thickness(14, 6, 14, 6),
            BackgroundColor = Color.Transparent,
        };
        button.Click += (_, _) => onClick();
        buttons.Add(new MenuButton { Button = button, Label = label, Underline = underline, IsSelected = isSelected });
        return button;
    }

    private static Border Panel(float width, UIElement content) => new Border
    {
        Width = width,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        BackgroundColor = new Color(8, 8, 10, 235),
        BorderColor = new Color(70, 64, 56),
        BorderThickness = new Thickness(1, 1, 1, 1),
        Visibility = Visibility.Collapsed,
        Content = new Border { Margin = new Thickness(36, 30, 36, 30), Content = content },
    };

    private static TextBlock Text(SpriteFont font, string text, float size, Color color) => new TextBlock
    {
        Font = font,
        Text = text,
        TextSize = size,
        TextColor = color,
    };
}
