using System;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using ExileCore2;
using ExileCore2.Shared;

namespace ConquerorsGuide;

/// <summary>
/// Something done with the mouse after a click on a button of the plugin, never on its own. A moved mouse makes it wait, Escape ends it.
/// </summary>
public abstract partial class Hand(GameController game)
{
    private const int PauseMs = 60, StepTimeoutMs = 5000, MaxGapMs = 500;
    private const float MouseTolerance = 80;

    private SyncTask<bool>? _task;
    private Vector2? _cursor;
    private long _last, _noteUntil;

    protected GameController Game { get; } = game;
    /// <summary>What it does, as the start of a sentence.</summary>
    protected abstract string Job { get; }
    /// <summary>Why it cannot go on, null while everything it needs is there.</summary>
    protected virtual string? Lost => null;
    protected string? Why { get; private set; }
    /// <summary>Ended for good, or only waiting for the mouse to rest.</summary>
    protected bool Halted, Handled;
    protected bool Dragging;

    /// <summary>Told how it went, for the log.</summary>
    public Action<string>? Told;

    public bool Busy => _task != null;
    public bool Good { get; private set; }
    public string Note { get; protected set; } = "";
    public bool HasNote => Busy || Environment.TickCount64 < _noteUntil;

    protected void Begin(Func<SyncTask<bool>> work, Action reset)
    {
        if (Busy) return;
        (Why, Halted, _cursor, _last) = (null, false, null, Environment.TickCount64);
        reset();
        // The click on the overlay may have taken the focus from the game.
        if (!Game.Window.IsForeground()) SetForegroundWindow(Game.Window.Process.MainWindowHandle);
        Note = Job + "...";
        _task = work();
    }

    protected bool End(string note, int show)
    {
        Good = Why == null;
        Note = note;
        _noteUntil = Environment.TickCount64 + show;
        DebugWindow.LogMsg("ConquerorsGuide: " + Note);
        Told?.Invoke(note);
        return Good;
    }

    /// <summary>A step failed and is tried once more.</summary>
    protected void Retry() => (Why, _last) = (null, Environment.TickCount64);

    public void Tick()
    {
        if (_task != null) TaskUtils.RunOrRestart(ref _task!, () => null!);
    }

    /// <summary>For an unloaded plugin or a lost game: nothing may stay pressed.</summary>
    public void Release()
    {
        if (_task == null) return;
        Input.KeyUp(Keys.ShiftKey);
        if (Dragging) Input.LeftUp();
        (Dragging, _task) = (false, null);
    }

    /// <summary>The hand is still on the mouse after the click on the button, or took it in between: goes on once it rests.</summary>
    protected async SyncTask<bool> HandsOff(int rest = 600)
    {
        _cursor = null;
        var note = Note;
        Note = $"{Job}: let go of the mouse, please. Esc stops.";
        var (at, since, until) = (Input.MousePosition, Environment.TickCount64, Environment.TickCount64 + 20000);
        while (Environment.TickCount64 - since < rest)
        {
            if (Environment.TickCount64 > until) return Halt("the mouse kept moving");
            await TaskUtils.NextFrame();
            if (Stopped()) return false;
            if (Vector2.Distance(Input.MousePosition, at) > 3) (at, since) = (Input.MousePosition, Environment.TickCount64);
        }
        Note = note;
        return true;
    }

    protected async SyncTask<bool> MoveTo(Vector2 point, int pause = PauseMs)
    {
        if (Stopped()) return false;
        if (point == _cursor) return true;
        Input.SetCursorPos(Game.Window.GetWindowRectangleTimeCache.TopLeft + point);
        _cursor = point;
        return await Pause(pause);
    }

    protected async SyncTask<bool> Click(Vector2 point)
    {
        if (!await MoveTo(point) || Stopped()) return false;
        Input.Click(MouseButtons.Left);
        return await Pause();
    }

    protected async SyncTask<bool> Pause(int milliseconds = PauseMs)
    {
        var until = Environment.TickCount64 + milliseconds;
        do
        {
            await TaskUtils.NextFrame();
            if (Stopped()) return false;
        } while (Environment.TickCount64 < until);
        return true;
    }

    protected async SyncTask<bool> WaitFor(Func<bool> condition, int timeout = StepTimeoutMs)
    {
        for (var until = Environment.TickCount64 + timeout; !Stopped() && Environment.TickCount64 < until; await TaskUtils.NextFrame())
            if (condition()) return true;
        return false;
    }

    protected bool Stopped()
    {
        if (Why != null) return true;
        var now = Environment.TickCount64;
        var gap = now - _last;
        _last = now;
        if (Input.GetKeyState(Keys.Escape)) Halt("Escape");
        else if (_cursor != null && !Game.Window.IsForeground()) Halt("the game lost the focus");
        else if (Lost is { } lost) Halt(lost);
        else if (_cursor is { } at && Vector2.Distance(Input.MousePosition, at) is > MouseTolerance and var far) { Handled = true; Stop($"the mouse was moved by {far:0} pixels"); }
        else if (gap > MaxGapMs) Stop("the game paused");
        return Why != null;
    }

    /// <summary>A failed step: it is tried again.</summary>
    protected bool Stop(string why)
    {
        Why ??= why;
        return false;
    }

    /// <summary>The player or the game ended it: never tried again.</summary>
    protected bool Halt(string why)
    {
        Halted = true;
        return Stop(why);
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(IntPtr window);
}
