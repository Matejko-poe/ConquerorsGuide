using System;
using System.Runtime.InteropServices;

namespace ConquerorsGuide;

/// <summary>
/// Keeps the game in front while the guide window is clicked. A click on the overlay would normally activate it, and the game zooms all the
/// way in when it comes back to the front. Only while the mouse is over the guide window: other windows of the HUD may need the keyboard.
/// </summary>
internal static partial class GameFocus
{
    private const int ExStyle = -20;
    private const nint NoActivate = 0x08000000;
    private static nint _overlay;

    /// <summary>Set by every window of the plugin that has the mouse over it in this frame.</summary>
    public static bool Over;

    private struct Spot { public int X, Y; }

    /// <summary>Once a frame, after all windows.</summary>
    public static void Keep()
    {
        var over = Over;
        Over = false;
        if (!over) { Release(); return; }
        // The overlay lets the mouse through until it wants it, then it is the window under the cursor.
        if (!GetCursorPos(out var at) || WindowFromPoint(at) is not (not 0 and var window)) return;
        _ = GetWindowThreadProcessId(window, out var process);
        if (process != Environment.ProcessId) return;
        var style = GetWindowLongPtr(window, ExStyle);
        if ((style & NoActivate) != 0) return;
        SetWindowLongPtr(window, ExStyle, style | NoActivate);
        _overlay = window;
    }

    public static void Release()
    {
        if (_overlay == 0) return;
        SetWindowLongPtr(_overlay, ExStyle, GetWindowLongPtr(_overlay, ExStyle) & ~NoActivate);
        _overlay = 0;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out Spot point);

    [LibraryImport("user32.dll")]
    private static partial nint WindowFromPoint(Spot point);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out int process);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtr(nint window, int index);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial nint SetWindowLongPtr(nint window, int index, nint value);
}
