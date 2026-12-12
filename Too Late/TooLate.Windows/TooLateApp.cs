using Stride.Engine;
using TooLate;

// 1 ms timer resolution, so the frame rate limiter's short sleeps don't oversleep to ~15 ms (that made the caps undershoot).
WinTimer.timeBeginPeriod(1);
try
{
    using var game = new TooLateGame();
    game.WindowCreated += (_, _) =>
    {
        game.Window.Title = "Too Late";
        game.Window.AllowUserResizing = true;
    };
    game.Run();
}
finally
{
    WinTimer.timeEndPeriod(1);
}

internal static class WinTimer
{
    [System.Runtime.InteropServices.DllImport("winmm.dll")]
    internal static extern uint timeBeginPeriod(uint milliseconds);

    [System.Runtime.InteropServices.DllImport("winmm.dll")]
    internal static extern uint timeEndPeriod(uint milliseconds);
}

/// <summary>
/// The game, starting in the window mode and frame rate limit saved in the settings, with the scene loading behind
/// the game's own loading screen.
/// </summary>
internal sealed class TooLateGame : Game
{
    protected override void Initialize()
    {
        base.Initialize();
        LoadingScreen.Install(this);
    }

    protected override void BeginRun()
    {
        base.BeginRun();
        // The graphics device exists now, so the window can be switched to fullscreen if needed.
        var options = GameOptions.Load();
        GameOptions.ApplyWindowMode(this, options.WindowMode, force: true);
        GameOptions.ApplyFrameRateLimit(this, options.FpsLimit);
    }
}
