using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ConquerorsGuide;

/// <summary>What each strategy brings in, at the prices Ninja Price has now. All results in Divine Orbs.</summary>
public sealed class Economy(Func<string, double> divines, Tuning tuning)
{
    public static readonly string[] Signets = ["Sevira's First Signet", "Sevira's Second Signet", "Sevira's Third Signet"];
    private static readonly string[] CastleVials = ["Bloodvial of Eldra", "Bloodvial of Rithva", "Bloodvial of Komaki"];

    // 53 kills counted before patch 1.0.1, which raised her loot (XBoosty).
    private static readonly (string Item, double Chance)[] SeviraDrops =
    [
        ("Pale Sovereign's Demand", 0.13), ("Belmund's Bane", 0.04), ("Cradle of Blood", 0.15), ("Sable Edge", 0.13),
        ("Reins of the Lord", 0.26), ("Belmund's Bandolier", 0.25), ("Penance", 0.04), ("Bloodvial of Sevira", 1),
    ];

    public static readonly string[] WatchList =
    [
        .. Signets, .. CastleVials, "Bloodvial of Sevira", "Sovereign Iron", "Undying Hide", "Eternal Gold", "Auric Gold", "Sanguine Iron",
        "Incurable Hide", "Raw Bloodstone", "Pale Sovereign's Demand", "The Fallen Formation", "Silas' Hunger",
    ];

    public double Price(string item) => divines(item);
    public double SignetSet => Signets.Sum(divines);
    public double SeviraKill => SeviraDrops.Sum(x => x.Chance * divines(x.Item));
    public bool HasPrices => SignetSet > 0;
    public bool FightSevira => HasPrices && SeviraKill > SignetSet;

