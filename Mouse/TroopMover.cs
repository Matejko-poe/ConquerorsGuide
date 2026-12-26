using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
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
public sealed class TroopMover(GameController game) : Hand(game)
{
    private const int MaxAttempts = 3, MaxArrowClicks = 100;

    private bool _needWindow;

    private sealed record Stack(Element Frame, int Count);

    protected override string Job => "Handing out troops";
    protected override string? Lost => _needWindow && Window == null ? "the army window was closed" : null;

    public void Start(TroopMove[] moves)
    {
        if (moves.Length == 0) return;
        Begin(() => Run(moves), () => _needWindow = false);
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
        var good = Why == null;
        return End((good ? $"Done: {done} of {moves.Length} moved." : $"Stopped after {done} of {moves.Length}: {Why}.")
            + (names == "" ? "" : $" No free place left in the army of {names}.")
            + (Held() is { } held ? $" {held.Count} troops are still on the cursor: put them back into Reserve Troops." : ""), 15000);
    }

    private ConquerorsArmyWindow? Window => Game.IngameState.IngameUi.ConquerorsArmyWindow is { IsVisible: true } w ? w : null;

    private async SyncTask<bool> Open()
    {
        if (!await WaitFor(() => Game.Window.IsForeground())) return Stop("the game is not in front");
        if (!await HandsOff()) return false;
        if (Window == null)
        {
            if (Game.IngameState.IngameUi.WorldMap?.Conquerors?.Army?.ManageButton is not { IsVisible: true } button) return Stop("open the army window first");
            for (var attempt = 1; Window == null; attempt++)
            {
                if (await Click(button.GetClientRect().Center) && await WaitFor(() => Window != null)) break;
                if (Halted || attempt == MaxAttempts) return Stop("the army window did not open");
                Retry();
                if (!await HandsOff()) return false;
            }
            if (!await Pause(300)) return false;
        }
        _needWindow = true;
        if (Held() != null) return Stop("something is already on the cursor");
        return Split(null) == null || Stop("a split window is already open");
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
            Handled = false;
            if (await Put(move, left)) { attempt = 1; continue; }
            // A moved mouse is a break, not a failure.
            if (!Handled) attempt++;
            if (Halted || attempt > MaxAttempts) return false;
            Retry();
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
            Handled = false;
            if (await Step())
            {
                // A full stack takes no more: the rest went back to a place of its own.
                if (Stacks().Count >= before.Count) return true;
                attempt = 1;
                continue;
            }
            if (!Handled) attempt++;
            if (Halted || attempt > MaxAttempts) return false;
            Retry();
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
            Dragging = true;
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
                Dragging = false;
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
        foreach (var top in Game.IngameState.IngameUi.Children)
            if (top.IsVisible && top.GetChildAtIndex(0) is { ChildCount: > 0, IsVisibleLocal: true } frame && frame.AsObject<ConquerorsTroopFrame>().Portrait is { IsVisibleLocal: true }
                && Troops(frame) is { } held)
                return held;
        return null;
    }

    /// <summary>The open split window, of one kind of troops or of any.</summary>
    private ConquerorsConfirmationWindow? Split(string? id)
    {
        foreach (var top in Game.IngameState.IngameUi.Children)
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
}
