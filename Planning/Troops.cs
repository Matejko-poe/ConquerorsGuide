using System;
using System.Collections.Generic;
using System.Linq;

namespace ConquerorsGuide;

/// <summary>What one commander has and what the queue asks for.</summary>
/// <param name="Needs">Power for the maps already queued, 0 when they are not known.</param>
/// <param name="Each">Power an average map asks for.</param>
/// <param name="Minutes">Time an average map takes, walking included.</param>
/// <param name="Stands">What stands on the places of the army, null when it is not known.</param>
public sealed record Demand(double Has, double Needs, double Each, double Minutes, IReadOnlyList<Stand>? Stands = null);

/// <summary>Troops to be moved from the reserve into the army of a commander.</summary>
/// <param name="Join">Nothing comes from the reserve: the stacks of this kind in the army become one.</param>
public sealed record TroopMove(int Commander, string Id, string Name, int Count, bool Join = false);

/// <param name="Kept">Stays with the player: the kinds they fight with, filled up to the stock with others.</param>
/// <param name="Give">What to add to each commander.</param>
/// <param name="Battles">Own battles the kept troops last for, the first one included.</param>
public sealed record TroopPlan(Squad[] Kept, Squad[][] Give, double Battles)
{
    public double KeptPower => Kept.Sum(x => x.Power);
}

/// <summary>
/// Splits the troops. In this order: the kinds the player fights with stay, so does a stock for a number of battles, queued maps that lack
/// Power are covered, and the rest makes the three commanders about equally strong.
/// </summary>
public static class Troops
{
    /// <summary>A map has to be entered with the Power it asks for, the maps before it only cost what is lost on them.</summary>
    /// <param name="loss">Part of the Power a map asks for that is really lost there. 1 until it has been measured.</param>
    public static double NeedFor(int maps, double each, double loss) => maps <= 0 ? 0 : each * (1 + (maps - 1) * loss);
    public static int MapsFor(double power, double each, double loss) => power < each ? 0 : 1 + (int)((power - each) / Math.Max(1, each * loss) + 1e-6);

    /// <param name="fight">Power the player wants in the next own battle.</param>
    /// <param name="lostPerBattle">Power the player loses in one.</param>
    public static TroopPlan Split(IReadOnlyList<Squad> army, IReadOnlyList<Squad> reserve, IReadOnlySet<string> mine, double fight, double lostPerBattle, int battles,
        IReadOnlyList<Demand> commanders)
    {
        var stock = fight + Math.Max(0, battles - 1) * lostPerBattle;
        var kept = army.Concat(reserve.Where(x => mine.Contains(x.Id))).ToList();
        var others = reserve.Where(x => !mine.Contains(x.Id) && x.Count > 0).ToArray();
        var missing = stock - kept.Sum(x => x.Power);
        var total = others.Sum(x => x.Power);
        // The same part of every other kind, so that a mix stays at hand.
        var part = missing <= 0 || total <= 0 ? 0 : Math.Min(1, missing / total);
        var spare = new List<Squad>();
        foreach (var s in others)
        {
            var stay = (int)Math.Min(s.Count, Math.Ceiling(s.Count * part));
            if (stay > 0) kept.Add(s with { Count = stay });
            if (s.Count > stay) spare.Add(s with { Count = s.Count - stay });
        }
        var armies = Enumerable.Range(0, commanders.Count).Select(_ => new List<Squad>()).ToArray();
        var rooms = commanders.Select(x => new Room(x.Stands)).ToArray();
        // Queued maps first, the cheapest gap first: that saves the most queues when there is not enough for all.
        foreach (var i in Enumerable.Range(0, armies.Length).Where(x => commanders[x].Needs > commanders[x].Has).OrderBy(x => commanders[x].Needs - commanders[x].Has))
            armies[i].AddRange(Pick(spare, commanders[i].Needs - commanders[i].Has, rooms[i]));
        // What finds no place in any army stays in the reserve.
        foreach (var s in Level(spare, armies, commanders, rooms))
            if (kept.FindIndex(x => x.Id == s.Id) is >= 0 and var k) kept[k] = kept[k] with { Count = kept[k].Count + s.Count };
            else kept.Add(s);
        var give = armies.Select(a => a.GroupBy(x => x.Id).Select(g => g.First() with { Count = g.Sum(x => x.Count) }).OrderByDescending(x => x.Power).ToArray()).ToArray();
        var power = kept.Sum(x => x.Power);
        return new([.. kept], give, power < fight ? 0 : lostPerBattle > 0 ? 1 + (power - fight) / lostPerBattle : double.PositiveInfinity);
    }

