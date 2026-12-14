using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Games;
using Stride.Input;

namespace TooLate;

public enum QualityLevel { Low, Medium, High, Max }

public enum WindowMode { Fullscreen, FullscreenBorderless, Windowed }

/// <summary>How long the flashlight lasts in a round (see <see cref="GameManager"/>'s battery times).</summary>
public enum Difficulty { Easy, Medium, Hard }

/// <summary>
/// Player settings from the Settings menu. Saved between runs in %LOCALAPPDATA%\TooLate\settings.json.
/// </summary>
public sealed class GameOptions
{
    public const float MinFieldOfView = 60f;
    public const float MaxFieldOfView = 90f;

    /// <summary>Choices for <see cref="FpsLimit"/> in menu order; 0 means unlimited.</summary>
    public static readonly int[] FpsLimits = { 30, 60, 120, 144, 240, 0 };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Vertical field of view in degrees, <see cref="MinFieldOfView"/> to <see cref="MaxFieldOfView"/>.</summary>
    public float FieldOfView { get; set; } = 70f;
    public QualityLevel Quality { get; set; } = QualityLevel.Max;
    public WindowMode WindowMode { get; set; } = WindowMode.Windowed;
    /// <summary>Frame rate cap (one of <see cref="FpsLimits"/>); 0 = unlimited.</summary>
    public int FpsLimit { get; set; } = 0;
    /// <summary>Show a frames-per-second counter in a corner of the screen.</summary>
    public bool ShowFps { get; set; }
    /// <summary>The crouch key toggles crouching on and off instead of being held down.</summary>
    public bool ToggleCrouch { get; set; }
    /// <summary>The difficulty last picked when starting a round; preselected the next time.</summary>
    public Difficulty Difficulty { get; set; } = Difficulty.Medium;
    /// <summary>
    /// Highest level the player can start: 1 until the first room has been won once, then 2. From 2 on, Start Game
    /// shows the level path (<see cref="GameMenu.Screen.Levels"/>) instead of going straight to the first room.
    /// </summary>
    public int UnlockedLevel { get; set; } = 1;

    /// <summary>Key of every <see cref="GameAction"/>, indexed by the action's value.</summary>
    private readonly Keys[] keys = Controls.DefaultKeys();

    /// <summary>
    /// Saved form of the keybinds: action name → key. Unknown names are ignored and missing actions keep their
    /// default, so settings files from older or newer versions still load.
    /// </summary>
    public Dictionary<string, Keys> Keybinds
    {
        get
        {
            var saved = new Dictionary<string, Keys>(keys.Length);
            foreach (var (action, _, _) in Controls.Actions) saved[action.ToString()] = keys[(int)action];
            return saved;
        }
        set
        {
            if (value == null) return;
            foreach (var (action, _, _) in Controls.Actions)
                if (value.TryGetValue(action.ToString(), out var key) && key != Keys.None && key != Keys.Escape)
                    keys[(int)action] = key;
        }
    }

    /// <summary>Key bound to <paramref name="action"/>.</summary>
    public Keys Key(GameAction action) => keys[(int)action];

    /// <summary>
    /// Binds <paramref name="key"/> to <paramref name="action"/>. An action that already had this key gets
    /// <paramref name="action"/>'s old key, so one key never does two things.
    /// </summary>
    public void Bind(GameAction action, Keys key)
    {
        var old = keys[(int)action];
        for (var i = 0; i < keys.Length; i++)
            if (keys[i] == key) keys[i] = old;
        keys[(int)action] = key;
    }

    /// <summary>Every action back on its default key.</summary>
    public void ResetKeybinds() => Controls.DefaultKeys().CopyTo(keys, 0);

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TooLate", "settings.json");

