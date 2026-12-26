using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ExileCore2;
using ExileCore2.PoEMemory;
using ExileCore2.Shared;

namespace ConquerorsGuide;

/// <summary>
/// Clicks castles in the Faction Influence Panel, which moves the atlas there: one to travel to, or all of them in turn, so that the battles
/// around each are seen and remembered. The wheel is only used over the list of the panel, elsewhere it would zoom.
/// </summary>
public sealed class CastleTravel(GameController game, GameReader reader) : Hand(game)
{
    private const int MaxAttempts = 3, MaxTurns = 40, LoadMs = 1200, LoadTimeoutMs = 6000;
    private readonly InfluencePanel _panel = new(game);
    private bool _needPanel;

    protected override string Job => "Travelling";
    protected override string? Lost => !reader.War.AtlasOpen ? "the atlas was closed" : _needPanel && _panel.Window == null ? "the Faction Influence Panel was closed" : null;

    /// <summary>Moves the atlas to one castle and closes the panel.</summary>
    public void Travel(HeldCastle castle) => Begin(() => Go(castle), () => _needPanel = false);

    /// <summary>Opens the panel to read the castles, then looks at each, those not seen for the longest time first.</summary>
    public void Scan() => Begin(LookAround, () => _needPanel = false);

    private async SyncTask<bool> Go(HeldCastle castle)
    {
        Note = $"Travelling to {castle.Name}. Esc stops.";
        try
        {
            if (await Open() && await Click(castle)) await Shut();
        }
        catch (Exception e) { Stop($"{e.GetType().Name}: {e.Message}"); }
        return End(Why == null ? $"This is {castle.Name}." : $"Not at {castle.Name}: {Why}.", Why == null ? 2500 : 15000);
    }

    private async SyncTask<bool> LookAround()
    {
        var (done, all) = (0, 0);
        try
        {
            if (await Open() && (await WaitFor(() => reader.CastlesReadAt > 0 && reader.War.Castles.Length > 0) || Halt("the castles could not be read: untick Only My Castles")))
            {
                var list = reader.War.Castles.OrderBy(x => reader.War.SeenAt.GetValueOrDefault(x.At)).ToArray();
                all = list.Length;
                foreach (var castle in list)
                {
                    Note = $"Looking at your castles, {done + 1} of {all}: {castle.Name}. Esc stops.";
                    if (!await Click(castle) || !await Loaded(castle)) break;
                    done++;
                }
                if (Why == null) await Shut();
            }
        }
        catch (Exception e) { Stop($"{e.GetType().Name}: {e.Message}"); }
        var battles = reader.War.Castles.Sum(x => reader.War.BattlesAt(x).Length);
        return End((Why == null ? $"Done: {done} castles looked at." : $"Stopped after {done} of {all} castles: {Why}. The next scan goes on from there.") + $" {battles} battles are open around them.", 15000);
    }

    private async SyncTask<bool> Open()
    {
        if (!await WaitFor(() => Game.Window.IsForeground())) return Stop("the game is not in front");
        if (!await HandsOff(300)) return false;
        if (_panel.Window == null)
        {
            if (_panel.Button is not { } button) return Halt("the button of the Faction Influence Panel was not found, open the panel first");
            if (!await Click(button.GetClientRect().Center)) return false;
            if (!await WaitFor(() => _panel.Window != null && _panel.Rows.Count > 0)) return Stop("the Faction Influence Panel did not open");
            if (!await Pause(300)) return false; // it slides in
        }
        _needPanel = true;
        return true;
    }

    private async SyncTask<bool> Shut()
    {
        _needPanel = false;
        if (_panel.Close is { } close && await Click(close.GetClientRect().Center)) await WaitFor(() => _panel.Window == null, 1000);
        return true;
    }

    /// <summary>Up to three times: the game may miss a click, and a moved mouse is a break, not a failure.</summary>
    private async SyncTask<bool> Click(HeldCastle castle)
    {
        for (var attempt = 1; ;)
        {
            Handled = false;
            if (await ClickRow(castle, attempt)) return true;
            Told?.Invoke($"{castle.Name}, attempt {attempt}: {Why}");
            if (!Handled) attempt++;
            if (Halted || attempt > MaxAttempts) return false;
            Retry();
            if (!await HandsOff(300)) return false;
        }
    }

    private async SyncTask<bool> ClickRow(HeldCastle castle, int attempt)
    {
        if (!await Bring(castle.Name)) return false;
        // The name first, then the middle of the row.
        Vector2? Aim() => _panel.Row(castle.Name) is not { } row ? null
            : attempt % 2 == 1 && row.GetChildAtIndex(0)?.GetClientRect() is { Width: > 0 } name ? new(name.Left + Math.Min(name.Width / 2, name.Height * 2), name.Center.Y) : row.GetClientRect().Center;
        if (Aim() is not { } aim) return Stop("the list has changed");
        if (!await MoveTo(aim)) return false;
        if (Aim() is not { } still || Vector2.Distance(still, aim) > 2) return Stop("the list was still moving");
        var before = Spot(castle.At);
        return await Click(aim) && await Arrived(castle, before);
    }

