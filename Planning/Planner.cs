using System;
using System.Collections.Generic;
using System.Linq;

namespace ConquerorsGuide;

public sealed record PlanOptions(bool PreferBurning = true, bool LowerEnemyPower = false, bool UseCommanders = true, bool Outward = false, bool Scout = false, bool Recruit = false);

/// <summary>Turns the state of the war and the chosen strategy into an ordered list of things to do.</summary>
public sealed class Planner(Economy eco, Tuning tuning, PlanOptions options)
{
    private const string SiegeHow = "Needs a siege weapon in one army slot. No siege weapon? Build one at your stronghold first, or take the next battle";
    private const string Spoils = "War Spoils: take the item with the highest price x stack";

    /// <summary>True while the reopened castles are being cleared in a row, false while battles are being fought to reopen them.</summary>
    public static bool CastlePhase(WarState war, bool before)
    {
        var open = war.Of(NodeKind.StoryCastle).Count(x => x.Ready);
        return open >= 3 || before && open > 0;
    }

    public Plan Build(WarState war, StrategyInfo strategy, bool castlePhase, StrongholdView hold)
    {
        _war = war;
        _soon = null;
        _homes = [.. war.Nodes.Values.Where(x => x.Kind is NodeKind.Bastion or NodeKind.StoryCastle).Select(x => x.At)];
        var steps = strategy.Id switch
        {
            StrategyId.Story => Story(war),
            StrategyId.Campaign => Campaign(war),
            StrategyId.SmallArmy => SmallArmy(war),
            StrategyId.BigArmy => BigArmy(war),
            StrategyId.Commanders => CommandersOnly(),
            _ => Loop(war, castlePhase, strategy.Id == StrategyId.SeviraLoop),
        };
        // Loot of commander maps is not worth their troops: unless the player wants just that, they only open the atlas.
        var scouting = options.Recruit || options.Scout && strategy.Id != StrategyId.Commanders;
        // While the player has a battle to fight, the way to the next ones is the business of the commanders.
        var taken = steps.Where(x => !(x.Way && scouting && !options.Recruit && options.UseCommanders && war.StoryDone && Fighting(war))).SelectMany(x => x.Targets).ToHashSet();
        TroopPlan? troops = null;
        var commanders = options.UseCommanders && war.StoryDone ? Commanders(war, strategy.Id == StrategyId.Commanders ? 0 : eco.ArmyFor(NextFight(war, steps).Enemy), out troops) : [];
        var routes = Enumerable.Range(0, commanders.Length).Select(x => Routes.Of(war, x, Home(war))).OfType<CommanderRoute>().ToArray();
        (commanders, var sendTo, routes) = HandOut(war, taken, commanders, routes, scouting);
        return new(strategy, [.. steps], [.. Runouts(commanders), .. Upkeep(war, hold, strategy.Id, [.. taken])], Split(war, steps, commanders), commanders, sendTo, routes, troops, commanders.Length == 0 ? [] : KeepForYourself(war), ArmyAdvice(war), BuyAdvice(war).Text, StageOf(war, strategy.Id, castlePhase), scouting && commanders.Length > 0) { Lines = Lines(war, steps), Soon = SoonBurning(war) };
    }

    /// <summary>While a siege comes next every open castle, in the order of the steps, then what may have opened meanwhile. Before that only what has to be looked at.</summary>
    private static CastleLine[] Lines(WarState war, List<Step> steps)
    {
        bool Castle(Pt at) => war.Nodes.TryGetValue(at, out var n) && n is { Kind: NodeKind.StoryCastle, Ready: true };
        var next = steps.FirstOrDefault(x => x.Targets.Length > 0 && !x.Done);
        var siege = next != null && !next.Look && next.Targets.Any(Castle);
        var look = war.Settled && (siege || steps.Any(x => x.Look));
        return [
            .. siege ? steps.Where(x => !x.Done && !x.Look).SelectMany(x => x.Targets).Where(Castle).Distinct().Select(x => new CastleLine(x, war.Nodes[x].Name, false)) : [],
            .. look ? war.Of(NodeKind.StoryCastle).Where(x => x is { Unsure: true, Ready: false } && war.FightsSince > 0).OrderBy(x => x.AreaId, StringComparer.Ordinal).Select(x => new CastleLine(x.At, x.Name, true)) : [],
        ];
    }

    private Stage? StageOf(WarState war, StrategyId id, bool castlePhase)
    {
        if (!war.StoryDone || id is not (StrategyId.SignetLoop or StrategyId.SeviraLoop)) return null;
        var battles = InReach(war).Length;
        var open = war.Of(NodeKind.StoryCastle).Count(x => x.Ready);
        return castlePhase ? new("STAGE 2 of 2: siege the open castles", $"{open} left. After the last one battles reopen them.")
            : battles > 0 ? new("STAGE 1 of 2: battles, to open the castles", $"{(battles == 1 ? "1 battle" : $"{battles} battles")} in reach{(InReach(war).Count(x => Stop(x.At) != null) is > 0 and var there ? $", {there} of them at castles to travel to" : "")}{(SoonBurning(war).Length is > 0 and var soon ? $", {soon} burning {(soon == 1 ? "one" : "ones")} behind a map or two" : "")}. Once all three are open, or no battle is left, siege them.")
            : open > 0 ? new("STAGE 2 of 2: siege the open castles", "No battle is left near your castles, so the closed ones do not matter now.")
            : new("STAGE 1 of 2: find new battles", "All castles are closed and no battle near them is open.");
    }

    // ---- strategies ----

    private List<Step> Story(WarState war)
    {
        var steps = new List<Step>();
        // The game tells only about the part of the atlas around the screen: far from the castles a finished questline looks like a new one.
        if (war.Faction != "" && (war.Of(NodeKind.StoryCastle).Count() < 3 || !war.Of(NodeKind.Sanctuary).Any())) steps.Add(Look(war));
        var bastion = war.Of(NodeKind.Bastion).FirstOrDefault();
        steps.Add(new("Claim The Last Bastion", "It becomes your stronghold.", ["Clear it with your highest Waystone"], At(bastion), bastion?.Completed == true));
        steps.Add(new("Choose a faction", "Win the besieged village, then swear to a faction. Switching later destroys your buildings.",
            ["The Conquerors plugin works with every faction", "First Supplies: one troop building, then its second level"], [], war.Faction != ""));
        foreach (var c in war.Of(NodeKind.StoryCastle).OrderBy(x => x.AreaId switch { "Conquerors_Castle_Ezomyte" => 0, "Conquerors_Castle_Maraketh" => 1, _ => 2 }))
            steps.Add(new($"Take {c.Name}", "Its commander joins you.", CastleHow(war, c), PathOrNode(war, c), c.Completed));
        var lake = war.Of(NodeKind.FrozenLake).FirstOrDefault();
        steps.Add(new("Frozen Lake", "Opens the way to Sevira.", [], lake == null ? [] : PathOrNode(war, lake), lake?.Completed == true));
        var sevira = war.Of(NodeKind.Sanctuary).FirstOrDefault();
        steps.Add(new("Defeat Sevira", "The first kill lets you pick a Perfect material.", ["Take the one with the highest price now: see the strategy list"],
            sevira == null ? [] : PathOrNode(war, sevira), sevira?.Completed == true));
        return steps;
    }

    private List<Step> Loop(WarState war, bool castlePhase, bool sevira)
    {
        var steps = new List<Step>();
        if (sevira && war.Signets.All(x => x > 0))
            steps.Add(new("Fight Sevira", $"You hold all three Signets. An average kill is worth {Economy.D(eco.SeviraKill)}, the set sells for {Economy.D(eco.SignetSet)}.",
                ["Put the three Signets in the map device at Sanguar Sanctuary"], At(war.Of(NodeKind.Sanctuary).FirstOrDefault())));
        Fights(war, steps, 3, !castlePhase && Fighting(war)); // no battle near: the open castles need not wait

        var held = Enumerable.Range(0, 3).Where(i => war.Signets[i] > 0).ToArray();
        if (!sevira && held.Length > 0)
            steps.Add(new("Sell the Signets", string.Join(", ", held.Select(i => $"{war.Signets[i]} x {Economy.Signets[i]} at {Economy.D(eco.Price(Economy.Signets[i]))}")) + ".",
                ["Sell them one by one on the Currency Exchange or the market"], []));
        return steps;
    }

