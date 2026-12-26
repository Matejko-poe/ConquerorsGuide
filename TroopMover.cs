using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using ExileCore2;
using ExileCore2.PoEMemory;
using ExileCore2.PoEMemory.Elements.Conquerors;
using ExileCore2.Shared;
using ExileCore2.Shared.Helpers;

namespace ConquerorsGuide;

/// <summary>
/// Moves stacks from Reserve Troops into the armies of the commanders, with the mouse, after a click on the button in the window. Every step
/// is checked in the data of the game before the next one. Only empty places are filled, and the wheel is never used. A moved mouse makes it wait, Escape or a closed
/// window end it.
/// </summary>
public sealed partial class TroopMover(GameController game)
{
    private const int PauseMs = 60, StepTimeoutMs = 5000, MaxGapMs = 500, MaxAttempts = 3, MaxArrowClicks = 100;
    private const float MouseTolerance = 80;

    private SyncTask<bool>? _task;
    private string? _why;
    private bool _halted, _handled, _needWindow, _dragging;
    private Vector2? _cursor;
    private long _last, _noteUntil;

    private sealed record Stack(Element Frame, int Count);

    public bool Busy => _task != null;
    public bool Good { get; private set; }
    public string Note { get; private set; } = "";
    public bool HasNote => Busy || Environment.TickCount64 < _noteUntil;

    public void Start(TroopMove[] moves)
    {
        if (Busy || moves.Length == 0) return;
        (_why, _halted, _needWindow, _cursor, _last) = (null, false, false, null, Environment.TickCount64);
        // The click on the overlay may have taken the focus from the game.
        if (!game.Window.IsForeground()) SetForegroundWindow(game.Window.Process.MainWindowHandle);
        Note = "Handing out troops...";
        _task = Run(moves);
    }

    public void Tick()
    {
        if (_task != null) TaskUtils.RunOrRestart(ref _task!, () => null!);
    }

    /// <summary>For an unloaded plugin or a lost game: nothing may stay pressed.</summary>
    public void Release()
    {
        if (_task == null) return;
        Input.KeyUp(Keys.ShiftKey);
        if (_dragging) Input.LeftUp();
        (_dragging, _task) = (false, null);
    }

    private async SyncTask<bool> Run(TroopMove[] moves)
    {
        var done = 0;
        var full = new HashSet<int>();
        try
        {
            if (await Open())
                foreach (var move in moves)
                {
                    Note = $"Handing out troops, {done + 1} of {moves.Length}: {(move.Join ? "joining the" : move.Count)} {move.Name} {(move.Join ? "of" : "to")} {move.Commander + 1} {Planner.CommanderNames[move.Commander]}. Esc stops.";
                    if (move.Join)
                    {
                        if (!await Join(move)) break;
                        done++;
                        continue;
                    }
                    if (Places(move.Commander).Any() && Target(move.Commander, move.Id) is null) { full.Add(move.Commander); continue; }
                    if (!await Give(move, full)) break;
                    done++;
                }
        }
        catch (Exception e) { Stop($"{e.GetType().Name}: {e.Message}"); }
        var names = string.Join(", ", full.Select(x => Planner.CommanderNames[x]));
        Good = _why == null;
        Note = (Good ? $"Done: {done} of {moves.Length} moved." : $"Stopped after {done} of {moves.Length}: {_why}.")
            + (names == "" ? "" : $" No free place left in the army of {names}.")
            + (Held() is { } held ? $" {held.Count} troops are still on the cursor: put them back into Reserve Troops." : "");
        _noteUntil = Environment.TickCount64 + 15000;
        DebugWindow.LogMsg("ConquerorsGuide: " + Note);
        return Good;
    }

    private ConquerorsArmyWindow? Window => game.IngameState.IngameUi.ConquerorsArmyWindow is { IsVisible: true } w ? w : null;

    private async SyncTask<bool> Open()
    {
        if (!await WaitFor(() => game.Window.IsForeground())) return Stop("the game is not in front");
        if (!await HandsOff()) return false;
        if (Window == null)
        {
            if (game.IngameState.IngameUi.WorldMap?.Conquerors?.Army?.ManageButton is not { IsVisible: true } button) return Stop("open the army window first");
            for (var attempt = 1; Window == null; attempt++)
            {
                if (await Click(button.GetClientRect().Center) && await WaitFor(() => Window != null)) break;
                if (_halted || attempt == MaxAttempts) return Stop("the army window did not open");
                (_why, _last) = (null, Environment.TickCount64);
                if (!await HandsOff()) return false;
            }
            if (!await Pause(300)) return false;
        }
        _needWindow = true;
        if (Held() != null) return Stop("something is already on the cursor");
        return Split(null) == null || Stop("a split window is already open");
    }