    /// <summary>
    /// The rest makes the three about equally strong. Whole stacks where it can be: a stack is only split when it would lift its commander far
    /// above the others. Between commanders of about the same strength the one who has the kind already gets it, because that takes no place.
    /// </summary>
    /// <returns>What no commander has a place for.</returns>
    private static List<Squad> Level(List<Squad> spare, List<Squad>[] armies, IReadOnlyList<Demand> commanders, Room[] rooms)
    {
        const double close = 0.1;
        var left = new List<Squad>();
        if (armies.Length == 0) return spare;
        double Total(int i) => commanders[i].Has + armies[i].Sum(x => x.Power);
        // The height the Power reaches when it is poured in from below.
        var heights = Enumerable.Range(0, armies.Length).Select(Total).Order().ToArray();
        var rest = spare.Sum(x => x.Power);
        var level = heights[0];
        for (var n = 1; n <= heights.Length; n++)
        {
            level = (heights.Take(n).Sum() + rest) / n;
            if (n == heights.Length || level <= heights[n]) break;
        }
        for (var guard = 0; guard < 100 && spare.Where(x => x.Count > 0).MaxBy(x => x.Power) is { } stack; guard++)
        {
            spare.Remove(stack);
            var able = Enumerable.Range(0, armies.Length).Where(x => rooms[x].Fits(stack.Id)).ToArray();
            if (able.Length == 0) { left.Add(stack); continue; }
            var who = able.MinBy(x => Total(x) + (rooms[x].Has(stack.Id) ? 0 : level * close));
            rooms[who].Take(stack.Id);
            var gap = level - Total(who);
            var part = (int)Math.Ceiling(gap / stack.Each);
            if (stack.Power <= gap + level * close || gap < level * close || part >= stack.Count) armies[who].Add(stack);
            else
            {
                armies[who].Add(stack with { Count = part });
                spare.Add(stack with { Count = stack.Count - part });
            }
        }
        return left;
    }

    /// <summary>The eight places of an army. Troops of a kind that stands there already join it.</summary>
    private sealed class Room(IReadOnlyList<Stand>? stands)
    {
        private readonly HashSet<string> _kinds = [.. (stands ?? []).Select(x => x.Id).Where(x => x != "")];
        private int _free = Free(stands ?? []);
        public bool Has(string id) => _kinds.Contains(id);
        public bool Fits(string id) => Has(id) || _free > 0;
        public void Take(string id) { if (_kinds.Add(id)) _free--; }
    }

    /// <summary>Empty places once equal stacks have been joined.</summary>
    public static int Free(IReadOnlyList<Stand> stands) => Math.Max(0, 8 - stands.Count(x => x.Id == "") - stands.Select(x => x.Id).Where(x => x != "").Distinct().Count());

    private static Squad[] Pick(List<Squad> spare, double power, Room room)
    {
        var army = new List<Squad>();
        foreach (var k in Enumerable.Range(0, spare.Count).OrderByDescending(x => spare[x].Power).ToArray())
        {
            if (power <= 0.5) break;
            var count = (int)Math.Min(spare[k].Count, Math.Ceiling(power / spare[k].Each));
            if (count <= 0 || !room.Fits(spare[k].Id)) continue;
            room.Take(spare[k].Id);
            army.Add(spare[k] with { Count = count });
            spare[k] = spare[k] with { Count = spare[k].Count - count };
            power -= count * spare[k].Each;
        }
        return [.. army];
    }

    /// <summary>
    /// The split as moves: equal stacks are joined first, which makes room. Then those whose queue is at risk, then the biggest. A handful of
    /// troops is not worth the way.
    /// </summary>
    public static TroopMove[] Moves(IReadOnlyList<CommanderPlan> commanders, IReadOnlySet<string> mine, IReadOnlyList<Stand[]?> armies)
    {
        const double worthIt = 150;
        var joins = armies.SelectMany((a, i) => (a ?? []).Where(x => x.Id != "").GroupBy(x => x.Id).Where(g => g.Count() > 1)
            .Select(g => new TroopMove(i, g.Key, g.First().Name, g.Sum(x => x.Count), true)));
        return [.. joins, .. commanders.SelectMany((c, i) => c.Army.Where(x => !mine.Contains(x.Id)).GroupBy(x => (x.Id, x.Name)).Select(g => (c.Short, Power: g.Sum(x => x.Power), Move: new TroopMove(i, g.Key.Id, g.Key.Name, g.Sum(x => x.Count))))
                .Where(x => x.Power >= worthIt || x.Short > 0))
            .OrderByDescending(x => x.Short > 0).ThenByDescending(x => x.Power).Select(x => x.Move)];
    }

    /// <summary>What the player seems to fight with: Seraphs, and whatever stands in the own army.</summary>
    public static HashSet<string> Usual(WarState war) => [.. war.Army.Concat(war.Reserve).Where(x => x.Name.StartsWith("Seraph", StringComparison.Ordinal)).Concat(war.Army).Select(x => x.Id)];
}