    /// <summary>The castles that are open now and battles to reopen the others.</summary>
    /// <param name="battlesFirst">Castles wait until all three are open, to be cleared in a row.</param>
    private void Fights(WarState war, List<Step> steps, int ahead, bool battlesFirst)
    {
        if (war.Supplies < Math.Max(tuning.BattleSupplies, tuning.CastleSupplies))
            steps.Add(SupplyRun(war, $"{Economy.Num(war.Supplies)} Supplies do not cover the next fight."));
        var open = war.Of(NodeKind.StoryCastle).Where(x => x.Ready).OrderBy(x => Known(war, x)).ToArray();
        // Castles first: an open one leads the player there anyway. Without one it takes a look, but not after every single battle.
        // Battles first: a look as soon as all three may be open.
        var look = war.MaybeOpen > 0 && (battlesFirst ? open.Length + war.MaybeOpen >= 3 : open.Length == 0);
        var lookNow = look && (battlesFirst || war.FightsSince != 1);
        if (lookNow) steps.Add(Look(war));
        if (battlesFirst) Battle();
        foreach (var c in open)
            steps.Add(new(battlesFirst ? $"Then siege {c.Name}" : $"Siege {c.Name}", $"Open now{(battlesFirst ? ", but it can wait until all three are" : "")}. Drops {SignetOf(c)} and a vault. {EnemyText(war, c)}", CastleHow(war, c), [c.At]));
        if (!battlesFirst) Battle();
        if (look && !lookNow) steps.Add(Look(war));

        void Battle()
        {
            var ready = InReach(war).Length;
            var soon = BurningFirst(war) ? SoonBurning(war) : [];
            var way = ready < 3 && soon.Length == 0 ? Explore(war, ready) : null;
            // One far away only when there is nothing else to do: no castle to siege and no way to a battle nearby.
            var left = ready + soon.Length > 0 ? Math.Max(1, ahead - open.Length) : 1;
            if (ready + soon.Length > 0 || open.Length == 0 && way!.Targets.Length == 0)
            {
                // Burning ones that are open, then those behind a map or two, then the plain ones.
                var list = ready > 0 || soon.Length == 0 ? Battles(war).ToArray() : [];
                var burning = soon.Length > 0 ? list.TakeWhile(x => x.Burning).ToArray() : list;
                foreach (var b in burning.Take(left)) Add(b);
                left -= burning.Length;
                var used = new HashSet<Pt>();
                foreach (var x in soon)
                    if (left > 0 && !x.Path.Any(used.Contains))
                    {
                        used.UnionWith(x.Path);
                        steps.Add(SoonStep(war, x));
                        left--;
                    }
                foreach (var b in list.Skip(burning.Length).Where(x => !used.Contains(x.At)).Take(Math.Max(0, left))) Add(b);
            }

            void Add(AtlasNode b) => steps.Add(BattleStep(war, b, $"Battle at {b.Name}", eco.ArmyFor(Enemy(war, b)), true));
            if (way != null) steps.Add(way);
        }
    }

    private List<Step> Campaign(WarState war)
    {
        var steps = new List<Step>();
        Fights(war, steps, 5, false);
        if (war.Signets.Any(x => x > 0))
            steps.Add(new("Cash in the Signets", $"The set sells for {Economy.D(eco.SignetSet)}, an average Sevira kill gives {Economy.D(eco.SeviraKill)}.",
                [war.Signets.All(x => x > 0) ? "You hold all three: fight Sevira for fun, or sell them" : "Sell them, or keep them until you have all three"], []));
        return steps;
    }

    private List<Step> SmallArmy(WarState war)
    {
        var steps = new List<Step>();
        if (war.Supplies < tuning.BattleSupplies)
            steps.Add(SupplyRun(war, "Not enough Supplies for a battle."));
        var way = Fighting(war) ? null : Explore(war, 0);
        if (way?.Targets.Length > 0) return [.. steps, way];
        var list = Battles(war, burningFirst: false).Take(way == null ? 3 : 1).ToArray();
        foreach (var b in list)
        {
            var enemy = Enemy(war, b);
            steps.Add(new($"Win {b.Name} with one stack", "A win with less Power than the enemy makes the next one weaker (floor 1,800).",
            [
                options.LowerEnemyPower ? "Tier 1 Waystone: this run is only for lowering enemy Power" : "Tier 15 Waystone with six modifiers",
                $"Bring one stack of about {Economy.Num(Economy.Entry(enemy))} Power, two thirds of the enemy is the least the game accepts",
                "Put it in a bottom corner, away from the fight, and kill the army yourself", Spoils,
            ], [b.At], Travel: Stop(b.At)));
        }
        if (way != null) steps.Add(way);
        return steps;
    }

    private List<Step> BigArmy(WarState war)
    {
        var way = Fighting(war) ? null : Explore(war, 0);
        var b = Battles(war).FirstOrDefault();
        if (b == null || way?.Targets.Length > 0) return [way ?? Explore(war, 0)];
        var power = 2 * Enemy(war, b);
        var steps = new List<Step> { BattleStep(war, b, $"Overwhelm {b.Name}", power, false) };
        if (war.OwnPower < power)
            steps.Insert(0, new("Gather troops", $"You own {Economy.Num(war.OwnPower)} Power, this plan wants {Economy.Num(power)}.", ["Hire everything waiting in the stronghold", BuyAdvice(war).Text], BuyAdvice(war).Targets));
        steps.Add(new("Rebuild the army", "Expect to lose 10,000 to 40,000 Power, and a stronger enemy next time.", ["One or two of these battles a day, sell what you won in between"], []));
        return steps;
    }

    private static List<Step> CommandersOnly() =>
    [
        new("Send the commanders out", "See Commanders and their maps for the troops of each and the shared list of maps.",
        [
            "Click a commander's portrait on the atlas", "Melee troops in the top row, ranged in the bottom row",
            "Queue the marked maps in order, one Waystone each. Keep good Waystones and Tablets for yourself",
        ], []),
        new("Come back when a portrait has a speech bubble", "They resume by themselves as long as their Power covers the next map.", ["Collect the loot, refill troops, queue the next maps"], []),
    ];

    // ---- building blocks ----

    private Step BattleStep(WarState war, AtlasNode b, string title, double army, bool beckon) => new(title,
        (b.Burning ? "Burning swords: the enemy is half again as strong, but Beckon Warlord is almost certain. " : beckon ? "Beckon Warlord appears in a third to a half of plain battles. " : "") + (Stop(b.At) is { } stop ? $"At {stop.Name}, a castle of your faction: travel there with one click. " : Near(b.At) ? "" : $"Nothing nearer is open: about {Math.Round(Away(b.At) / ScreenWidth)} screens from your castles. ") + EnemyText(war, b),
        [
            "Tier 15+ Waystone with six modifiers and Tablets with item rarity",
            .. war.NeedSiege.Contains(b.At) ? new[] { SiegeHow } : [],
            $"Aim for about {Economy.Num(army)} Power",
            beckon ? "Last room: click Beckon Warlord BEFORE leaving, it reopens a castle" : "Take the Gold cache before leaving", Spoils,
        ], [b.At], Travel: Stop(b.At));

    private Step SoonStep(WarState war, Soon x) => new($"Run {war.Nodes[x.Path[0]].Name}: {(x.Maps == 1 ? "opens" : "leads to")} burning {x.Battle.Name}",
        $"{Maps(x.Maps)} before a battle with burning swords, where Beckon Warlord is almost certain. " + (Stop(x.Battle.At) is { } stop ? $"At {stop.Name}, a castle of your faction: travel there with one click. " : "") + EnemyText(war, x.Battle),
        [$"Run the marked {(x.Maps == 1 ? "map" : "maps in order")}, then the battle"], x.Path, Travel: Stop(x.Battle.At));

    /// <summary>Only what is near the screen is known, so the player has to move the atlas to the castles.</summary>
    private static Step Look(WarState war)
    {
        var known = war.Of(NodeKind.StoryCastle).OrderBy(x => x.AreaId, StringComparer.Ordinal).ToArray();
        // What the game has not loaded yet may be in sight all the same.
        if (known.Length >= 3 && !war.Settled)
            return new(war.AtlasOpen ? "Checking your castles..." : "Open the atlas to check your castles", war.AtlasOpen ? "The game takes a few seconds to load them." : "The last battle may have opened one.", [], [], Look: true);
        return new("Look at your castles on the atlas",
            (war.FightsSince > 0 ? $"{war.FightsSince} {(war.FightsSince == 1 ? "battle" : "battles")} since they were on the screen, so some may be open. " : "") + "The game only tells about the part of the atlas you look at.",
            [known.Length >= 3 ? "Move the atlas along the arrow, the guide counts by itself" : "Move the atlas to Rathmire Castle, Lazarin Castle and Morukoa Castle, and to The Sanguar Sanctuary. The guide remembers them"],
            At(known.FirstOrDefault(x => x is { Unsure: true, Ready: false })), Look: true);
    }