    /// <summary>The hand is still on the mouse after the click on the button, or took it in between: goes on once it rests.</summary>
    private async SyncTask<bool> HandsOff()
    {
        _cursor = null;
        var note = Note;
        Note = "Handing out troops: let go of the mouse, please. Esc stops.";
        var (rest, since, until) = (Input.MousePosition, Environment.TickCount64, Environment.TickCount64 + 20000);
        while (Environment.TickCount64 - since < 600)
        {
            if (Environment.TickCount64 > until) return Halt("the mouse kept moving");
            await TaskUtils.NextFrame();
            if (Stopped()) return false;
            if (Vector2.Distance(Input.MousePosition, rest) > 3) (rest, since) = (Input.MousePosition, Environment.TickCount64);
        }
        Note = note;
        return true;
    }

    /// <summary>One kind of troops, from as many stacks as it takes.</summary>
    private async SyncTask<bool> Give(TroopMove move, HashSet<int> full)
    {
        // Counted in the army itself: a stack that arrived while the mouse was being moved is not given twice.
        if (!await There(move.Commander)) return false;
        var before = InArmy(move.Commander, move.Id);
        for (var attempt = 1; ;)
        {
            if (!await There(move.Commander)) return false;
            var left = move.Count - (InArmy(move.Commander, move.Id) - before);
            if (left <= Tolerance(move.Count) && Held() == null) return true;
            if (Held() == null && Target(move.Commander, move.Id) == null) { full.Add(move.Commander); return true; }
            _handled = false;
            if (await Put(move, left)) { attempt = 1; continue; }
            // A moved mouse is a break, not a failure.
            if (!_handled) attempt++;
            if (_halted || attempt > MaxAttempts) return false;
            (_why, _last) = (null, Environment.TickCount64);
            if (!await HandsOff()) return false;
        }
    }

    private async SyncTask<bool> Put(TroopMove move, int want)
    {
        if (Held() is not { } held)
        {
            // Never scrolls: the wheel zooms the camera when it misses the list.
            var stacks = Reserve(move.Id).Where(InView).ToList();
            if (stacks.Count == 0) return Halt($"{move.Name} is not in sight: scroll the reserve to it and press the button again");
            // The smallest stack that is enough, otherwise the biggest there is.
            var stack = stacks.Where(x => x.Count >= want - Tolerance(want)).MinBy(x => x.Count) ?? stacks.MaxBy(x => x.Count)!;
            var count = Math.Min(want, stack.Count);
            if (stack.Count - count <= Tolerance(count))
            {
                if (!await ClickStack(move, stack.Count, false)) return false;
            }
            else if (!await SplitOff(move, stack.Count, count)) return false;
            if (!await WaitFor(() => Held()?.Id == move.Id)) return Stop($"{move.Name} was not picked up");
            held = Held()!.Value;
        }
        if (held.Id != move.Id) return Halt("something else is on the cursor");
        return await Drop(move);
    }

    /// <summary>Puts what is on the cursor onto the stack of the same kind, or onto an empty place when there is none or it takes no more.</summary>
    private async SyncTask<bool> Drop(TroopMove move)
    {
        if (Target(move.Commander, move.Id) is not { } place) return Halt("no free place");
        var before = InArmy(move.Commander, move.Id);
        if (!await Click(place.GetClientRect().Center)) return false;
        if (await WaitFor(() => Held() == null && InArmy(move.Commander, move.Id) > before)) return true;
        if (Stopped() || Held()?.Id != move.Id) return Stop($"{move.Name} did not arrive");
        if (Free(move.Commander) is not { } empty) return Halt($"the stack of {move.Name} takes no more and there is no free place");
        if (!await Click(empty.GetClientRect().Center)) return false;
        return await WaitFor(() => Held() == null && Troops(empty)?.Id == move.Id) || Stop($"{move.Name} did not arrive");
    }

    /// <summary>Makes one stack of all stacks of a kind in an army, the smallest first.</summary>
    private async SyncTask<bool> Join(TroopMove move)
    {
        List<Element> Stacks() => [.. Places(move.Commander).Where(x => Troops(x)?.Id == move.Id).OrderBy(x => Troops(x)!.Value.Count)];
        for (var attempt = 1; ;)
        {
            if (!await There(move.Commander)) return false;
            var before = Stacks();
            if (before.Count <= 1 && Held() == null) return true;
            _handled = false;
            if (await Step())
            {
                // A full stack takes no more: the rest went back to a place of its own.
                if (Stacks().Count >= before.Count) return true;
                attempt = 1;
                continue;
            }
            if (!_handled) attempt++;
            if (_halted || attempt > MaxAttempts) return false;
            (_why, _last) = (null, Environment.TickCount64);
            if (!await HandsOff()) return false;
        }

        async SyncTask<bool> Step()
        {
            if (Held() is not { } held)
            {
                if (!await Click(Stacks()[0].GetClientRect().Center)) return false;
                if (!await WaitFor(() => Held()?.Id == move.Id)) return Stop($"{move.Name} was not picked up");
            }
            else if (held.Id != move.Id) return Halt("something else is on the cursor");
            return await Drop(move);
        }
    }