    /// <summary>Turns the wheel until the row is in sight and has come to rest: the list glides on for a moment after every turn.</summary>
    private async SyncTask<bool> Bring(string castle)
    {
        var step = 0f;
        for (var (turn, stuck) = (0, 0); ; turn++)
        {
            if (!await Rested(castle)) return Halt($"{castle} is not in the list: your faction has lost it, or Only My Castles is ticked");
            if (_panel.View?.GetClientRect() is not { Height: > 0 } view || _panel.Row(castle)?.GetClientRect() is not { } rect) return Stop("the list was not found");
            var off = rect.Top < view.Top ? view.Top - rect.Top : Math.Max(0, rect.Bottom - view.Bottom);
            if (off <= 2) return true;
            if (turn == MaxTurns || stuck == 3) return Stop("the list does not scroll");
            if (!await MoveTo(view.Center)) return false;
            // Only while the mouse is over the list.
            if (!view.Contains(Input.MousePosition.X, Input.MousePosition.Y)) return Stop("the mouse is not over the list");
            // The first turn shows how far one goes, then as many at once as it takes.
            var clicks = step > 1 ? Math.Clamp((int)MathF.Ceiling(off / step), 1, 10) : 1;
            Input.VerticalScroll(rect.Top < view.Top, clicks);
            await WaitFor(() => _panel.Row(castle)?.GetClientRect().Top != rect.Top, 400);
            if (!await Rested(castle)) return Stop("the list has changed");
            var moved = Math.Abs((_panel.Row(castle)?.GetClientRect().Top ?? rect.Top) - rect.Top);
            stuck = moved > 1 ? 0 : stuck + 1;
            if (moved > 1) step = moved / clicks;
        }
    }

    /// <summary>The row has not moved for a moment. False when it is not in the list.</summary>
    private async SyncTask<bool> Rested(string castle)
    {
        var (last, since) = (float.NaN, Environment.TickCount64);
        return await WaitFor(() =>
        {
            var now = _panel.Row(castle)?.GetClientRect().Top ?? float.NaN;
            if (!(Math.Abs(now - last) < 0.5f)) (last, since) = (now, Environment.TickCount64);
            return !float.IsNaN(now) && Environment.TickCount64 - since >= 150;
        }, 3000);
    }

    /// <summary>The atlas has moved to the castle and come to rest. One that was in the middle already does not move.</summary>
    private async SyncTask<bool> Arrived(HeldCastle castle, Vector2? before)
    {
        Vector2? last = null;
        var since = Environment.TickCount64;
        return await WaitFor(() =>
        {
            var at = Spot(castle.At);
            if (at is not { } now || last is not { } was || Vector2.Distance(now, was) > 2) (last, since) = (at, Environment.TickCount64);
            if (at is not { } here || Environment.TickCount64 - since <= 250) return false;
            var all = Game.Window.GetWindowRectangleTimeCache.Size;
            return before is not { } from || Vector2.Distance(from, here) > 5 || Math.Abs(here.X / all.X - 0.5f) < 0.25f && Math.Abs(here.Y / all.Y - 0.5f) < 0.25f;
        }, 3000) || Stop("the atlas did not move after the click");
    }

    private Vector2? Spot(Pt at)
    {
        if (!reader.Positions.TryGetValue(at, out var world) || Game.IngameState.IngameUi.WorldMap?.AtlasPanel?.Camera?.Snapshot is not { } camera) return null;
        var (p, all) = (camera.WorldToScreen(world), Game.Window.GetWindowRectangleTimeCache.Size);
        return float.IsFinite(p.X) && float.IsFinite(p.Y) && p.X > 0 && p.Y > 0 && p.X < all.X && p.Y < all.Y ? p : null;
    }

    /// <summary>The game has loaded what lies around the castle and the guide has read all of it.</summary>
    private async SyncTask<bool> Loaded(HeldCastle castle)
    {
        var (from, count, since) = (Environment.TickCount64, -1, Environment.TickCount64);
        var pass = reader.Passes;
        await WaitFor(() =>
        {
            var now = Environment.TickCount64;
            if (reader.Count != count) (count, since, pass) = (reader.Count, now, reader.Passes);
            return now - from > LoadMs && now - since > 400 && reader.Passes >= pass + 2;
        }, LoadTimeoutMs);
        if (Why != null) return false;
        reader.War.SeenAt[castle.At] = DateTime.Now;
        return true;
    }
}
