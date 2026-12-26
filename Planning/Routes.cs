using System;
using System.Collections.Generic;
using System.Linq;

namespace ConquerorsGuide;

/// <param name="Start">Where the commander is, or the map they are busy with.</param>
/// <param name="Best">The queued maps in the order with the least walking.</param>
/// <param name="Actual">The order they were queued in, null when the plugin did not see it.</param>
/// <param name="Saves">Minutes of walking the better order saves.</param>
public sealed record CommanderRoute(int Commander, Pt Start, Pt[] Best, Pt[]? Actual, double Saves)
{
    /// <summary>Maps to add that the game does not offer yet: it may open them once the ones before are queued or done.</summary>
    public Pt[] Later { get; init; } = [];
    /// <summary>The battles and castles a scout opens the way to.</summary>
    public string Goal { get; init; } = "";
    /// <summary>How many of them are Recruitment Outposts.</summary>
    public int Outposts { get; init; }
    /// <summary>The side of the atlas a scout uncovers.</summary>
    public string Side { get; init; } = "";
    public bool Good => Actual == null || Saves < Routes.WorthIt;
    /// <summary>The next maps in order, queued or not.</summary>
    public Pt[] Plan { get; init; } = [];
    /// <summary>Queued maps to take out, and what to add after that, in order.</summary>
    public Pt[] Out { get; init; } = [];
    public Pt[] Add { get; init; } = [];
    /// <summary>The order the maps should have, moving few of them.</summary>
    public Pt[] Order => Good && Actual != null ? Actual : Best;
}

/// <summary>
/// Commander travel. Measured on three queues: a map takes 30 minutes plus one minute for each step of straight distance on the atlas grid,
/// counted from where the commander stood when it was queued.
/// </summary>
public static class Routes
{
    public const double ClearMinutes = 30, WorthIt = 3;

    public static CommanderRoute? Of(WarState war, int commander, Pt home)
    {
        var trips = war.Trips.Where(x => x.Value.Owner == commander).ToArray();
        if (trips.Length == 0) return war.CommanderTime[commander] == null ? new(commander, war.Avatar[commander] ?? home, [], [], 0) : null; // busy, but nobody knows where
        var running = trips.Where(x => x.Value.Running).Select(x => (Pt?)x.Key).FirstOrDefault();
        var start = running ?? war.Avatar[commander] ?? home;
        var rest = trips.Where(x => x.Key != running).ToArray();
        // One map of unknown place was there before all the others.
        var actual = rest.Count(x => x.Value.Seq == 0) <= 1 ? rest.OrderBy(x => x.Value.Seq).Select(x => x.Key).ToArray() : null;
        var best = Order(war, start, [.. rest.Select(x => x.Key)]);
        if (actual != null && Length(start, actual) - Length(start, best) >= WorthIt) best = FewMoves(war, start, actual, best);
        var saves = actual == null ? 0 : Math.Max(0, Length(start, actual) - Length(start, best));
        return new(commander, start, best, actual, saves);
    }

    /// <summary>
    /// A map can only be added at the end of a queue. So the order is mended by taking out some maps and adding them again; a few minutes of
    /// walking are not worth moving many.
    /// </summary>
    private static Pt[] FewMoves(WarState war, Pt start, Pt[] actual, Pt[] best)
    {
        const double perMove = 1.5;
        double Score(Pt[] path) => Length(start, path) + perMove * Mend(actual, path).Out.Length;
        var result = best;
        var score = Score(best);
        void Try(params int[] take)
        {
            var stay = actual.Where((_, i) => !take.Contains(i)).ToList();
            var again = Order(war, stay.Count > 0 ? stay[^1] : start, [.. take.Select(i => actual[i])]);
            Pt[] path = [.. stay, .. again];
            if (Score(path) is var s && s < score - 0.01 && (Valid(war, start, [.. path]) || !Valid(war, start, [.. best]))) (result, score) = (path, s);
        }
        for (var a = 0; a < actual.Length; a++)
        {
            Try(a);
            for (var b = a + 1; b < actual.Length; b++)
            {
                Try(a, b);
                if (actual.Length <= 12) for (var c = b + 1; c < actual.Length; c++) Try(a, b, c);
            }
        }
        return result;
    }

    /// <summary>What to take out of a queue and what to add after that, so that it becomes the plan.</summary>
    public static (Pt[] Out, Pt[] Add) Mend(Pt[] queue, IReadOnlyList<Pt> plan)
    {
        var kept = 0;
        var take = new List<Pt>();
        foreach (var at in queue)
            if (kept < plan.Count && plan[kept] == at) kept++;
            else take.Add(at);
        return ([.. take], [.. plan.Skip(kept)]);
    }

    public static double Length(Pt start, IReadOnlyList<Pt> path)
    {
        var sum = 0.0;
        foreach (var p in path) { sum += start.Distance(p); start = p; }
        return sum;
    }

    /// <summary>Nearest next map first, then improved by turning and moving pieces while that shortens the walk.</summary>
    public static Pt[] Order(WarState war, Pt start, Pt[] maps)
    {
        var left = maps.ToList();
        var path = new List<Pt>();
        var at = start;
        while (left.Count > 0)
        {
            var open = left.Where(x => Reachable(war, start, x, path)).ToArray();
            at = (open.Length > 0 ? open : [.. left]).MinBy(x => x.Distance(at));
            left.Remove(at);
            path.Add(at);
        }
        var strict = Valid(war, start, path); // links not read yet: do not insist on them
        var length = Length(start, path);
        for (var again = true; again;)
        {
            again = false;
            for (var i = 0; i < path.Count; i++)
                for (var j = i + 1; j < path.Count; j++)
                {
                    var turned = path.ToList();
                    turned.Reverse(i, j - i + 1);
                    var later = path.ToList();
                    later.RemoveAt(i);
                    later.Insert(j, path[i]);
                    var sooner = path.ToList();
                    sooner.RemoveAt(j);
                    sooner.Insert(i, path[j]);
                    foreach (var other in new[] { turned, later, sooner })
                        if (Length(start, other) is var l && l < length - 0.01 && (!strict || Valid(war, start, other)))
                            (path, length, again) = (other, l, true);
                }
        }
        return [.. path];
    }

    private static bool Valid(WarState war, Pt start, List<Pt> path) => !path.Where((x, i) => !Reachable(war, start, x, path.Take(i))).Any();

    /// <summary>A locked map opens once a neighbour of it is done or queued. The commander merely standing next to it does not help.</summary>
    private static bool Reachable(WarState war, Pt start, Pt map, IEnumerable<Pt> before) =>
        !war.Nodes.TryGetValue(map, out var n) || n.Unlocked || !war.Links.TryGetValue(map, out var near) || near.Contains(start) && war.Trips.ContainsKey(start)
        || near.Any(x => war.Nodes.TryGetValue(x, out var m) && m.Completed) || before.Any(near.Contains);
}
