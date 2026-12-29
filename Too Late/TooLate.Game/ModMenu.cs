using System;
using System.Collections.Generic;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Graphics;
using Stride.Input;
using Stride.UI;
using Stride.UI.Controls;
using Stride.UI.Events;
using Stride.UI.Panels;

namespace TooLate;

/// <summary>
/// Dev-only mod menu, opened with the <see cref="GameAction.ModMenu"/> key (F1 by default) during a round (the round pauses while it is open):
/// where the battery spawns, how much battery time is left, a battery ESP marker, and buttons to start dying, to switch
/// the TVs' static on or to send one of the two creatures.
/// Owned by <see cref="GameManager"/> (see <see cref="GameManager.ModMenuEnabled"/>).
/// The panel sits on the right side without dimming the screen, so the room and the ESP marker stay visible.
/// </summary>
internal sealed class ModMenu
{
    // Same look as GameMenu (UI colors are premultiplied alpha).
    private static readonly Color Bone = new Color(226, 218, 196);
    private static readonly Color Dim = new Color(150, 144, 132);
    private static readonly Color Faint = new Color(90, 86, 78);
    private static readonly Color HoverBack = new Color(18, 18, 18, 18);
    private const float RowWidth = 320f;
    private const float SliderWidth = RowWidth;
    private const float SliderPad = 30f; // extra hit area on both ends so 0 and full are easy to reach (as GameMenu)
    private const float ThumbWidth = 8f;
    private const string NoSpotText = "Now at: -";

    private readonly GameManager game;
    private readonly Flashlight flashlight;
    private readonly CameraComponent camera;
    private readonly EspMarker esp;
    private readonly Border panel;
    private readonly TextBlock hint;
    private readonly List<(Button Button, TextBlock Label)> buttons = new();

    // Battery spot selector: index 0 = Random, i = BatterySpots[i - 1].
    private readonly TextBlock spotValue;
    private readonly TextBlock spotNow;
    private int spotIndex;
    private Entity shownSpot;

    // Battery left slider
    private readonly Grid batterySlider;
    private readonly Border batteryFill;
    private readonly Border batteryThumb;
    private readonly TextBlock batteryValue;
    private bool draggingBattery;
    private float shownBattery = -1f;
    private int shownSeconds = -1;

    // Battery ESP checkbox
    private readonly Button espBox;
    private readonly Border espFrame;
    private readonly Border espTick;
    private readonly TextBlock espLabel;

    /// <summary>Full-screen overlay: the ESP layer and the mod panel on top of it.</summary>
    public UIElement Root { get; }
    public bool IsOpen { get; private set; }
    /// <summary>Show the battery ESP marker while a round is on screen.</summary>
    public bool EspEnabled { get; set; }

