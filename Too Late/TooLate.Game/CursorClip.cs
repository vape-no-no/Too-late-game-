using System;
using System.Runtime.InteropServices;
using Stride.Games;

namespace TooLate;

/// <summary>
/// Confines the OS cursor to the game window's client area (Win32 ClipCursor) so it can never leave the window or
/// click other windows while the mouse is captured for looking around. No-op on other platforms.
/// </summary>
internal static class CursorClip
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [DllImport("user32.dll", EntryPoint = "ClipCursor")]
    private static extern bool ClipCursorTo(in Rect rect);

    [DllImport("user32.dll", EntryPoint = "ClipCursor")]
    private static extern bool ClipCursorFree(IntPtr none);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr window, out Rect rect);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr window, ref Point point);

    private static bool clipped;

    /// <summary>
    /// Clips the cursor to the window's client area. Called every frame while captured: Windows drops the clip on
    /// focus changes, and the client area moves on resize / window-mode changes.
    /// </summary>
    public static void Confine(GameWindow window)
    {
        if (!OperatingSystem.IsWindows()) return;
        var handle = window?.NativeWindow?.Handle ?? IntPtr.Zero;
        if (handle == IntPtr.Zero || !GetClientRect(handle, out var client)) return;

        var topLeft = new Point { X = client.Left, Y = client.Top };
        var bottomRight = new Point { X = client.Right, Y = client.Bottom };
        if (!ClientToScreen(handle, ref topLeft) || !ClientToScreen(handle, ref bottomRight)) return;
        if (bottomRight.X <= topLeft.X || bottomRight.Y <= topLeft.Y) return; // minimized

        clipped = ClipCursorTo(new Rect { Left = topLeft.X, Top = topLeft.Y, Right = bottomRight.X, Bottom = bottomRight.Y });
    }

    /// <summary>Lets the cursor move freely again.</summary>
    public static void Release()
    {
        if (!clipped || !OperatingSystem.IsWindows()) return;
        ClipCursorFree(IntPtr.Zero);
        clipped = false;
    }
}
