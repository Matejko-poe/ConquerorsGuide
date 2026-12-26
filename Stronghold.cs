using System;
using System.Collections.Generic;
using System.Linq;

namespace ConquerorsGuide;

/// <summary>What the stronghold produces and which buildings stand, worked out from the recruits waiting in it.</summary>
public sealed record StrongholdView(double HoursWaiting, double HoursToCap, double PowerPerHour, HashSet<string> Built, Building? Next, string NextWhy)
{
    /// <summary>Recruits stop piling up after a day of production. Inferred: full stacks were exactly 24 hours of each building.</summary>
    public const double CapHours = 24;
    // What each level of the Ritual Site adds to the cultists, on top of the levels before it.
    private static readonly double[] RitualBoost = [0.10, 0.15, 0.25];
    // Trading Posts and other buildings of Maraketh and Karui speed up troops without leaving a trace in the counts,
    // so for them neither the hours nor the buildings can be worked out.
    private const string Measurable = "Ezomyte";
    // Right after hiring there are too few recruits to tell one production rate from another.
    private const double SureHours = 2;

    /// <param name="known">Buildings confirmed earlier: nothing tears them down except a change of faction.</param>
    public static StrongholdView From(WarState war, IEnumerable<string>? known = null)
    {
        var all = war.Buildings;
        // Buildings that produce, per soldier, as the hourly rates they can add up to: Barracks I 15, Barracks I and II 30.
        var makers = all.Where(x => x.Production > 0 && x.TroopId != null).GroupBy(x => x.TroopId!)
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.Supplies).ToArray());
        var waiting = war.Waiting.Where(x => makers.ContainsKey(x.Id) && x.Count > 0).ToArray();
        var built = new HashSet<string>((known ?? []).Where(id => all.Any(x => x.Id == id)));
        double hours = 0, perHour = 0;
        var measurable = war.Faction == Measurable;

        if (measurable && waiting.Length > 0)
        {
            // Every stack has been growing for the same time, so the right number of hours turns all of them into known rates.
            var best = double.MaxValue;
            foreach (var h in waiting.SelectMany(w => Rates(w.Id).Select(r => (w.Count + 0.5) / r.Rate)).Where(h => h <= CapHours + 0.2).OrderBy(h => h))
            {
                var error = waiting.Sum(w => Rates(w.Id).Min(r => Math.Abs(w.Count + 0.5 - r.Rate * h) / Math.Max(1, w.Count)));
                if (error >= best - 0.002) continue;
                best = error;
                hours = h;
            }
            // With cultists alone more hours look the same as a faster production.
            var others = waiting.Any(x => !Cultist(x.Id));
            foreach (var w in waiting.Where(_ => hours > 0))
            {
                var fit = Rates(w.Id).MinBy(r => Math.Abs(w.Count + 0.5 - r.Rate * hours));
                foreach (var b in makers[w.Id].Take(hours >= SureHours ? fit.Level : 0)) built.Add(b.Id);
                if (hours >= SureHours && others) for (var i = 1; i <= fit.Rituals; i++) if (all.Any(x => x.Id == $"Ritual{i}")) built.Add($"Ritual{i}");
                perHour += fit.Rate * w.Each;
            }
        }
        // A soldier only exists once its building does. Outposts do not sell the faction's upgraded troops under these ids.
        var owned = war.Army.Concat(war.Reserve).Concat(war.Waiting).Where(x => x.Rank <= 1).Select(x => x.Id).ToHashSet();
        foreach (var b in all.Where(x => x.TroopId != null && owned.Contains(x.TroopId)).GroupBy(x => x.TroopId).Select(g => g.MinBy(x => x.Supplies)!))
            for (var x = b; x != null; x = all.FirstOrDefault(y => y.Id == x.Previous))
                built.Add(x.Id);

        var (next, why) = measurable ? NextBuilding(war, built, hours >= SureHours) : (null, "");
        return new(hours, Math.Max(0, CapHours - hours), perHour, built, next, why);

        static bool Cultist(string troop) => troop.Contains("Pict");

        IEnumerable<(double Rate, int Level, int Rituals)> Rates(string troop)
        {
            double sum = 0;
            var level = 0;
            foreach (var b in makers[troop])
            {
                sum += b.Production;
                level++;
                yield return (sum, level, 0);
                if (!Cultist(troop)) continue;
                for (var i = 1; i <= RitualBoost.Length; i++) yield return (sum * (1 + RitualBoost.Take(i).Sum()), level, i);
            }
        }
    }

    private static (Building?, string) NextBuilding(WarState war, HashSet<string> built, bool ratesKnown)
    {
        var open = war.Buildings.Where(x => !built.Contains(x.Id) && x.TroopId != null && (x.Previous == null || built.Contains(x.Previous))
            // Second levels only show in the production rate, so with an empty barracks nobody can tell whether they stand.
            && (ratesKnown || x.Previous == null || x.Production == 0)).ToArray();
        if (open.Length == 0) return (null, "");
        // Power an hour bought with each thousand Supplies. An upgrade turns the old soldier's production into the new one's.
        var each = war.Buildings.Where(x => x.TroopId != null).GroupBy(x => x.TroopId!).ToDictionary(g => g.Key, g => war.TroopPower.GetValueOrDefault(g.Key));
        double Gain(Building b)
        {
            if (b.Production > 0) return b.Production * each[b.TroopId!];
            var old = war.Buildings.FirstOrDefault(x => x.Id == b.Previous);
            while (old is { Production: 0 }) old = war.Buildings.FirstOrDefault(x => x.Id == old.Previous);
            if (old?.TroopId == null) return 0;
            var rate = war.Buildings.Where(x => x.TroopId == old.TroopId && built.Contains(x.Id)).Sum(x => x.Production);
            return rate * Math.Max(0, each[b.TroopId!] - each[old.TroopId]);
        }
        var best = open.MaxBy(x => Gain(x) / Math.Max(1, x.Supplies))!;
        return (best, $"+{Gain(best):0} Power an hour for {Economy.Num(best.Supplies)} Supplies, the best rate of what is left");
    }
}