    public List<StrategyInfo> Strategies(WarState war)
    {
        var done = war.StoryDone;
        var noStory = done ? "" : "Finish the Sovereign of Silas questline first";
        var battles = war.Of(NodeKind.Battle).Count(x => x.Ready);
        var openCastles = war.Of(NodeKind.StoryCastle).Count(x => x.Ready);
        var noWaystones = war.HighWaystones == 0 ? "No Tier 15+ Waystones seen (open your Waystone tab once)" : "";
        var perHour = tuning.MinutesPerRun > 0 ? 60 / tuning.MinutesPerRun : 0;
        var pace = tuning.MeasuredRuns >= Tuning.EnoughRuns ? $"your own pace, {tuning.MeasuredRuns} runs" : "guide pace, 12 maps an hour";

        var signets = SignetSet * tuning.SignetChance;
        var vials = CastleVials.Sum(divines);
        var cycle = signets + vials;
        var loopBlocker = First(noStory, noWaystones, battles + openCastles == 0 ? NoBattle + ": explore towards crossed swords" : "");
        // One battle and the share of a castle it opens, a third of the full cycle's loot each.
        var campaign = tuning.BeckonChance * cycle / 3 / (1 + tuning.BeckonChance);
        var sevira = SeviraKill * tuning.SignetChance + vials;

        // Commanders: limited by the Power left after the player's own army.
        var spare = Math.Max(0, war.OwnPower - OwnArmyNeed(war)) + war.CommanderPower.Sum(x => x ?? 0);
        var maps = Math.Min(3 * tuning.BuyFor, (int)(spare / tuning.CommanderPowerPerMap));
        var hours = Math.Ceiling(maps / 3.0) * tuning.CommanderMinutesPerMap / 60;
        var commander = maps / tuning.CommanderMapsPerDivine;

        return
        [
            new(StrategyId.Story, "Finish the questline", "Bastion, faction, three castles, Sevira. Unlocks everything else.", null, null, "",
                "one Perfect material of your choice at the end", [$"Best choice now: {Best("Sovereign Iron", "Undying Hide", "Eternal Gold")}"], !done, done ? "Already finished" : ""),
            new(StrategyId.Campaign, "Army campaign", "Fight battle after battle and take every castle as soon as it opens.",
                HasPrices ? campaign * perHour : null, HasPrices ? campaign : null, "run",
                $"live prices, a castle after {100 * tuning.BeckonChance:0}% of battles, {pace}; War Spoils and vault loot come on top",
                ["Same rewards as the Signet loop, but no castle waits for the others"], loopBlocker == "", loopBlocker),
            new(StrategyId.SignetLoop, "Signet loop (sell)", "Battles with Beckon Warlord until three castles are open, then the three castles in a row, sell the Signets. Steady income.",
                HasPrices ? cycle * perHour / 6 : null, HasPrices ? cycle : null, "6 runs",
                $"live prices, {pace}; raw Divines, War Spoils and vault loot come on top",
                [$"3 Signets at {100 * tuning.SignetChance:0}% drop chance: {D(signets)}", $"3 Bloodvials: {D(vials)}",
                    $"Supplies per cycle: {Num(3 * tuning.BattleSupplies + 3 * tuning.CastleSupplies)}"], loopBlocker == "", loopBlocker),
            new(StrategyId.SeviraLoop, "Signet loop + Sevira", "Same loop, but spend the Signets on Sevira. A gamble on her jewel.",
                HasPrices ? sevira * perHour / 7 : null, HasPrices ? sevira : null, "7 runs",
                "live prices x 53 recorded kills from before 1.0.1; her loot was raised since, by an unknown amount",
                [$"Average kill: {D(SeviraKill)}, the three Signets sell for {D(SignetSet)}",
                    $"Pale Sovereign's Demand (13%): {D(divines("Pale Sovereign's Demand"))}", $"Not counted: the rare Silas' Hunger ({D(divines("Silas' Hunger"))})"],
                loopBlocker == "", loopBlocker),
            new(StrategyId.SmallArmy, "Smallest army", "One stack that just meets the Power asked, you do the killing. Lowers enemy Power for later.",
                tuning.SmallArmyDivPerMap * perHour, tuning.SmallArmyDivPerMap, "run",
                $"one creator's estimate of a Divine a map on Tier 15, {pace}; needs a build that kills armies alone",
                ["Tier 1 Waystones pay little but push enemy Power down (never below 1,800)"], First(noStory, battles == 0 ? NoBattle : "") == "",
                First(noStory, battles == 0 ? NoBattle : "")),
            new(StrategyId.BigArmy, "Big army", "About twice the enemy's Power on Tier 15 for the best treasury. One or two battles a day.", null, null, "battle",
                "loot is forge materials and gear you must sell yourself, nobody published a rate",
                [$"Auric Gold {D(divines("Auric Gold"))}, Sanguine Iron {D(divines("Sanguine Iron"))}, Incurable Hide {D(divines("Incurable Hide"))}",
                    "Costs 10,000 to 40,000 Power a win, and the next enemy is stronger"],
                First(noStory, noWaystones, war.OwnPower < 20000 ? "Needs about 20,000 Power" : "") == "",
                First(noStory, noWaystones, war.OwnPower < 20000 ? "Needs about 20,000 Power" : "")),
            new(StrategyId.Commanders, "Commanders (passive)", "Althea, Vandros and Castrian clear maps in real time, also while you are offline.",
                hours > 0 ? commander / hours : null, commander, $"{maps} maps, {hours:0.0} h",
                "one creator's estimate: a Divine per 3 to 4 maps. Runs next to any other strategy",
                [$"Power for them {Num(spare)} at about {Num(tuning.CommanderPowerPerMap)} a map", "They keep the Gold and bring no league materials"],
                First(noStory, maps == 0 ? "No Power to spare: hire troops first" : "") == "", First(noStory, maps == 0 ? "No Power to spare: hire troops first" : "")),
        ];

        string Best(params string[] items) => items.Select(x => (x, p: divines(x))).OrderByDescending(x => x.p).Select(x => $"{x.x} ({D(x.p)})").First();
    }

    /// <summary>Auto: the questline first, then whatever active strategy pays best an hour. Commanders run next to it anyway.</summary>
    private const string NoBattle = "No battle is reachable";

    public static StrategyInfo Pick(List<StrategyInfo> all, StrategyId wanted)
    {
        if (wanted != StrategyId.Auto)
            return all.First(x => x.Id == wanted);
        var story = all.First(x => x.Id == StrategyId.Story);
        if (story.Possible)
            return story;
        // The small army's rate is one player's word, so it never outranks a priced loop by itself.
        return all.Where(x => x.Possible && x.Id is (StrategyId.SignetLoop or StrategyId.SeviraLoop)).OrderByDescending(x => x.PerHour ?? 0).FirstOrDefault()
            ?? all.FirstOrDefault(x => x.Possible && x.Id == StrategyId.SmallArmy)
            // Only the way to the next battle is missing: the first steps of the loop lead there.
            ?? all.Where(x => x.Blocker.StartsWith(NoBattle, StringComparison.Ordinal) && x.Id is (StrategyId.SignetLoop or StrategyId.SeviraLoop)).OrderByDescending(x => x.PerHour ?? 0).FirstOrDefault()
            ?? all.First(x => x.Id == StrategyId.Commanders);
    }

    /// <summary>Power to keep for the player's own battles: one army plus the losses of a full cycle.</summary>
    public double OwnArmyNeed(WarState war) => ArmyFor(ExpectedEnemy(war)) + Math.Max(0, tuning.StockBattles - 1) * Math.Max(0, tuning.PowerLostPerRun);

    public double ExpectedEnemy(WarState war)
    {
        var known = war.Nodes.Values.Where(x => x.Ready && x.Kind is not (NodeKind.Map or NodeKind.PlayerCastle) && war.EnemyPower.ContainsKey(x.At)).Select(x => (double)war.EnemyPower[x.At]).ToArray();
        return known.Length > 0 ? known.Max() : tuning.TypicalEnemyPower;
    }

    /// <summary>What a battle has that was not looked at yet: as much as the others of its kind. Burning ones have half again as much, 2,700 against 1,800.</summary>
    public double ExpectedEnemy(WarState war, AtlasNode battle)
    {
        const double burning = 1.5;
        if (war.EnemyPower.TryGetValue(battle.At, out var seen)) return seen;
        if (battle.Kind != NodeKind.Battle) return ExpectedEnemy(war);
        var known = war.EnemyPower.Select(x => (Node: war.Nodes.GetValueOrDefault(x.Key), Power: (double)x.Value)).Where(x => x.Node?.Kind == NodeKind.Battle).ToLookup(x => x.Node!.Burning, x => x.Power);
        return known[battle.Burning].Any() ? Tuning.Median(known[battle.Burning])
            : known[!battle.Burning].Any() ? Tuning.Median(known[!battle.Burning]) * (battle.Burning ? burning : 1 / burning)
            : ExpectedEnemy(war);
    }

    /// <summary>The game lets an army in from two thirds of the enemy Power: 1,204 against 1,807, 1,795 against 2,693.</summary>
    public static double Entry(double enemy) => Math.Ceiling(enemy * 2 / 3);

    public double ArmyFor(double enemy) => enemy + tuning.PowerMargin;

    private static string First(params string[] reasons) => reasons.FirstOrDefault(x => x != "") ?? "";
    public static string D(double div) => div <= 0 ? "no price" : div >= 0.1 ? div.ToString("0.0", CultureInfo.InvariantCulture) + " div" : "<0.1 div";
    public static string Num(double n) => n.ToString("#,0", CultureInfo.InvariantCulture);
}