    private async SyncTask<bool> ClickStack(TroopMove move, int count, bool shift)
    {
        Stack? Find() => Reserve(move.Id).FirstOrDefault(x => x.Count == count);
        if (Find() is not { } stack || !InView(stack)) return Stop("the reserve has changed");
        var aim = stack.Frame.GetClientRect().Center;
        if (!await MoveTo(aim)) return false;
        bool Same() => Find() is { } now && now.Frame.GetClientRect().Center == aim;
        if (!shift) return Same() ? await Click(aim) : Stop("the reserve has changed");
        Input.KeyDown(Keys.ShiftKey);
        try
        {
            if (!await Pause()) return false;
            return Same() ? await Click(aim) : Stop("the reserve has changed");
        }
        finally { Input.KeyUp(Keys.ShiftKey); }
    }

    private bool InView(Stack stack)
    {
        var rect = stack.Frame.GetClientRect();
        return Window?.ReserveList?.GetClientRect() is { } view && rect.Center.Y >= view.Top + rect.Height / 4 && rect.Center.Y <= view.Bottom - rect.Height / 4;
    }

    private async SyncTask<bool> SplitOff(TroopMove move, int stack, int count)
    {
        if (Split(move.Id) == null && !await ClickStack(move, stack, true)) return false;
        if (!await WaitFor(() => Split(move.Id) != null)) return Stop("the split window did not open");
        var slack = Tolerance(count);
        int Off() => Split(move.Id) is { } s ? count - s.SliderValue : 0;

        // The handle sits between two arrows, each about as wide as the bar is high.
        for (var drags = 0; Math.Abs(Off()) > slack && drags < 3; drags++)
        {
            if (Split(move.Id) is not { } window) return Stop("the split window closed");
            var bar = window.Slider.GetClientRect();
            float left = bar.X + bar.Height, width = bar.Width - 2 * bar.Height;
            if (width < bar.Height) break;
            Vector2 At(int value) => new(left + width * Math.Clamp(value / (float)window.SliderMax, 0, 1), bar.Center.Y);
            var (from, to) = (At(window.SliderValue), At(count));
            if (!await MoveTo(from) || Stopped()) return false;
            Input.LeftDown();
            _dragging = true;
            try
            {
                for (var step = 1; step <= 4; step++)
                {
                    if (!await MoveTo(Vector2.Lerp(from, to, step / 4f), 0)) return false;
                    Input.MouseMove();
                }
                if (!await Pause()) return false;
            }
            finally
            {
                Input.LeftUp();
                _dragging = false;
            }
            if (!await Pause()) return false;
        }
        for (var clicks = 0; Math.Abs(Off()) > slack; clicks++)
        {
            if (clicks == MaxArrowClicks || Split(move.Id) is not { } window) return Stop("the split could not be set");
            var (bar, value) = (window.Slider.GetClientRect(), window.SliderValue);
            if (!await Click(new(Off() < 0 ? bar.X + bar.Height / 4 : bar.Right - bar.Height / 4, bar.Center.Y))) return false;
            if (!await WaitFor(() => Split(move.Id) is { } now && now.SliderValue != value)) return Stop("the split did not change");
        }
        return Split(move.Id)?.SliderPanel?.GetChildAtIndex(1) is { } confirm ? await Click(confirm.GetClientRect().Center) : Stop("the split window closed");
    }

    /// <summary>A few troops more or fewer change nothing, and setting them exactly takes most of the time.</summary>
    private static int Tolerance(int count) => count / 20;

    // ---- what the game shows

    /// <summary>The first empty place in the army of a commander, null when all eight are taken.</summary>
    private Element? Free(int commander) => Places(commander).FirstOrDefault(x => x.AsObject<ConquerorsTroopFrame>().IsEmpty);

    /// <summary>Where troops of a kind go: onto their own kind, which takes no place, otherwise onto an empty one.</summary>
    private Element? Target(int commander, string id) => Places(commander).Where(x => Troops(x)?.Id == id).MaxBy(x => Troops(x)!.Value.Count) ?? Free(commander);

    private int InArmy(int commander, string id) => Places(commander).Select(Troops).Where(x => x?.Id == id).Sum(x => x!.Value.Count);

    /// <summary>The game rebuilds the list of armies after a change: wait until the commander is back in it.</summary>
    private async SyncTask<bool> There(int commander) =>
        Places(commander).Any() || await WaitFor(() => Places(commander).Any()) || Halt($"the army of {Planner.CommanderNames[commander]} is not in the window");

