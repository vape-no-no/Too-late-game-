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
    public enum Screen { None, Main, Difficulty, Pause, Settings, Keybinds, TutorialDone }

    private const float SliderWidth = 620f;
    private const float ThumbWidth = 10f;
    /// <summary>Extra grab area left/right of the FOV track so dragging past either end still reaches 60/90.</summary>
    private const float SliderPad = 30f;
    /// <summary>Width of a key box on the keybinds screen.</summary>
    private const float KeyBoxWidth = 240f;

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

    private sealed class CheckBox
    {
        public Button Button;
        public Border Frame;
        public Border Tick;
        public TextBlock Label;
        public Func<bool> IsOn;
    }

    /// <summary>The box showing an action's key on the keybinds screen; click it, then press the new key.</summary>
    private sealed class KeyBox
    {
        public GameAction Action;
        public Button Button;
        public Border Frame;
        public TextBlock Label;
    }

    private readonly SpriteFont font;
    private readonly GameOptions options;
    private readonly Action optionsChanged;
    private readonly List<MenuButton> buttons = new();

    private readonly StackPanel mainContent;

    // Main menu title: worn paint only visible where its own sweeping flashlight beam hits it.
    private readonly MenuTitle title;

    private readonly Border pauseDim;
    private readonly Border pausePanel;
    private readonly Border settingsPanel;
    private readonly Border keybindsPanel;
    private readonly Border difficultyPanel;
    private readonly Border tutorialDonePanel;

    private readonly Grid fovSlider;
    private readonly Border fovFill;
    private readonly Border fovThumb;
    private readonly TextBlock fovValue;
    private bool draggingFov;

    // Checkboxes ("Show FPS", "Toggle crouch")
    private readonly List<CheckBox> checkBoxes = new();

    // Keybinds: one key box per action; capturing is the action waiting for its new key
    private readonly List<KeyBox> keyBoxes = new();
    private GameAction? capturing;

    /// <summary>Full-screen container for all menu screens; add it on top of the HUD.</summary>
    public UIElement Root { get; }
    public Screen Current { get; private set; } = Screen.None;
    /// <summary>True when the settings panel was opened from the pause overlay (Back returns there).</summary>
    public bool SettingsFromPause { get; private set; }

    /// <param name="title">The main menu title; updated here while the main menu is shown.</param>
    /// <param name="onStart">Starts a round at the difficulty just picked (<see cref="GameOptions.Difficulty"/>).</param>
    /// <param name="onHowToPlay">Starts the "How to play" hallway.</param>
    /// <param name="difficultyInfo">One line about a difficulty for its button (how long the light lasts...).</param>
    /// <param name="optionsChanged">Called after the player changed a setting in <paramref name="options"/>.</param>
    public GameMenu(SpriteFont font, SpriteFont titleFont, MenuTitle title, GameOptions options, Action onStart,
        Action onHowToPlay, Func<Difficulty, string> difficultyInfo, Action onResume, Action onMainMenu, Action onQuit,
        Action optionsChanged)
    {
        this.font = font;
        this.options = options;
        this.optionsChanged = optionsChanged;

        // ---- Main menu: a column on the left over the backdrop (camera on the floor next to the flickering flashlight) ----
        this.title = title;
        var tagline = Text(font, "Find a hidden battery around the room before your flashlight goes out", 20, Dim);
        tagline.Margin = new Thickness(8, 6, 0, 48);
        mainContent = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(80, 0, 0, 0),
            Children =
            {
                title.Element, tagline,
                SideButton("Start Game", () => Show(Screen.Difficulty)),
                SideButton("How to Play", onHowToPlay),
                SideButton("Settings Menu", () => ShowSettings(fromPause: false)),
                SideButton("Quit", onQuit),
            },
        };

        // ---- Difficulty: picked every time a round is started from the main menu ----
        var difficultyTitle = Text(titleFont, "DIFFICULTY", 44, Bone);
        difficultyTitle.HorizontalAlignment = HorizontalAlignment.Center;
        var difficultyHint = Text(font, "How long your flashlight lasts before the dark", 18, Faint);
        difficultyHint.HorizontalAlignment = HorizontalAlignment.Center;
        difficultyHint.Margin = new Thickness(0, 2, 0, 18);
        var difficultyContent = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { difficultyTitle, difficultyHint },
        };
        foreach (var difficulty in new[] { Difficulty.Easy, Difficulty.Medium, Difficulty.Hard })
        {
            var choice = difficulty;
            difficultyContent.Children.Add(DifficultyButton(choice.ToString(), difficultyInfo(choice), () =>
            {
                options.Difficulty = choice;
                options.Save();
                onStart();
            }, () => options.Difficulty == choice));
        }
        var difficultyBack = MainButton("Back", 26, () => Show(Screen.Main));
        difficultyBack.Margin = new Thickness(0, 12, 0, 0);
        difficultyContent.Children.Add(difficultyBack);
        difficultyPanel = Panel(560, difficultyContent);

        // ---- After the "How to play" hallway ----
        var doneTitle = Text(titleFont, "Nice job!", 44, Bone);
        doneTitle.HorizontalAlignment = HorizontalAlignment.Center;
        var doneText = Text(font, "Now in the main menu you can start your first round.", 22, Dim);
        doneText.HorizontalAlignment = HorizontalAlignment.Center;
        doneText.Margin = new Thickness(0, 10, 0, 26);
        tutorialDonePanel = Panel(640, new StackPanel
        {
            Orientation = Orientation.Vertical,
            Children = { doneTitle, doneText, MainButton("Back to the main menu", 26, onMainMenu) },
        });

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
        GameAudio.AddUiSounds(fovSlider);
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

        var showFpsRow = CheckBoxRow("Show FPS", () => options.ShowFps, () => SetShowFps(!options.ShowFps));

        var keybinds = MainButton("Keybinds", 26, ShowKeybinds);
        keybinds.Margin = new Thickness(0, 14, 0, 0);
        var back = MainButton("Back", 26, CloseSettings);

        settingsPanel = Panel(SliderWidth + 2f * SliderPad + 80f, new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                settingsTitle,
                fovHeader, fovSlider,
                qualityRow, windowRow, fpsRow, showFpsRow,
                keybinds, back,
            },
        });

        // ---- Keybinds: a key box per action, the crouch mode under them ----
        var keybindsTitle = Text(titleFont, "KEYBINDS", 40, Bone);
        keybindsTitle.HorizontalAlignment = HorizontalAlignment.Center;
        var keybindsHint = Text(font, "Click a box, then press the new key. Esc cancels, and always pauses the game.", 17, Faint);
        keybindsHint.HorizontalAlignment = HorizontalAlignment.Center;
        keybindsHint.Margin = new Thickness(0, 2, 0, 14);
        var keybindsContent = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { keybindsTitle, keybindsHint },
        };
        foreach (var (action, label, _) in Controls.Actions)
            keybindsContent.Children.Add(KeyBindRow(action, label));
        var toggleCrouchRow = CheckBoxRow("Toggle crouch (press to crouch, press again to stand up)",
            () => options.ToggleCrouch, SetToggleCrouch);
        toggleCrouchRow.Margin = new Thickness(0, 8, 0, 0);
        var resetKeys = MainButton("Reset keys", 24, ResetKeys);
        resetKeys.Margin = new Thickness(0, 12, 0, 0);
        keybindsContent.Children.Add(toggleCrouchRow);
        keybindsContent.Children.Add(resetKeys);
        keybindsContent.Children.Add(MainButton("Back", 24, () => ShowSettings(SettingsFromPause)));
        keybindsPanel = Panel(SliderWidth + 2f * SliderPad + 80f, keybindsContent);

        Root = new Grid
        {
            Children = { mainContent, pauseDim, pausePanel, settingsPanel, keybindsPanel, difficultyPanel, tutorialDonePanel },
        };
        Show(Screen.None);
    }

    /// <summary>
    /// Shows the main menu, the difficulty choice, the pause overlay, the end of the "How to play" hallway or nothing
    /// (settings: <see cref="ShowSettings"/>).
    /// </summary>
    public void Show(Screen screen)
    {
        Current = screen;
        draggingFov = false;
        capturing = null;
        SetVisible(mainContent, screen == Screen.Main);
        SetVisible(pauseDim, screen is Screen.Pause or Screen.Difficulty or Screen.TutorialDone);
        SetVisible(pausePanel, screen == Screen.Pause);
        SetVisible(settingsPanel, false);
        SetVisible(keybindsPanel, false);
        SetVisible(difficultyPanel, screen == Screen.Difficulty);
        SetVisible(tutorialDonePanel, screen == Screen.TutorialDone);
    }

    public void ShowSettings(bool fromPause)
    {
        Current = Screen.Settings;
        SettingsFromPause = fromPause;
        capturing = null;
        SetVisible(mainContent, false);
        SetVisible(pauseDim, true); // the game or the menu backdrop stays visible, dimmed, around the panel
        SetVisible(pausePanel, false);
        SetVisible(settingsPanel, true);
        SetVisible(keybindsPanel, false);
        RefreshFov();
    }

    /// <summary>Back from the settings panel to the screen it was opened from.</summary>
    public void CloseSettings()
    {
        if (Current != Screen.Settings) return;
        options.Save();
        Show(SettingsFromPause ? Screen.Pause : Screen.Main);
    }

    /// <summary>The keybinds screen, opened from the settings panel (Back returns there).</summary>
    private void ShowKeybinds()
    {
        Current = Screen.Keybinds;
        capturing = null;
        SetVisible(settingsPanel, false);
        SetVisible(keybindsPanel, true);
        RefreshKeyBoxes();
    }

    /// <summary>
    /// Esc in the menus: cancels a key capture, or goes back one screen (keybinds → settings → main menu / pause,
    /// difficulty → main menu). False when there is nothing to go back from (the main menu or the pause overlay itself).
    /// </summary>
    public bool Back()
    {
        if (capturing != null)
        {
            capturing = null;
            RefreshKeyBoxes();
            return true;
        }
        switch (Current)
        {
            case Screen.Keybinds:
                ShowSettings(SettingsFromPause);
                return true;
            case Screen.Difficulty:
                Show(Screen.Main);
                return true;
            case Screen.Settings:
                CloseSettings();
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Hover / selection styling and the main menu title's beam; call every frame while a menu is open (only touches
    /// changed elements).
    /// </summary>
    public void Update(InputManager input, float dt)
    {
        if (Current == Screen.None) return;
        if (Current == Screen.Main) title.Update(dt);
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

        foreach (var c in checkBoxes)
        {
            if (!IsShown(c.Button)) continue;
            var on = c.IsOn();
            var color = c.Button.MouseOverState == MouseOverState.MouseOverElement || on ? Bone : Dim;
            if (c.Label.TextColor != color) c.Label.TextColor = color;
            if (c.Frame.BorderColor != color) c.Frame.BorderColor = color;
            var tick = on ? Visibility.Visible : Visibility.Hidden;
            if (c.Tick.Visibility != tick) c.Tick.Visibility = tick;
        }

        if (Current == Screen.Keybinds)
        {
            // Waiting for a key: the first key pressed (Esc excepted, it cancels via Back) becomes the action's key.
            if (capturing is { } action && input.HasPressedKeys)
            {
                foreach (var key in input.PressedKeys)
                {
                    if (key is Keys.Escape or Keys.None) continue;
                    options.Bind(action, key);
                    capturing = null;
                    RefreshKeyBoxes();
                    optionsChanged();
                    break;
                }
            }

            foreach (var box in keyBoxes)
            {
                var border = capturing == box.Action ? Blood
                    : box.Button.MouseOverState == MouseOverState.MouseOverElement ? Bone
                    : Faint;
                if (box.Frame.BorderColor != border) box.Frame.BorderColor = border;
            }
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

    private void SetToggleCrouch()
    {
        options.ToggleCrouch = !options.ToggleCrouch;
        optionsChanged();
    }

    private void ResetKeys()
    {
        options.ResetKeybinds();
        capturing = null;
        RefreshKeyBoxes();
        optionsChanged();
    }

    /// <summary>Key names in the key boxes; the one waiting for a key asks for it.</summary>
    private void RefreshKeyBoxes()
    {
        foreach (var box in keyBoxes)
            box.Label.Text = capturing == box.Action ? "Press a key..." : Controls.KeyName(options.Key(box.Action));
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

    /// <summary>A main menu button: left-aligned under the title.</summary>
    private Button SideButton(string text, Action onClick)
    {
        var button = MakeButton(text, 30, onClick, null);
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.Padding = new Thickness(8, 6, 40, 6);
        buttons[^1].Label.HorizontalAlignment = HorizontalAlignment.Left;
        return button;
    }

    /// <summary>A difficulty choice: its name (underlined when it was the last one picked) and a line about it.</summary>
    private Button DifficultyButton(string name, string info, Action onClick, Func<bool> isSelected)
    {
        var button = MakeButton(name, 28, onClick, isSelected);
        button.Width = 460;
        button.HorizontalAlignment = HorizontalAlignment.Center;
        button.Margin = new Thickness(0, 0, 0, 4);
        var detail = Text(font, info, 17, Faint);
        detail.HorizontalAlignment = HorizontalAlignment.Center;
        detail.Margin = new Thickness(0, 4, 0, 0);
        ((StackPanel)button.Content).Children.Add(detail);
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
        GameAudio.AddUiSounds(button);
        buttons.Add(new MenuButton { Button = button, Label = label, Underline = underline, IsSelected = isSelected });
        return button;
    }

    /// <summary>A checkbox line: a small box with a filled tick when on, the label next to it; the whole line toggles.</summary>
    private Grid CheckBoxRow(string text, Func<bool> isOn, Action toggle)
    {
        var tick = new Border
        {
            Width = 10,
            Height = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            BackgroundColor = Bone,
        };
        var frame = new Border
        {
            Width = 20,
            Height = 20,
            VerticalAlignment = VerticalAlignment.Center,
            BorderThickness = new Thickness(2, 2, 2, 2),
            BorderColor = Dim,
            Content = tick,
        };
        var label = Text(font, text, 22, Dim);
        label.VerticalAlignment = VerticalAlignment.Center;
        label.Margin = new Thickness(12, 0, 0, 0);
        var button = new Button
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { frame, label } },
            Padding = new Thickness(0, 6, 14, 6),
            BackgroundColor = Color.Transparent,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        button.Click += (_, _) => toggle();
        GameAudio.AddUiSounds(button);
        checkBoxes.Add(new CheckBox { Button = button, Frame = frame, Tick = tick, Label = label, IsOn = isOn });
        return new Grid { Width = SliderWidth, Children = { button } };
    }

    /// <summary>One keybinds line: the action on the left, its key box on the right.</summary>
    private Grid KeyBindRow(GameAction action, string text)
    {
        var name = Text(font, text, 21, Dim);
        name.VerticalAlignment = VerticalAlignment.Center;
        var label = Text(font, "", 20, Bone);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.VerticalAlignment = VerticalAlignment.Center;
        var frame = new Border
        {
            BorderThickness = new Thickness(1, 1, 1, 1),
            BorderColor = Faint,
            BackgroundColor = new Color(0, 0, 0, 140), // premultiplied alpha
            Content = label,
        };
        var button = new Button
        {
            Width = KeyBoxWidth,
            Height = 30,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(0, 0, 0, 0),
            BackgroundColor = Color.Transparent,
            Content = frame,
        };
        button.Click += (_, _) =>
        {
            capturing = action;
            RefreshKeyBoxes();
        };
        GameAudio.AddUiSounds(button);
        keyBoxes.Add(new KeyBox { Action = action, Button = button, Frame = frame, Label = label });
        return new Grid
        {
            Width = SliderWidth,
            Margin = new Thickness(0, 0, 0, 4),
            Children = { name, button },
        };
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