    private string[] CastleHow(WarState war, AtlasNode c) =>
    [
        "Tier 15+ Waystone with six modifiers", $"One army slot must hold a siege engine. Aim for about {Economy.Num(eco.ArmyFor(Enemy(war, c)))} Power",
        "Take the key from the warlord and open every chest in the vault", Spoils,
    ];

    private Step SupplyRun(WarState war, string why)
    {
        var caches = war.Nodes.Values.Where(x => x.Ready && x.WarSupplies && x.Kind == NodeKind.Map).ToArray();
        if (caches.Length > 0)
            return new("Refill Supplies", why + " War Supplies maps hold three caches, 10,000 to 12,000 on Tier 15.", ["Tier 15 Waystone with six modifiers, item rarity helps the caches"], [.. caches.OrderBy(x => Away(x.At)).Take(3).Select(x => x.At)]);
        var path = war.Nodes.Values.Where(x => x.WarSupplies && !x.Completed).Select(x => Route(war, x.At)).Where(x => x.Length > 0).MinBy(x => x.Length) ?? [];
        return new("Refill Supplies", why + " Any Tier 15 map with six modifiers gives about 3,500 to 4,000.",
            [path.Length > 0 ? "The marked maps lead to the nearest War Supplies map" : "Run any map, all of them have a Supplies cache"], path);
    }

    /// <summary>What the atlas shows from side to side, and how far a battle may be from the castles it opens to be offered: two of these screens.</summary>
    private const double ScreenWidth = 42, Nearby = 2 * ScreenWidth;

    /// <summary>From the nearest of the stronghold and the three castles; 0 while none of them is known.</summary>
    private double Away(Pt at) => _homes.Length == 0 ? 0 : _homes.Min(x => x.Distance(at));
    /// <summary>Near the own castles, or at one of the faction to which the player can travel at any time.</summary>
    private bool Near(Pt at) => Away(at) <= Nearby || Stop(at) != null;
    private HeldCastle? Stop(Pt at) => Away(at) > Nearby ? _war?.CastleAt(at) : null;
    private WarState? _war;
    private Pt[] _homes = [];
    /// <summary>Open battles close to the castles, or one click away.</summary>
    private AtlasNode[] InReach(WarState war) => [.. war.Of(NodeKind.Battle).Where(x => x.Ready && Near(x.At))];
    private bool Fighting(WarState war) => InReach(war).Length > 0 || BurningFirst(war) && SoonBurning(war).Length > 0;

    /// <summary>Burning battles are wanted, and the army is a match for them.</summary>
    private bool BurningFirst(WarState war) => options.PreferBurning && war.Of(NodeKind.Battle).FirstOrDefault(x => x.Burning) is { } any && war.OwnPower >= Enemy(war, any);

    /// <summary>Most maps to run for a burning battle that is still locked.</summary>
    private const int MostMaps = 2;
    private Soon[]? _soon;
    /// <summary>Locked burning battles in reach that a map or two open, the fewest maps first. What a commander is opening already is left to them.</summary>
    private Soon[] SoonBurning(WarState war) => _soon ??= [.. war.Of(NodeKind.Battle).Where(x => x is { Burning: true, Unlocked: false, Completed: false, Hidden: false } && Near(x.At))
        .Select(x => new Soon(x, Route(war, x.At, MostMaps))).Where(x => x.Path.Length > 1 && !x.Path.Any(war.Trips.ContainsKey))
        .OrderBy(x => x.Maps).ThenBy(x => Stop(x.Battle.At) is { } at && at.At == war.Here ? 0 : 1).ThenBy(x => Stop(x.Battle.At) != null ? 1 : 0)
        .ThenBy(x => Stop(x.Battle.At) is { } castle ? castle.At.Distance(x.Battle.At) : Away(x.Battle.At)).ThenBy(x => x.Battle.At.X).ThenBy(x => x.Battle.At.Y)];

    private Step Explore(WarState war, int ready)
    {
        // What a commander is opening already is left to them.
        bool Theirs(Pt at) => war.Trips.ContainsKey(at) || Fighting(war) && war.Ahead.Any(a => a.Contains(at));
        Pt[]? To(bool near) => war.Of(NodeKind.Battle).Where(x => x is { Completed: false, Unlocked: false, Hidden: false } && Near(x.At) == near).Select(x => Route(war, x.At)).Where(x => x.Length > 0 && !x.Any(Theirs)).MinBy(x => x.Length);
        // Far away only while no battle at all is open.
        var path = To(true) ?? (war.Of(NodeKind.Battle).Any(x => x.Ready) ? null : To(false)) ?? [];
        var goal = path.Length > 0 ? war.Nodes[path[^1]].Name : "";
        var beside = path.Length > 0 ? war.Links.GetValueOrDefault(path[0], []).Select(x => war.Nodes.GetValueOrDefault(x)).Where(x => x is { Completed: true, Name: not "" }).MinBy(x => x!.Kind == NodeKind.Outpost ? 1 : 0)?.Name : null;
        return new(goal == "" ? "Open the way to more battles" : $"Run {war.Nodes[path[0]].Name}: opens the way to {goal}",
            (ready == 0 ? "No battle near your castles is open now." : $"Only {(ready == 1 ? "one battle" : $"{ready} battles")} left near your castles.")
                + (goal == "" ? "" : $" {Maps(path.Length - 1)} to run before it{(beside == null ? "" : $", the first is next to {beside}, which you have finished")}."),
            [goal != "" ? $"Run the marked maps in order, they lead to {goal}" : "Explore towards crossed swords on the atlas, or start at the centre of a castle of your faction"], path, Way: true);
    }

    /// <summary>Those near the castles, burning ones first because they reopen a castle most reliably, then the nearest. Far ones only when there is none.</summary>
    private IEnumerable<AtlasNode> Battles(WarState war, bool burningFirst = true)
    {
        var strong = burningFirst && options.PreferBurning;
        // Without troops for the stronger enemy the plain battles go first.
        var near = InReach(war);
        var company = new Dictionary<Pt, (int Burning, int All)>();
        return (near.Length > 0 ? near : war.Of(NodeKind.Battle).Where(x => x.Ready)).OrderBy(x => near.Length > 0 ? 0 : Screens(x))
            .ThenBy(x => strong && x.Burning && war.OwnPower >= Enemy(war, x) ? 0 : x.Burning ? 2 : 1)
            .ThenBy(x => Stop(x.At) is { } at && at.At == war.Here ? 0 : 1).ThenBy(Screens)
            .ThenByDescending(x => Company(x).Burning).ThenByDescending(x => Company(x).All).ThenBy(x => Stop(x.At)?.At.X).ThenBy(x => Stop(x.At)?.At.Y)
            .ThenBy(x => Math.Round(Enemy(war, x) / 1000)).ThenBy(x => Stop(x.At)?.At.Distance(x.At) ?? Away(x.At)).ThenBy(x => x.At.X).ThenBy(x => x.At.Y);
        // Travelling comes after the battles at home, and all castles of the faction are equally far.
        int Screens(AtlasNode x) => Stop(x.At) != null ? (int)(Nearby / ScreenWidth) + 1 : (int)(Away(x.At) / ScreenWidth);
        // Where many battles are, one journey is enough for all of them: first everything at the castle in sight, then the one with the most.
        (int Burning, int All) Company(AtlasNode x)
        {
            if (Stop(x.At) is not { } castle) return default;
            if (company.TryGetValue(castle.At, out var n)) return n;
            var there = war.BattlesAt(castle);
            return company[castle.At] = (there.Count(b => b.Burning), there.Length);
        }
    }

    private double Enemy(WarState war, AtlasNode n) => eco.ExpectedEnemy(war, n);
    private static int Known(WarState war, AtlasNode n) => war.EnemyPower.GetValueOrDefault(n.At, int.MaxValue);
    private static string EnemyText(WarState war, AtlasNode n) => war.EnemyPower.TryGetValue(n.At, out var p) ? $"Enemy Power {Economy.Num(p)}." : "Enemy Power unknown: hover the node once.";
    private static Pt Home(WarState war) => war.Of(NodeKind.Bastion).FirstOrDefault()?.At ?? default;
    private static Pt[] At(AtlasNode? n) => n == null ? [] : [n.At];

    private static string SignetOf(AtlasNode c) => c.AreaId switch
    {
        "Conquerors_Castle_Ezomyte" => Economy.Signets[0], "Conquerors_Castle_Maraketh" => Economy.Signets[1], _ => Economy.Signets[2],
    };

    private static Pt[] PathOrNode(WarState war, AtlasNode n) => n.Unlocked ? [n.At] : Route(war, n.At) is { Length: > 0 } r ? r : [n.At];