    /// <summary>Saved settings, or the defaults when there are none yet or the file is unreadable.</summary>
    public static GameOptions Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var options = JsonSerializer.Deserialize<GameOptions>(File.ReadAllText(FilePath), JsonOptions) ?? new GameOptions();
                options.FieldOfView = MathUtil.Clamp(options.FieldOfView, MinFieldOfView, MaxFieldOfView);
                if (Array.IndexOf(FpsLimits, options.FpsLimit) < 0) options.FpsLimit = 0;
                return options;
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            // A broken settings file just means the defaults are used (and rewritten on the next save).
        }
        return new GameOptions();
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
    }

    /// <summary>
    /// Applies the settings to the running game. <paramref name="context"/> is any script on the player's Camera entity
    /// (the one with <see cref="PlayerController"/> and <see cref="Flashlight"/>).
    /// </summary>
    public void Apply(ScriptComponent context)
    {
        var fov = MathUtil.Clamp(FieldOfView, MinFieldOfView, MaxFieldOfView);
        var player = context.Entity.Get<PlayerController>();
        if (player != null)
        {
            player.FieldOfView = fov;
            player.Options = this;
        }
        var camera = context.Entity.Get<CameraComponent>();
        if (camera != null) camera.VerticalFieldOfView = fov;

        var flashlight = context.Entity.Get<Flashlight>();
        if (flashlight != null) flashlight.Quality = Quality;
        var textures = context.Services.GetService<TextureStreamer>();
        if (textures != null) textures.Quality = Quality;

        if (context.Game is Game game)
        {
            ApplyWindowMode(game, WindowMode);
            ApplyFrameRateLimit(game, FpsLimit);
        }
    }

    /// <summary>
    /// Turns vsync off and caps the frame rate at <paramref name="fpsLimit"/> frames per second (0 = unlimited).
    /// Uses Stride's precise throttler: it sleeps most of the wait and spins the last bit, and carries the error
    /// over to the next frame, so the average matches the cap.
    /// </summary>
    public static void ApplyFrameRateLimit(Game game, int fpsLimit)
    {
        if (game.GraphicsDeviceManager != null) game.GraphicsDeviceManager.SynchronizeWithVerticalRetrace = false;
        var presenter = game.GraphicsDevice?.Presenter;
        if (presenter != null) presenter.PresentInterval = Stride.Graphics.PresentInterval.Immediate;

        var throttler = game.WindowMinimumUpdateRate;
        if (fpsLimit > 0)
        {
            throttler.SetToPreciseAuto();
            throttler.SetMaxFrequency(fpsLimit);
        }
        else
        {
            throttler.SetToStandard();
            throttler.MinimumElapsedTime = TimeSpan.Zero;
        }
    }

    /// <summary>Windowed size in pixels.</summary>
    public static readonly Int2 WindowedSize = new(1280, 720);

    private static WindowMode? appliedWindowMode;
    private static WindowMode? pendingWindowMode;

    /// <summary>
    /// Switches the game window to <paramref name="mode"/>. Does nothing when that mode is already applied (so the
    /// player's own window size is kept), unless <paramref name="force"/> is set. Call once the graphics device exists.
    /// </summary>
    public static void ApplyWindowMode(Game game, WindowMode mode, bool force = false)
    {
        if (!force && appliedWindowMode == mode) return;
        pendingWindowMode = null;
        var window = game.Window;
        var device = game.GraphicsDeviceManager;
        if (window == null || device == null || game.GraphicsDevice == null) return;

        var screen = CurrentMonitorBounds(game);
        switch (mode)
        {
            case WindowMode.Fullscreen:
                if (!device.IsFullScreen && window.IsBorderLess)
                {
                    // Going straight from the desktop-sized borderless window to exclusive fullscreen crashes inside
                    // Stride/DXGI. Windowed -> fullscreen works, so go through a normal window for a couple of frames.
                    ApplyWindowMode(game, WindowMode.Windowed, force: true);
                    pendingWindowMode = WindowMode.Fullscreen;
                    game.Script.AddTask(async () =>
                    {
                        await game.Script.NextFrame();
                        await game.Script.NextFrame();
                        // Skip if another mode was picked meanwhile.
                        if (pendingWindowMode == WindowMode.Fullscreen) ApplyWindowMode(game, WindowMode.Fullscreen, force: true);
                    });
                    return;
                }
                // Exclusive fullscreen at the desktop resolution.
                window.IsBorderLess = false;
                device.PreferredBackBufferWidth = screen.Width;
                device.PreferredBackBufferHeight = screen.Height;
                device.IsFullScreen = true;
                device.ApplyChanges();
                break;

            case WindowMode.FullscreenBorderless:
                // A normal window without border covering the whole monitor.
                LeaveExclusiveFullscreen(device, screen.Width, screen.Height);
                window.IsBorderLess = true;
                window.SetSize(new Int2(screen.Width, screen.Height));
                window.Position = new Int2(screen.X, screen.Y);
                break;

            default:
                LeaveExclusiveFullscreen(device, WindowedSize.X, WindowedSize.Y);
                window.IsBorderLess = false;
                window.AllowUserResizing = true;
                window.SetSize(WindowedSize);
                window.Position = new Int2(
                    screen.X + Math.Max(0, (screen.Width - WindowedSize.X) / 2),
                    screen.Y + Math.Max(0, (screen.Height - WindowedSize.Y) / 2));
                break;
        }
        appliedWindowMode = mode;
    }

    private static void LeaveExclusiveFullscreen(GraphicsDeviceManager device, int width, int height)
    {
        if (!device.IsFullScreen)
        {
            device.PreferredBackBufferWidth = width;
            device.PreferredBackBufferHeight = height;
            return;
        }

        device.IsFullScreen = false;
        device.ApplyChanges();

        // A flip-model swap chain must resize its buffers after leaving exclusive fullscreen, otherwise the next
        // Present fails (DXGI_ERROR_INVALID_CALL, the game crashes). Stride skips that resize when the size stays
        // the same, so force a real size change; the window size set afterwards brings it to the final size.
        if (device.PreferredBackBufferWidth == width && device.PreferredBackBufferHeight == height) height -= 1;
        device.PreferredBackBufferWidth = width;
        device.PreferredBackBufferHeight = height;
        device.ApplyChanges();
    }

    /// <summary>Desktop rectangle (pixels) of the monitor the window is on.</summary>
    private static Rectangle CurrentMonitorBounds(Game game)
    {
        var outputs = game.GraphicsDevice.Adapter.Outputs;
        if (outputs.Length == 0) return new Rectangle(0, 0, WindowedSize.X, WindowedSize.Y);

        var client = game.Window.ClientBounds;
        var center = game.Window.Position + new Int2(client.Width / 2, client.Height / 2);
        foreach (var output in outputs)
        {
            var bounds = output.DesktopBounds;
            if (bounds.Width > 0 && bounds.Contains(center.X, center.Y)) return bounds;
        }
        return outputs[0].DesktopBounds;
    }
}