    public ModMenu(SpriteFont font, SpriteFont titleFont, GameManager game, Flashlight flashlight)
    {
        this.game = game;
        this.flashlight = flashlight;
        camera = game.Entity.Get<CameraComponent>();
        esp = new EspMarker(font);

        var title = Text(titleFont, "MOD MENU", 40, Bone);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        hint = Text(font, "", 18, Faint);
        hint.HorizontalAlignment = HorizontalAlignment.Center;
        hint.Margin = new Thickness(0, 2, 0, 20);

        // ---- Battery spot: < choice > ----
        var spotLabel = new Grid { Width = RowWidth, Children = { Text(font, "Battery spot", 22, Dim) } };
        spotValue = Text(font, "Random", 22, Bone);
        spotValue.HorizontalAlignment = HorizontalAlignment.Center;
        spotValue.VerticalAlignment = VerticalAlignment.Center;
        var prev = MakeButton(font, "<", () => StepSpot(-1));
        prev.HorizontalAlignment = HorizontalAlignment.Left;
        var next = MakeButton(font, ">", () => StepSpot(1));
        next.HorizontalAlignment = HorizontalAlignment.Right;
        var spotRow = new Grid { Width = RowWidth, Margin = new Thickness(0, 2, 0, 0), Children = { spotValue, prev, next } };
        spotNow = Text(font, NoSpotText, 18, Dim);
        spotNow.HorizontalAlignment = HorizontalAlignment.Center;
        spotNow.Margin = new Thickness(0, 2, 0, 18);

        // ---- Battery left slider (same mechanics as GameMenu's FOV slider) ----
        batteryValue = Text(font, "", 22, Bone);
        batteryValue.HorizontalAlignment = HorizontalAlignment.Right;
        var batteryHeader = new Grid { Width = RowWidth, Children = { Text(font, "Battery left", 22, Dim), batteryValue } };
        var track = new Border
        {
            Height = 4,
            Margin = new Thickness(SliderPad, 0, SliderPad, 0),
            BackgroundColor = Faint,
            VerticalAlignment = VerticalAlignment.Center,
        };
        batteryFill = new Border
        {
            Height = 4,
            Margin = new Thickness(SliderPad, 0, 0, 0),
            BackgroundColor = Bone,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
        batteryThumb = new Border
        {
            Width = ThumbWidth,
            Height = 22,
            BackgroundColor = Bone,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
        batterySlider = new Grid
        {
            Width = SliderWidth + 2f * SliderPad,
            Height = 32,
            Margin = new Thickness(0, 4, 0, 14),
            CanBeHitByUser = true,
            Children = { track, batteryFill, batteryThumb },
        };
        batterySlider.TouchDown += (_, e) => { draggingBattery = true; SetBatteryFromPointer(e); };
        GameAudio.AddUiSounds(batterySlider);
        batterySlider.TouchMove += (_, e) => { if (draggingBattery) SetBatteryFromPointer(e); };
        batterySlider.TouchUp += (_, _) => draggingBattery = false;

        // ---- Battery ESP checkbox (same style as GameMenu's "Show FPS") ----
        espTick = new Border
        {
            Width = 10,
            Height = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            BackgroundColor = Bone,
        };
        espFrame = new Border
        {
            Width = 20,
            Height = 20,
            VerticalAlignment = VerticalAlignment.Center,
            BorderThickness = new Thickness(2, 2, 2, 2),
            BorderColor = Dim,
            Content = espTick,
        };
        espLabel = Text(font, "Battery ESP", 22, Dim);
        espLabel.VerticalAlignment = VerticalAlignment.Center;
        espLabel.Margin = new Thickness(12, 0, 0, 0);
        espBox = new Button
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { espFrame, espLabel } },
            Padding = new Thickness(0, 6, 14, 6),
            BackgroundColor = Color.Transparent,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        espBox.Click += (_, _) => EspEnabled = !EspEnabled;
        GameAudio.AddUiSounds(espBox);
        var espRow = new Grid { Width = RowWidth, Children = { espBox } };

        // ---- Start dying: the battery dies now and the menu closes, to watch the whole death again ----
        var startDying = MakeButton(font, "Start dying", game.StartDying);
        startDying.HorizontalAlignment = HorizontalAlignment.Center;
        startDying.Margin = new Thickness(0, 14, 0, 0);

        // ---- TV static: every TV switches on right now (again: its time starts over) and the menu closes ----
        var tvStatic = MakeButton(font, "TV static", game.TvStaticNow);
        tvStatic.HorizontalAlignment = HorizontalAlignment.Center;
        tvStatic.Margin = new Thickness(0, 4, 0, 0);

        // ---- Creature: it starts crawling toward the player right now and the menu closes ----
        var creature = MakeButton(font, "Creature", game.ApparitionNow);
        creature.HorizontalAlignment = HorizontalAlignment.Center;
        creature.Margin = new Thickness(0, 4, 0, 0);

        // ---- Eyeball: the same for the one that hangs above or behind him ----
        var eyeball = MakeButton(font, "Eyeball", game.FloatingEyeNow);
        eyeball.HorizontalAlignment = HorizontalAlignment.Center;
        eyeball.Margin = new Thickness(0, 4, 0, 0);

        var close = MakeButton(font, "Close", game.CloseModMenu);
        close.HorizontalAlignment = HorizontalAlignment.Center;
        close.Margin = new Thickness(0, 14, 0, 0);

        panel = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 32, 0),
            BackgroundColor = new Color(8, 8, 10, 235),
            BorderColor = new Color(70, 64, 56),
            BorderThickness = new Thickness(1, 1, 1, 1),
            Visibility = Visibility.Collapsed,
            Content = new Border
            {
                Margin = new Thickness(26, 24, 26, 24),
                Content = new StackPanel
                {
                    Orientation = Orientation.Vertical,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Children = { title, hint, spotLabel, spotRow, spotNow, batteryHeader, batterySlider, espRow, startDying, tvStatic, creature, eyeball, close },
                },
            },
        };
        Root = new Grid { Children = { esp.Root, panel } };
    }

    /// <summary>Shows the panel with the current values; <paramref name="toggleKey"/> is the key that opens and closes it.</summary>
    public void Open(Keys toggleKey)
    {
        hint.Text = Controls.KeyName(toggleKey) + " to close";
        IsOpen = true;
        draggingBattery = false;
        panel.Visibility = Visibility.Visible;
        spotIndex = game.ForcedSpot == null ? 0 : IndexOfSpot(game.ForcedSpot) + 1;
        RefreshSpot();
        RefreshNow();
        RefreshBattery();
        RefreshEsp();
    }

    public void Close()
    {
        IsOpen = false;
        draggingBattery = false;
        panel.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// Every frame: hover styling and live values while open, and the ESP marker.
    /// <paramref name="roundActive"/> is true while a round is on screen (playing, or paused by this menu).
    /// </summary>
    public void Update(InputManager input, bool roundActive)
    {
        if (IsOpen)
        {
            if (draggingBattery && !input.IsMouseButtonDown(MouseButton.Left)) draggingBattery = false; // released outside the slider

            foreach (var b in buttons)
            {
                var hovered = b.Button.MouseOverState == MouseOverState.MouseOverElement;
                var text = hovered ? Bone : Dim;
                if (b.Label.TextColor != text) b.Label.TextColor = text;
                var back = hovered ? HoverBack : Color.Transparent;
                if (b.Button.BackgroundColor != back) b.Button.BackgroundColor = back;
            }

            RefreshNow();
            RefreshBattery();
            RefreshEsp();
        }

        esp.Update(roundActive && EspEnabled ? game.BatteryPosition : null, camera);
    }

    // =====================================================================
    private void StepSpot(int delta)
    {
        var count = game.BatterySpots.Count + 1;
        spotIndex = ((spotIndex + delta) % count + count) % count;
        game.ForcedSpot = spotIndex == 0 ? null : game.BatterySpots[spotIndex - 1];
        game.RespawnBattery();
        RefreshSpot();
        RefreshNow();
    }

    private int IndexOfSpot(Entity spot)
    {
        var spots = game.BatterySpots;
        for (var i = 0; i < spots.Count; i++)
            if (spots[i] == spot) return i;
        return -1;
    }

    private void RefreshSpot() =>
        spotValue.Text = spotIndex == 0 ? "Random" : game.BatterySpots[spotIndex - 1].Name;

    private void RefreshNow()
    {
        var spot = game.CurrentSpot;
        if (spot == shownSpot) return;
        shownSpot = spot;
        spotNow.Text = spot == null ? NoSpotText : "Now at: " + spot.Name;
    }

    private void SetBatteryFromPointer(TouchEventArgs e)
    {
        // The slider's world matrix is centered on it; both are in the UI's virtual-resolution space.
        var left = batterySlider.WorldMatrix.TranslationVector.X - batterySlider.ActualWidth * 0.5f + SliderPad;
        var t = MathUtil.Clamp((e.WorldPosition.X - left) / SliderWidth, 0f, 1f);
        flashlight.BatteryRemaining = MathUtil.Clamp(MathF.Round(t * flashlight.BatteryDuration), 0f, flashlight.BatteryDuration);
        RefreshBattery();
    }

    private void RefreshBattery()
    {
        var remaining = MathUtil.Clamp(flashlight.BatteryRemaining, 0f, flashlight.BatteryDuration);
        if (remaining != shownBattery)
        {
            shownBattery = remaining;
            var t = flashlight.BatteryDuration > 0f ? remaining / flashlight.BatteryDuration : 0f;
            batteryFill.Width = SliderWidth * t;
            batteryThumb.Margin = new Thickness(SliderPad + (SliderWidth - ThumbWidth) * t, 0, 0, 0);
        }
        var seconds = (int)MathF.Round(remaining);
        if (seconds == shownSeconds) return;
        shownSeconds = seconds;
        batteryValue.Text = GameHud.FormatTime(remaining);
    }

    private void RefreshEsp()
    {
        var hovered = espBox.MouseOverState == MouseOverState.MouseOverElement;
        var color = hovered || EspEnabled ? Bone : Dim;
        if (espLabel.TextColor != color) espLabel.TextColor = color;
        if (espFrame.BorderColor != color) espFrame.BorderColor = color;
        var tick = EspEnabled ? Visibility.Visible : Visibility.Hidden;
        if (espTick.Visibility != tick) espTick.Visibility = tick;
    }

    private Button MakeButton(SpriteFont font, string text, Action onClick)
    {
        var label = Text(font, text, 22, Dim);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        var button = new Button
        {
            Content = label,
            Padding = new Thickness(14, 4, 14, 4),
            BackgroundColor = Color.Transparent,
        };
        button.Click += (_, _) => onClick();
        GameAudio.AddUiSounds(button);
        buttons.Add((button, label));
        return button;
    }

    private static TextBlock Text(SpriteFont font, string text, float size, Color color) => new TextBlock
    {
        Font = font,
        Text = text,
        TextSize = size,
        TextColor = color,
    };
}