    /// <summary>Fewest maps to run from one that is open now up to the target, in running order and including both ends.</summary>
    /// <param name="most">No more maps than this before the target.</param>
    public static Pt[] Route(WarState war, Pt target, int most = int.MaxValue)
    {
        var steps = new Dictionary<Pt, int> { [target] = 0 };
        var next = new Dictionary<Pt, Pt> { [target] = target };
        var queue = new Queue<Pt>([target]);
        while (queue.TryDequeue(out var at))
        {
            if (war.Nodes.TryGetValue(at, out var n) && n.Ready)
            {
                var path = new List<Pt> { at };
                while (next[path[^1]] != path[^1]) path.Add(next[path[^1]]);
                return [.. path];
            }
            if (next.Count > 4000) break;
            if (steps[at] >= most) continue;
            foreach (var to in war.Links.GetValueOrDefault(at, []))
                if (war.Nodes.TryGetValue(to, out var m) && m is { Completed: false, Hidden: false } && next.TryAdd(to, at))
                {
                    steps[to] = steps[at] + 1;
                    queue.Enqueue(to);
                }
        }
        return [];
    }

    // ---- troops ----

    private string ArmyAdvice(WarState war)
    {
        var enemy = eco.ExpectedEnemy(war);
        var known = war.EnemyPower.Count > 0 ? "" : " (guide value, hover a battle to read yours)";
        var need = eco.ArmyFor(enemy);
        var fights = tuning.PowerLostPerRun > 0 ? Math.Max(0, (war.OwnPower - need) / tuning.PowerLostPerRun) : 0;
        return war.OwnPower < need
            ? $"You own {Economy.Num(war.OwnPower)} Power, the next fight wants about {Economy.Num(need)}{known}."
            : $"You own {Economy.Num(war.OwnPower)} Power, the next fight wants about {Economy.Num(need)}{known}. Spare for about {fights:0} fights.";
    }

    /// <summary>A scout needs troops for a few maps at a time, not for a day of farming.</summary>
    private int BuyFor => options.Scout && !options.Recruit ? Math.Min(5, tuning.BuyFor) : tuning.BuyFor;

    /// <param name="way">Where the player is going next: of outposts with the same price the one closest to it is named first.</param>
    public (string Text, Pt[] Targets) BuyAdvice(WarState war, Pt[]? way = null)
    {
        if (options.UseCommanders && !war.CommandersSeen && war.CommanderPower.All(x => x == null))
            return ("Open the atlas: what to buy depends on what the commanders have.", []);
        double[] lacks = [.. war.CommanderPower.Select((x, i) => Math.Max(0, Math.Min(BuyFor, Room(war, i)) * PowerPerMap(war) - (x ?? 0)))];
        var need = eco.OwnArmyNeed(war) + (options.UseCommanders && war.StoryDone ? lacks.Sum() : 0);
        if (war.OwnPower >= need)
            return ("Buy nothing: your troops cover a full cycle and full commander queues.", []);
        if (war.OwnPower + war.WaitingPower >= need)
            return ($"Skip the outposts: hiring the {Economy.Num(war.WaitingPower)} Power waiting in the stronghold is enough.", []);
        var outposts = war.Of(NodeKind.Outpost).Where(x => x.Ready && x.Recruit is { BasePower: > 0 })
            .OrderBy(x => Math.Round(x.Recruit!.GoldPerPower)).ThenBy(x => way is { Length: > 0 } ? way.Min(p => p.Distance(x.At)) : x.At.Distance(Home(war))).Take(5).ToArray();
        if (outposts.Length == 0)
            return ("Short on troops and no Recruitment Outpost is reachable: hire at the stronghold every day.", []);
        var missing = need - war.OwnPower - war.WaitingPower;
        var cost = missing * outposts[0].Recruit!.GoldPerPower;
        return ($"{Economy.Num(missing)} Power more would fill your army and give every commander Power for {BuyFor} maps ({string.Join(", ", lacks.Select((x, i) => (x, i)).Where(x => x.x > 0).Select(x => $"{CommanderNames[x.i]} {Economy.Num(x.x)}"))}), about {Economy.Num(cost)} Gold (you have {Economy.Num(war.Gold)}). Buy at outposts: " + string.Join(", ", outposts.Select(x => $"{RankName(x.Recruit!.Rank)}{x.Recruit.Name} ({x.Recruit.GoldPerPower:0.#} Gold per Power)")) + ".", [.. outposts.Select(x => x.At)]);
    }

    public static string RankName(double rank) => rank >= 2 ? "Elite " : rank > 1 ? "Veteran " : "";

    private List<Upkeep> Upkeep(WarState war, StrongholdView hold, StrategyId id, Pt[] way)
    {
        var list = new List<Upkeep>();
        if (war.WaitingPower > 0)
        {
            var full = hold.HoursToCap < 0.5;
            list.Add(new($"Hire {Economy.Num(war.Waiting.Sum(x => x.Count))} recruits ({Economy.Num(war.WaitingPower)} Power)",
                full ? "Production has stopped: the barracks are full." : hold.HoursWaiting > 0 ? $"{hold.HoursWaiting:0.#} h of production waiting, full in {hold.HoursToCap:0.#} h." : "They wait in the stronghold.",
                full || war.OwnPower < eco.OwnArmyNeed(war), At(war.Of(NodeKind.Bastion).FirstOrDefault())) { Hire = true });
        }
        if (hold.Next is { } next)
            list.Add(new($"Build {next.Name}", hold.NextWhy + (war.Supplies < next.Supplies ? $", {Economy.Num(next.Supplies - war.Supplies)} Supplies short" : ""), false, []));
        string[] names = CommanderNames;
        for (var i = 0; i < 3; i++)
            if (war.CommanderAlert[i])
                list.Add(new($"{names[i]} is waiting for orders", "Queue the maps marked for them.", true, []));
        if (war.HighWaystones is > 0 and < 6)
            list.Add(new($"Only {war.HighWaystones} Tier 15+ Waystones seen", "A full cycle takes six. Open your Waystone tab once to count the rest.", true, []));
        var hunts = war.Nodes.Values.Where(x => x.Ready && x.HuntingGround).ToArray();
        if (hunts.Length > 0)
            list.Add(new($"{hunts.Length} Hunting Grounds open", "Each can be run once while your faction holds the castle next to it.", false, [.. hunts.OrderBy(x => Away(x.At)).Select(x => x.At)]));
        if (id is not (StrategyId.SignetLoop or StrategyId.SeviraLoop) && war.Signets.Any(x => x > 0))
            list.Add(new("You have Signets", $"A set of three sells for {Economy.D(eco.SignetSet)}.", false, []));
        var buy = BuyAdvice(war, way);
        if (buy.Targets.Length > 0)
            // An arrow only when a fight waits that the troops, with those to hire in the stronghold, are too few for, or when the commanders open outposts for this.
            list.Add(new("Buy troops", buy.Text, war.OwnPower + war.WaitingPower < eco.ArmyFor(eco.ExpectedEnemy(war)) && war.Nodes.Values.Any(x => x is { Ready: true, Kind: NodeKind.Battle or NodeKind.StoryCastle }) || options.Recruit, buy.Targets));
        return list;
    }

    private (AtlasNode? Node, double Enemy) NextFight(WarState war, List<Step> steps)
    {
        var next = steps.Where(x => x is { Done: false, Look: false }).SelectMany(x => x.Targets).Select(x => war.Nodes.GetValueOrDefault(x)).FirstOrDefault(x => x is { Kind: NodeKind.Battle or NodeKind.StoryCastle });
        return (next, next == null ? eco.ExpectedEnemy(war) : Enemy(war, next));
    }