    private IEnumerable<Element> Places(int commander)
    {
        Element? army = Window;
        foreach (var c in new[] { 0, 0, 1, 0, 0, 1, commander, 1 }) army = army?.GetChildAtIndex(c);
        if (army?.GetChildAtIndex(0)?.Text?.StartsWith(Planner.CommanderNames[commander], StringComparison.Ordinal) != true) return []; // closed, or just being rebuilt
        return army.GetChildAtIndex(1)?.Children.Take(8) ?? [];
    }

    internal static (string Id, string Name, int Count)? Troops(Element element) =>
        element.AsObject<ConquerorsTroopFrame>() is { IsEmpty: false, Count: > 0 and <= 100000, TroopType: { Id: { Length: > 0 } id } type } frame ? (id, type.Name, frame.Count) : null;

    private List<Stack> Reserve(string id)
    {
        var found = new List<Stack>();
        if (Window?.ReserveList is { } list) Walk(list, 5);
        return found;

        void Walk(Element parent, int depth)
        {
            if (depth == 0) return;
            foreach (var child in parent.Children)
            {
                if (!child.IsVisibleLocal) continue;
                if (Troops(child) is { } troops) { if (troops.Id == id) found.Add(new(child, troops.Count)); }
                else Walk(child, depth - 1);
            }
        }
    }

    /// <summary>The troops on the cursor are a frame of their own at the top of the UI.</summary>
    private (string Id, string Name, int Count)? Held()
    {
        foreach (var top in game.IngameState.IngameUi.Children)
            if (top.IsVisible && top.GetChildAtIndex(0) is { ChildCount: > 0, IsVisibleLocal: true } frame && frame.AsObject<ConquerorsTroopFrame>().Portrait is { IsVisibleLocal: true }
                && Troops(frame) is { } held)
                return held;
        return null;
    }

    /// <summary>The open split window, of one kind of troops or of any.</summary>
    private ConquerorsConfirmationWindow? Split(string? id)
    {
        foreach (var top in game.IngameState.IngameUi.Children)
        {
            if (!top.IsVisible) continue;
            try
            {
                var window = top.AsObject<ConquerorsConfirmationWindow>();
                if (window.SourceFrame is { } source && Troops(source) is { } troops && (id == null || troops.Id == id) && window.Slider != null && window.SliderPanel != null
                    && window.SliderMax is > 0 and <= 100000 && window.SliderValue >= 0 && window.SliderValue <= window.SliderMax) return window;
            }
            catch (Exception) { /* another kind of window */ }
        }
        return null;
    }

    // ---- mouse

    private async SyncTask<bool> MoveTo(Vector2 point, int pause = PauseMs)
    {
        if (Stopped()) return false;
        if (point == _cursor) return true;
        Input.SetCursorPos(game.Window.GetWindowRectangleTimeCache.TopLeft + point);
        _cursor = point;
        return await Pause(pause);
    }

    private async SyncTask<bool> Click(Vector2 point)
    {
        if (!await MoveTo(point) || Stopped()) return false;
        Input.Click(MouseButtons.Left);
        return await Pause();
    }

    private async SyncTask<bool> Pause(int milliseconds = PauseMs)
    {
        var until = Environment.TickCount64 + milliseconds;
        do
        {
            await TaskUtils.NextFrame();
            if (Stopped()) return false;
        } while (Environment.TickCount64 < until);
        return true;
    }

    private async SyncTask<bool> WaitFor(Func<bool> condition)
    {
        for (var until = Environment.TickCount64 + StepTimeoutMs; !Stopped() && Environment.TickCount64 < until; await TaskUtils.NextFrame())
            if (condition()) return true;
        return false;
    }

    private bool Stopped()
    {
        if (_why != null) return true;
        var now = Environment.TickCount64;
        var gap = now - _last;
        _last = now;
        if (Input.GetKeyState(Keys.Escape)) Halt("Escape");
        else if (_cursor != null && !game.Window.IsForeground()) Halt("the game lost the focus");
        else if (_needWindow && Window == null) Halt("the army window was closed");
        else if (_cursor is { } at && Vector2.Distance(Input.MousePosition, at) is > MouseTolerance and var far) { _handled = true; Stop($"the mouse was moved by {far:0} pixels"); }
        else if (gap > MaxGapMs) Stop("the game paused");
        return _why != null;
    }

    /// <summary>A failed step: it is tried again.</summary>
    private bool Stop(string why)
    {
        _why ??= why;
        return false;
    }

    /// <summary>The player or the game ended it: never tried again.</summary>
    private bool Halt(string why)
    {
        _halted = true;
        return Stop(why);
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(IntPtr window);
}