    private Share[] Split(WarState war, List<Step> steps, CommanderPlan[] commanders)
    {
        var (next, enemy) = NextFight(war, steps);
        var want = eco.ArmyFor(enemy);
        var mine = war.Army.Sum(x => x.Power);
        var list = new List<Share>();
        if (mine >= want)
            list.Add(new("You", mine, true, $"Enough for {next?.Name ?? "the next fight"}."));
        else
        {
            // Half in front, half behind, from the biggest stacks. Whatever one row cannot give the other one does.
            var missing = want - mine;
            var add = new List<Squad>();
            // Only what is not promised to a commander, and first of all the kinds the player fights with.
            var free = war.Reserve.Select(x => x with { Count = x.Count - commanders.SelectMany(c => c.Army).Where(a => a.Id == x.Id && a.Rank == x.Rank).Sum(a => a.Count) }).Where(x => x.Count > 0).ToArray();
            foreach (var kind in free.Where(x => war.Mine.Contains(x.Id)).OrderByDescending(x => x.Each)) Take([kind], missing - add.Sum(x => x.Power)); // the strongest first
            missing -= add.Sum(x => x.Power);
            foreach (var ranged in new[] { false, true })
                Take(free.Where(x => x.Ranged == ranged), missing / 2);
            missing = want - mine;
            Take(free, missing - add.Sum(x => x.Power));
            var text = add.Count == 0 ? "" : "Add " + string.Join(", ", add.Select(x => $"{x.Count} {RankName(x.Rank)}{x.Name} ({(x.Ranged ? "bottom" : "top")} row)")) + $", or press the Conquerors hotkey. Goal: {Economy.Num(want)}.";
            var still = missing - add.Sum(x => x.Power);
            var rich = commanders.Where(x => x.Has > 0).MaxBy(x => x.Has);
            if (still > 50)
                text += rich != null ? $" Take {Economy.Num(Math.Min(still, rich.Has!.Value))} Power back from {rich.Name}." : " Hire more at the stronghold.";
            list.Add(new("You", mine, mine >= Economy.Entry(enemy), text.Trim()));

            void Take(IEnumerable<Squad> from, double power)
            {
                foreach (var s in from.OrderByDescending(x => x.Power))
                {
                    if (power <= 0) return;
                    var at = add.FindIndex(x => x.Id == s.Id);
                    var used = at < 0 ? 0 : add[at].Count;
                    var count = (int)Math.Min(s.Count - used, Math.Ceiling(power / s.Each));
                    if (count <= 0) continue;
                    if (at < 0) add.Add(s with { Count = count });
                    else add[at] = s with { Count = used + count };
                    power -= count * s.Each;
                }
            }
        }
        foreach (var c in commanders)
            list.Add(new(c.Name, c.Has ?? 0, c.Has >= PowerPerMap(war) && c.Short <= 0,
                c.Short > 0 ? $"SHORT by {Economy.Num(c.Short)} Power for the {Maps(c.Queued)} in the queue. {Remedy(c)}"
                : c.Needs > 0 && c.Has != null && c.Army.Length == 0 ? $"Power is enough for the {Maps(c.Queued)} in the queue: they ask for {Economy.Num(c.Needs)}."
                : c.Army.Length > 0 ? "Add " + string.Join(", ", c.Army.Select(x => $"{x.Count} {RankName(x.Rank)}{x.Name} ({(x.Ranged ? "bottom" : "top")} row)")) + $": then {Economy.Num(c.Power)} Power, enough for about {Maps(c.Maps)}."
                : c.Has >= PowerPerMap(war) ? $"Enough for about {Maps(c.Maps)}, add nothing."
                : "No troops to spare, leave at home."));
        return [.. list];
    }

    // ---- commanders ----

    public static string Maps(int count) => count == 1 ? "1 map" : $"{count} maps";

    /// <summary>The same three for every faction. The reader replaces them with the names the game uses.</summary>
    public static string[] CommanderNames { get; set; } = ["Althea", "Vandros", "Castrian"];

    private CommanderPlan[] Commanders(WarState war, double fight, out TroopPlan troops)
    {
        var all = PowerPerMap(war);
        var demands = new Demand[3];
        var queued = new int[3];
        for (var i = 0; i < 3; i++)
        {
            var trips = war.Trips.Values.Where(x => x.Owner == i).ToArray();
            var each = trips.Where(x => x.Power > 0).Select(x => (double)x.Power).DefaultIfEmpty(all).Average();
            queued[i] = Queued(war, i);
            demands[i] = new(war.CommanderPower[i] ?? 0, trips.Length == 0 || war.CommanderPower[i] == null ? 0 : QueueNeeds(war, i, queued[i], each), each,
                trips.Select(x => x.Time.Seconds / 60.0).DefaultIfEmpty(Routes.ClearMinutes + 6).Average(), war.Armies[i]);
        }
        var plan = troops = Troops.Split(war.Army, war.Reserve, war.Mine, fight, fight > 0 ? Math.Max(0, tuning.PowerLostPerRun) : 0, tuning.StockBattles, demands);
        return [.. Enumerable.Range(0, 3).Select(i =>
        {
            var power = demands[i].Has + plan.Give[i].Sum(x => x.Power);
            var maps = Math.Min(tuning.CommanderQueue, Troops.MapsFor(power, demands[i].Each, tuning.CommanderLoss));
            return new CommanderPlan(CommanderNames[i], plan.Give[i], power, war.CommanderPower[i], maps, maps * demands[i].Minutes / 60, Queued: queued[i], Needs: demands[i].Needs);
        })];
    }

    /// <summary>
    /// The next maps of every commander. A plan lasts: it only changes when a map outside of it is queued, and grows at the end when maps are
    /// done. It goes on from the end of the route: walking takes a minute a step, so a busy commander is not sent across the atlas. Maps that
    /// open new ground may lie a little further away.
    /// </summary>
    private (CommanderPlan[] Plans, Pt[] SendTo, CommanderRoute[] Routes) HandOut(WarState war, HashSet<Pt> taken, CommanderPlan[] commanders, CommanderRoute[] routes, bool scouting)
    {
        // Outwards: a step away from the centre of the atlas outweighs two and a half steps of walking.
        // A map that opens an outpost is worth a detour: that is where the next troops come from.
        const double perNewMap = 2, outward = 2.5, perOutpost = 4;
        if (war.AheadOutward != options.Outward || war.AheadScout != scouting || war.AheadRecruit != options.Recruit)
        {
            (war.AheadOutward, war.AheadScout, war.AheadRecruit) = (options.Outward, scouting, options.Recruit);
            war.Compass = null;
            foreach (var x in war.Ahead) x.Clear();
        }
        var plans = commanders.ToArray();
        var result = routes.ToArray();
        var list = new List<Pt>();
        // Maps behind one that cannot be reached cannot be reached either.
        foreach (var x in war.Ahead)
            if (x.FindIndex(war.Refused.Contains) is >= 0 and var from) x.RemoveRange(from, x.Count - from);
        // A map taken out of a queue is not ringed at once and may be locked again: it stays in the plan all the same.
        for (var i = 0; i < plans.Length; i++)
            war.Ahead[i].RemoveAll(x => war.Trips.TryGetValue(x, out var trip) ? trip.Running || trip.Owner != i
                : taken.Contains(x) || war.Refused.Contains(x) || war.Nodes.TryGetValue(x, out var n) && (n.Completed || n.Loot));
        foreach (var route in routes)
            if (route.Best.Any(x => !war.Ahead[route.Commander].Contains(x)))
            {
                war.Ahead[route.Commander].Clear();
                war.Ahead[route.Commander].AddRange(route.Order);
            }
        // When a scout without orders stands somewhere else, the maps are shared out anew between all who have none yet.
        var waiting = scouting ? routes.Where(r => war.Trips.Values.All(x => x.Owner != r.Commander)).ToArray() : [];
        if (waiting.Any(r => !(war.AheadFrom[r.Commander] is { } from && from.Distance(r.Start) <= 3)))
            foreach (var r in waiting)
            {
                war.Ahead[r.Commander].Clear();
                war.AheadFrom[r.Commander] = r.Start;
            }
        foreach (var x in scouting ? war.Ahead : [])
            if (Enumerable.Range(1, Math.Max(0, x.Count - 1)).FirstOrDefault(k => !war.Trips.ContainsKey(x[k]) && x[k].Distance(x[k - 1]) > Far * 2) is > 0 and var jump) x.RemoveRange(jump, x.Count - jump);
        var places = scouting ? Places(war, taken, options.Recruit) : [];
        // Troops are fetched from the nearest outposts, wherever they lie. Sides of the world are for finding battles.
        if (scouting && !options.Recruit && war.Compass == null && routes.Length == 3 && places.Any(x => x.Fog))
        {
            Pt[] known = [.. war.Nodes.Values.Where(x => x.Completed).Select(x => x.At)];
            if (known.Length > 0) war.Compass = Compass.Share(new((int)known.Average(x => x.X), (int)known.Average(x => x.Y)), [.. routes.OrderBy(x => x.Commander).Select(x => x.Start)], [.. places.Where(x => x.Fog).Select(x => x.Goals[0])]);
            foreach (var x in war.Ahead) x.RemoveAll(a => !war.Trips.ContainsKey(a));
        }
        var compass = scouting && !options.Recruit ? war.Compass : null;
        // The outposts next to each map.
        var outposts = places.Where(x => x.Troops > 0).SelectMany(p => p.Ways.Where(w => w.Value.Steps == 1).Select(w => (w.Key, Place: p))).GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.Select(x => x.Place).ToArray());
        // Who goes where already: the last map of the route tells.
        var bound = new Dictionary<Place, int>();
        for (var i = 0; scouting && i < 3; i++)
        {
            // What led to a place that is open by now is of no use any more.
            if (war.Ahead[i].Any(x => !war.Trips.ContainsKey(x) && !places.Any(p => p.Ways.ContainsKey(x)))) war.Ahead[i].RemoveAll(x => !war.Trips.ContainsKey(x));
            foreach (var p in places.Where(x => !bound.ContainsKey(x) && war.Ahead[i].Concat(war.Trips.Where(t => t.Value.Owner == i).Select(t => t.Key)).Any(a => x.Ways.TryGetValue(a, out var w) && w.Steps == 1))) bound[p] = i;
            if (war.Ahead[i].Count > 0 && places.Where(x => !bound.ContainsKey(x) && x.Ways.ContainsKey(war.Ahead[i][^1])).MinBy(x => x.Ways[war.Ahead[i][^1]].Steps) is { } half && !bound.ContainsValue(i)) bound[half] = i;
        }
        // The ring of the game decides. A map without one for a moment may just have been taken out of the queue.
        const double patience = 2;
        foreach (var route in routes)
        {
            var i = route.Commander;
            var next = war.Ahead[i].Where(x => !war.Trips.ContainsKey(x)).Select(x => (Pt?)x).FirstOrDefault();
            var mending = route.Actual != null && Routes.Mend(route.Actual, war.Ahead[i]).Out.Length > 0;
            var blocked = next is { } at && Rings(i) && (scouting && war.Nodes.TryGetValue(at, out var first) ? !Offered(first) : !war.CanSend.Contains(at)) && !mending;
            if (war.Regrow[i] && Rings(i) && !mending) war.Ahead[i].RemoveAll(x => !war.Trips.ContainsKey(x));
            if (Rings(i)) war.Regrow[i] = false;
            war.Blocked[i] = blocked ? war.Blocked[i] ?? DateTime.Now : null;
            if (war.Blocked[i] is { } since && (DateTime.Now - since).TotalSeconds >= patience) war.Ahead[i].RemoveAll(x => !war.Trips.ContainsKey(x));
        }
        bool Rings(int i) => war.CanSend.Count > 0 && war.Selected == i && war.SelectedSure;
        // A map opened since the atlas was last seen with a commander selected has had no chance to get a ring.
        bool Offered(AtlasNode x) => war.CanSend.Count > 0 ? war.CanSend.Contains(x.At) || scouting && x.Unlocked && !war.NoRing.Contains(x.At) : x.Unlocked;
        var open = war.Nodes.Values.Where(x => Offered(x) && !x.Hidden && !x.Loot && !war.Trips.ContainsKey(x.At) && (scouting ? ForScouts(x) : ForCommanders(x))
            && !taken.Contains(x.At) && !war.Refused.Contains(x.At) && !war.Ahead.Any(a => a.Contains(x.At))).ToList();
        // The walk and half an hour for each map, and a map less for every further battle that lies there: as many battles as possible are to be
        // opened. Unknown ground comes after all of them, best where the next battles are close. Everybody keeps to their own side of the world and
        // goes to another only when nothing at all is left there. Up to three maps are worth it not to follow another commander.
        // For outposts it is the time for each one that opens on the way, and good soldiers count for more.
        double ScoutCost(Place p, Pt entry, Pt from, int who, Pt[] others) => (entry.Distance(from) + Routes.ClearMinutes * p.Ways[entry].Steps) / (p.Troops > 0 ? Gain(p, entry) : 1)
            + (p.Fog ? 400 + 2 * p.Next - Math.Min(12, p.Worth) : p.Troops > 0 ? 0 : -Routes.ClearMinutes * (Math.Min(6, p.Worth) - 1))
            + (compass == null ? 0 : (compass.Own(who, p.Goals[0]) ? 0 : 1000) - (p.Fog ? 0.5 * compass.Out(who, p.Goals[0]) : 0))
            + 90 * Math.Max(0, 1 - others.Select(x => x.Distance(entry)).DefaultIfEmpty(1000).Min() / 45);
        // Outposts that open on the way to this one and have no commander yet, each worth half to one and a half by the Power of a soldier.
        double Gain(Place p, Pt entry)
        {
            var found = new HashSet<Pt>();
            var sum = 0.0;
            for (var at = entry; !p.Goals.Contains(at); at = p.Ways[at].Next)
                foreach (var q in outposts.GetValueOrDefault(at, []))
                    if ((q == p || !bound.ContainsKey(q)) && found.Add(q.Goals[0])) sum += q.Troops;
            return Math.Max(0.1, sum);
        }
        Pt[] Others(int who) => [.. routes.Where(x => x.Commander != who).Select(x => x.Start).Concat(war.Trips.Where(x => x.Value.Owner != who).Select(x => x.Key))
            .Concat(war.Ahead.Where((_, o) => o != who).SelectMany(x => x)).Concat(bound.Where(x => x.Value != who).Select(x => x.Key.Goals[0]))];
        // Every place goes to the commander who opens it soonest.
        while (true)
        {
            var others = Enumerable.Range(0, 3).Select(Others).ToArray();
            var (place, who) = routes.Where(r => !bound.ContainsValue(r.Commander) && plans[r.Commander].Maps > war.Trips.Values.Count(x => x.Owner == r.Commander))
                .SelectMany(r => places.Where(p => !bound.ContainsKey(p)).SelectMany(p => open.Where(x => p.Ways.ContainsKey(x.At) && war.RequiredPower.GetValueOrDefault(x.At) <= plans[r.Commander].Power)
                    .Select(x => (Place: p, Who: r.Commander, Cost: ScoutCost(p, x.At, war.Ahead[r.Commander].Count > 0 ? war.Ahead[r.Commander][^1] : r.Start, r.Commander, others[r.Commander])))))
                .OrderBy(x => x.Cost).ThenBy(x => x.Who).Select(x => (x.Place, x.Who)).FirstOrDefault();
            if (place == null) break;
            bound[place] = who;
        }
        foreach (var k in Enumerable.Range(0, routes.Length).OrderBy(x => war.CommanderTime[routes[x].Commander] != null))
        {
            var route = routes[k];
            var i = route.Commander;
            var idle = war.CommanderTime[i] == null;
            var ahead = war.Ahead[i];
            var running = war.Trips.Values.Any(x => x.Owner == i && x.Running) ? 1 : 0;
            // A plan that begins with a long walk is dropped as soon as there is something to do nearby.
            if (!scouting && idle && ahead.Count > 0 && war.Trips.Values.All(x => x.Owner != i) && ahead[0].Distance(route.Start) > Far && open.Any(x => Can(x) && x.At.Distance(route.Start) <= Far))
                ahead.Clear();
            // The ring of a locked map outlasts the queued map that opened it for a moment.
            bool Opened(Pt x, bool planned) => !war.Nodes.TryGetValue(x, out var n) || n.Unlocked || !war.Links.TryGetValue(x, out var near)
                || near.Any(a => war.Trips.TryGetValue(a, out var trip) && trip.Owner == i || war.Nodes.TryGetValue(a, out var m) && m.Completed || planned && ahead.Contains(a));
            bool Can(AtlasNode x) => war.RequiredPower.GetValueOrDefault(x.At) <= plans[i].Power && Opened(x.At, true);
            // A queued map opens the locked maps next to it, so a route can lead on into unknown ground.
            var beyond = new Dictionary<Pt, AtlasNode>();
            foreach (var x in war.Trips.Where(x => x.Value.Owner == i).Select(x => x.Key).Concat(ahead)) Open(x);
            void Open(Pt from)
            {
                foreach (var x in Behind(war, from, scouting))
                    if (!taken.Contains(x.At) && !war.Ahead.Any(a => a.Contains(x.At))) beyond[x.At] = x;
            }
            var most = Math.Min(tuning.CommanderQueue, plans[i].Maps) - running;
            // First what the game offers now, anywhere along the way and then in the order with the least walking.
            var before = ahead.Count;
            var settled = ahead.Any(x => !war.Trips.ContainsKey(x));
            // Maps are added at the end of the queue: what lies next to an earlier one would mean walking back.
            double Away(AtlasNode x) => ahead.Count == 0 ? x.At.Distance(route.Start) : ahead.Skip(Math.Max(0, Last())).Min(a => a.Distance(x.At));
            int Last() => ahead.FindLastIndex(war.Trips.ContainsKey);
            if (scouting) Scout();
            while (!scouting && ahead.Count < most && (Best([.. open.Where(x => Can(x) && Away(x) <= Far)], Away) ?? Elsewhere()) is { } offered)
            {
                open.Remove(offered);
                beyond.Remove(offered.At);
                // A plan that is being followed only grows at its end, until the next map is queued and the rest is made anew.
                if (settled && Away(offered) <= Far && ahead[^1].Distance(offered.At) > Far) continue;
                ahead.Add(offered.At);
                Open(offered.At);
            }
            AtlasNode? Best(AtlasNode[] offered, Func<AtlasNode, double> walk) => offered
                .OrderBy(x => walk(x) - perNewMap * Math.Min(2, NewGround(war, x.At)) - perOutpost * NewOutposts(war, x.At) - (options.Outward ? outward * x.At.Distance(default) : 0)).ThenBy(x => x.At.X).ThenBy(x => x.At.Y).FirstOrDefault();
            // Their own place first, then on to the next one.
            void Scout()
            {
                bool Done(Place p) => ahead.Concat(war.Trips.Where(t => t.Value.Owner == i).Select(t => t.Key)).Any(a => p.Ways.TryGetValue(a, out var w) && w.Steps == 1);
                while (ahead.Count < most)
                {
                    var from = ahead.Count > 0 ? ahead[^1] : route.Start;
                    // Who has something to do does not cross the atlas for more: by then another one may be closer.
                    // And nobody walks in a circle: from where they set out, or from the last battle they open, it goes on in one direction.
                    AtlasNode[] offered = [.. open.Concat(beyond.Values).Where(x => Can(x) && (ahead.Count == 0 || x.At.Distance(from) <= Far * 2))];
                    var opened = ahead.FindLastIndex(a => places.Any(p => !p.Fog && p.Ways.TryGetValue(a, out var w) && w.Steps == 1));
                    var origin = opened >= 0 ? ahead[opened] : route.Start;
                    var towards = ahead.Skip(opened + 1).Where(a => a.Distance(origin) >= 10).Select(a => (Pt?)a).FirstOrDefault();
                    bool Onwards(Pt x) => ahead.Count == 0 || x.Distance(origin) >= from.Distance(origin) - 3 && (towards is not { } t || Compass.Turn(origin, t, x) <= 40);
                    // The last map before the place itself.
                    Pt Last(Place p, Pt at) { while (p.Ways[at].Steps > 1) at = p.Ways[at].Next; return at; }
                    var others = Others(i);
                    var (place, entry) = places.Where(p => !Done(p) && (!bound.TryGetValue(p, out var who) || who == i) && (ahead.Count == 0 || compass == null || compass.Own(i, p.Goals[0])))
                        .SelectMany(p => offered.Where(x => p.Ways.ContainsKey(x.At) && (!p.Fog || Onwards(x.At) && Onwards(Last(p, x.At)))).Select(x => (Place: p, Entry: x.At)))
                        .OrderBy(x => bound.ContainsKey(x.Place) ? 0 : 1).ThenBy(x => ScoutCost(x.Place, x.Entry, from, i, others)).ThenBy(x => x.Entry.X).ThenBy(x => x.Entry.Y).FirstOrDefault();
                    if (place == null) return;
                    bound[place] = i;
                    var length = ahead.Count;
                    for (var at = entry; !place.Goals.Contains(at) && ahead.Count < most; at = place.Ways[at].Next)
                    {
                        if (war.Trips.ContainsKey(at) || war.Ahead.Any(a => a.Contains(at))) continue; // somebody clears it anyway
                        open.RemoveAll(x => x.At == at);
                        beyond.Remove(at);
                        ahead.Add(at);
                        Open(at);
                        foreach (var p in outposts.GetValueOrDefault(at, [])) bound.TryAdd(p, i);
                    }
                    if (ahead.Count == length) return;
                }
            }
            // Nothing left around: on to the area where the walk pays off best, away from the other commanders.
            AtlasNode? Elsewhere()
            {
                const double worthIt = 10, apart = 24; // minutes on foot for each map there
                Pt[] others = [.. war.Trips.Where(x => x.Value.Owner != i).Select(x => x.Key), .. war.Ahead.Where((_, o) => o != i).SelectMany(x => x)];
                double Cost(AtlasNode x) => Away(x) / Math.Min(most - ahead.Count, Around(x))
                    + (others.Length == 0 ? 0 : 0.5 * Math.Max(0, apart - others.Min(o => o.Distance(x.At))));
                return open.Where(Can).Select(x => (Node: x, Cost: Cost(x))).Where(x => x.Cost <= worthIt || idle && ahead.Count == 0)
                    .OrderBy(x => x.Cost).ThenBy(x => x.Node.At.X).ThenBy(x => x.Node.At.Y).Select(x => x.Node).FirstOrDefault();
            }
            // Maps that can be done one after another from this one without a long walk.
            int Around(AtlasNode first)
            {
                var found = new List<AtlasNode> { first };
                var left = open.Where(x => x != first && Can(x)).ToList();
                for (var f = 0; f < found.Count; f++)
                {
                    var near = left.Where(x => x.At.Distance(found[f].At) <= Far).ToArray();
                    found.AddRange(near);
                    left.RemoveAll(near.Contains);
                }
                return found.Count;
            }
            if ((!scouting || options.Recruit) && !settled && ahead.Count - before > 1)
            {
                var from = before > 0 ? ahead[before - 1] : route.Start;
                Pt[] found = [.. ahead.Skip(before)];
                var way = Routes.Order(war, from, found);
                // The best outposts come first, unless that costs a longer walk.
                if (!scouting || Routes.Length(from, found) - Routes.Length(from, way) >= Routes.WorthIt)
                {
                    ahead.RemoveRange(before, ahead.Count - before);
                    ahead.AddRange(way);
                }
            }
            while (!scouting && ahead.Count < most)
            {
                var at = ahead.Count > 0 ? ahead[^1] : route.Start;
                // Without orders a longer walk is better than standing still, but only to the nearest map and only when there is none around.
                var near = open.Where(x => Can(x) && x.At.Distance(at) <= Far).ToArray();
                if (near.Length == 0) near = beyond.Values.Where(x => Can(x) && x.At.Distance(at) <= Far).ToArray();
                if (near.Length == 0 && idle && open.Where(x => Can(x) && (ahead.Count == 0 || x.At.Distance(at) <= Far * 2)).MinBy(x => x.At.Distance(at)) is { } away) near = [away];
                var next = Best(near, x => x.At.Distance(at));
                if (next == null) break;
                open.Remove(next);
                beyond.Remove(next.At);
                ahead.Add(next.At);
                Open(next.At);
            }
            var fresh = ahead.Where(x => !war.Trips.ContainsKey(x)).ToArray();
            var (take, add) = route.Actual != null ? Routes.Mend(route.Actual, ahead) : ([], fresh);
            var mine = bound.Where(x => x.Value == i).Select(x => x.Key).ToArray();
            var battles = mine.Where(x => !x.Fog).Sum(x => x.Goals.Count(g => war.Nodes[g].Kind == NodeKind.Battle));
            var goal = string.Join(", ", mine.OrderBy(x => x.Fog).ThenByDescending(x => x.Troops).Select(x => x.Name).Distinct()) + (battles > 1 ? $" ({battles} battles)" : "");
            result[k] = route with { Goal = goal, Outposts = mine.Count(x => x.Troops > 0), Side = compass?.Name(i) ?? "", Plan = [.. ahead], Out = take, Add = add,
                Later = [.. add.Where(x => !take.Contains(x) && (war.CanSend.Count > 0 && !war.CanSend.Contains(x) && !(scouting && war.Nodes.TryGetValue(x, out var n) && Offered(n)) || !Opened(x, false)))] };
            if (fresh.Length > 0) plans[i] = plans[i] with { First = list.Count + 1, Send = fresh.Length };
            list.AddRange(fresh);
        }
        return (plans, [.. list], result);
    }

    /// <summary>How many maps a commander may need to open a way.</summary>
    private const int Scouted = 15;
    /// <summary>Battles this close to each other are one place: whoever opens one of them has found the rest.</summary>
    private const double Together = 10;

    /// <summary>Locked battles and castles close together, and for every map around them how many maps it takes to get there.</summary>
    /// <param name="Troops">What an outpost is worth, 0 for other places.</param>
    private sealed record Place(string Name, int Worth, bool Fog, double Next, Pt[] Goals, Dictionary<Pt, (int Steps, Pt Next)> Ways, double Troops = 0);

    /// <summary>
    /// Places nobody has a way to yet. Where a battle is open, or the player is heading, there is nothing to scout: winning there opens the rest.
    /// </summary>
    /// <param name="recruit">Outposts instead of battles, as long as a commander can open any.</param>
    private static List<Place> Places(WarState war, HashSet<Pt> taken, bool recruit = false)
    {
        var goals = war.Nodes.Values.Where(x => x is { Kind: NodeKind.Battle or NodeKind.PlayerCastle, Unlocked: false, Completed: false, Hidden: false }).OrderBy(x => x.Kind == NodeKind.PlayerCastle ? 0 : 1).ThenBy(x => x.At.X).ThenBy(x => x.At.Y).ToList();
        Pt[] known = [.. war.Of(NodeKind.Battle).Where(x => x.Ready).Select(x => x.At), .. goals.Where(x => taken.Contains(x.At)).Select(x => x.At)];
        goals.RemoveAll(x => known.Any(k => k.Distance(x.At) <= Together));
        Pt[] ahead = [.. war.Nodes.Values.Where(x => x is { Hidden: true, Completed: false, Kind: NodeKind.Battle }).Select(x => x.At)];
        var list = new List<Place>();
        // Each outpost for itself, and only from close by: there are many.
        if (recruit)
            foreach (var x in war.Of(NodeKind.Outpost).Where(x => x is { Unlocked: false, Completed: false, Hidden: false }).OrderBy(x => x.At.X).ThenBy(x => x.At.Y).ToArray()) Add([x], false, 4);
        while (goals.Count > 0 && !list.Any(x => x.Troops > 0)) Add(goals, false, Scouted);
        // The edge of the known atlas comes after that: what lies behind it is not told, and not where.
        var fog = war.Nodes.Values.Where(x => x.Hidden && war.Links.GetValueOrDefault(x.At, []).Any(y => war.Nodes.TryGetValue(y, out var n) && !n.Hidden && ForScouts(n))).OrderBy(x => x.At.X).ThenBy(x => x.At.Y).ToList();
        while (fog.Count > 0) Add(fog, true, 4);
        return list;

        void Add(List<AtlasNode> goals, bool fog, int most)
        {
            var first = goals[0]; // a castle, as long as there is one
            Pt[] all = [.. goals.Where(x => x.At.Distance(first.At) <= Together).Select(x => x.At)];
            goals.RemoveAll(x => all.Contains(x.At));
            var ways = new Dictionary<Pt, (int Steps, Pt Next)>();
            var queue = new Queue<(Pt At, int Steps)>(all.Select(x => (x, 0)));
            while (queue.TryDequeue(out var from))
                if (from.Steps < most)
                    foreach (var to in war.Links.GetValueOrDefault(from.At, []).OrderBy(x => x.X).ThenBy(x => x.Y))
                        if (!taken.Contains(to) && !war.Refused.Contains(to) && war.Nodes.TryGetValue(to, out var n) && !n.Hidden && ForScouts(n) && ways.TryAdd(to, (from.Steps + 1, from.At)))
                            queue.Enqueue((to, from.Steps + 1));
            if (ways.Count > 0) list.Add(new(fog ? "unexplored ground" : first.Recruit?.Name ?? first.Name, all.Length + (!fog && first.Kind == NodeKind.PlayerCastle ? 3 : 0), fog, fog && ahead.Length > 0 ? Math.Min(80, ahead.Min(x => x.Distance(first.At))) : 80, all, ways,
                !fog && first.Kind == NodeKind.Outpost ? Math.Clamp((first.Recruit?.BasePower ?? 0) * (first.Recruit?.Rank ?? 1) / 8, 0.5, 1.5) : 0));
        }
    }

    /// <summary>The longest walk to a next map worth suggesting.</summary>
    public const double Far = 12;

    /// <summary>Maps in the queue and those that can be added one after another without a long walk.</summary>
    private int Room(WarState war, int commander)
    {
        var chain = war.Trips.Where(x => x.Value.Owner == commander).Select(x => x.Key).ToList();
        if (chain.Count == 0 || war.CanSend.Count == 0) return tuning.CommanderQueue; // idle or not read: anything goes
        var open = war.CanSend.Where(x => !war.Trips.ContainsKey(x) && !war.Refused.Contains(x) && war.Nodes.TryGetValue(x, out var n) && ForCommanders(n) && !n.Loot).ToList();
        for (var i = 0; i < chain.Count && chain.Count < tuning.CommanderQueue; i++)
        {
            var near = open.Where(x => x.Distance(chain[i]) <= Far).ToArray();
            chain.AddRange(near);
            foreach (var x in near) open.Remove(x);
            chain.AddRange(Behind(war, chain[i]).Select(x => x.At).Where(x => !chain.Contains(x)).ToArray());
        }
        return chain.Count;
    }

    /// <summary>Locked maps a commander can go on to from this one.</summary>
    private static IEnumerable<AtlasNode> Behind(WarState war, Pt from, bool scouting = false) => war.Links.GetValueOrDefault(from, []).Select(x => war.Nodes.GetValueOrDefault(x)).OfType<AtlasNode>()
        .Where(x => x is { Unlocked: false, Hidden: false } && (scouting ? ForScouts(x) : ForCommanders(x)) && !x.Loot && !war.Trips.ContainsKey(x.At) && !war.Refused.Contains(x.At));

    /// <summary>Outposts that can be bought from once this map is done.</summary>
    private static int NewOutposts(WarState war, Pt at) => war.Links.GetValueOrDefault(at, []).Count(x => war.Nodes.TryGetValue(x, out var n) && n is { Kind: NodeKind.Outpost, Unlocked: false, Completed: false });

    /// <summary>Maps behind this one that are still locked.</summary>
    private static int NewGround(WarState war, Pt at) => war.Links.TryGetValue(at, out var near) ? near.Count(x => war.Nodes.TryGetValue(x, out var n) && n is { Unlocked: false, Completed: false }) : 0;

    /// <summary>What the queued maps ask for on average, or the setting while none has been read.</summary>
    private double PowerPerMap(WarState war) => war.Trips.Values.Where(x => x.Power > 0).Select(x => (double)x.Power).DefaultIfEmpty(tuning.CommanderPowerPerMap).Average();

    /// <summary>The dearest map last: it has to be entered with all the Power it asks for, whatever the others have cost.</summary>
    private double QueueNeeds(WarState war, int commander, int queued, double each)
    {
        var asks = war.Trips.Values.Where(x => x.Owner == commander && x.Power > 0).Select(x => (double)x.Power).ToList();
        while (asks.Count < queued) asks.Add(each);
        return asks.Count == 0 ? 0 : asks.Max() + (asks.Sum() - asks.Max()) * tuning.CommanderLoss;
    }

    private static IEnumerable<Upkeep> Runouts(CommanderPlan[] commanders) => commanders.Where(x => x.Short > 0).Select(x =>
        new Upkeep($"{x.Name} may run out of Power: {Economy.Num(x.Short)} short", $"{Maps(x.Queued)} ask for {Economy.Num(x.Needs)}. {Remedy(x)}", true, []));

    private static string Last(int count) => count == 1 ? "last map" : $"last {count} maps";

    private static string Remedy(CommanderPlan c)
    {
        var add = string.Join(", ", c.Army.Select(x => $"{x.Count} {RankName(x.Rank)}{x.Name} ({(x.Ranged ? "bottom" : "top")} row)"));
        var still = c.Needs - c.Power;
        return add == "" ? $"No spare troops: buy more or cancel the {Last(c.Cancel)}."
            : still <= 0 ? $"Add {add}, or cancel the {Last(c.Cancel)}."
            : $"Add {add}, and cancel the {Last(Math.Min(c.Queued, (int)Math.Ceiling(still / (c.Needs / c.Queued))))} or buy {Economy.Num(still)} Power.";
    }

    /// <summary>The maps are read when the portrait is clicked. More may have been added since: the total time tells about how many.</summary>
    private static int Queued(WarState war, int commander) => war.Trips.Values.Count(x => x.Owner == commander) is > 0 and var known ? known
        : war.CommanderTime[commander] is { } time ? (int)Math.Round(time.Left.TotalMinutes / war.Trips.Values.Select(x => x.Time.Seconds / 60.0).DefaultIfEmpty(60).Average()) : 0;

    private static bool ForCommanders(AtlasNode n) => n is { Kind: NodeKind.Map, Completed: false, Content.Length: 0 };

    /// <summary>A scout takes what lies on the way, map bosses too. Only the great bosses of the atlas are the player's own.</summary>
    private static bool ForScouts(AtlasNode n) => n is { Kind: NodeKind.Map, Completed: false } && !n.AreaId.Contains("UberBoss") && !n.AreaId.Contains("LeagueBoss");

    /// <summary>Open maps with something on them: a commander would clear them without you getting the Gold or the encounter.</summary>
    private static Pt[] KeepForYourself(WarState war) => [.. war.Of(NodeKind.Map).Where(x => x.Ready && !ForCommanders(x) && !war.Ahead.Any(a => a.Contains(x.At))).Select(x => x.At)];
}
