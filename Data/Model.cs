using System;
using System.Collections.Generic;
using System.Linq;

namespace ConquerorsGuide;

// Plain data without HUD types: GameReader fills it, Economy and Planner work on it, and it can be tested offline.

public readonly record struct Pt(int X, int Y)
{
    public double Distance(Pt o) => Math.Sqrt((double)(X - o.X) * (X - o.X) + (double)(Y - o.Y) * (Y - o.Y));
}

public sealed record Squad(string Id, string Name, int BasePower, double Rank, bool Ranged, int Count)
{
    public double Each => BasePower * Rank;
    public double Power => Each * Count;
}

/// <summary>One taken place in the army of a commander. The Id is empty when the kind could not be read.</summary>
public sealed record Stand(string Id, string Name, int Count);

/// <summary>A countdown the game showed at some moment.</summary>
public sealed record Countdown(int Seconds, DateTime Read)
{
    public TimeSpan Left => Read.AddSeconds(Seconds) - DateTime.Now is var x && x > TimeSpan.Zero ? x : TimeSpan.Zero;
}

/// <param name="Power">Power the map asks of the commander.</param>
/// <param name="Running">Its time goes down: the commander is on the way or at work there. The others wait for their turn.</param>
/// <param name="Owner">Index of the commander.</param>
/// <param name="Seq">Place in the order the maps were queued, 0 when that was not seen.</param>
public sealed record Trip(Countdown Time, int Power, bool Running, int Owner, int Seq = 0);

public enum NodeKind { Map, Battle, StoryCastle, PlayerCastle, Outpost, Bastion, FrozenLake, Sanctuary }

public sealed class AtlasNode
{
    public Pt At;
    public string AreaId = "", Name = "";
    public bool Visited, Unlocked, Completed;
    /// <summary>A commander has cleared the map and the loot waits on it.</summary>
    public bool Loot;
    public string? Territory;
    public Recruit? Recruit;
    public string[] Content = [];

    public NodeKind Kind => AreaId switch
    {
        "Conquerors_Endgame_Recruit" => NodeKind.Outpost,
        "Conquerors_Castle_Unclaimed" => NodeKind.Bastion,
        "Conquerors_Castle_Ezomyte" or "Conquerors_Castle_Maraketh" or "Conquerors_Castle_Karui" => NodeKind.StoryCastle,
        "Conquerors_Castle_Vampire" => NodeKind.FrozenLake,
        "Conquerors_Castle_Vampire_Arena" => NodeKind.Sanctuary,
        _ when AreaId.StartsWith("Conquerors_Castle_", StringComparison.Ordinal) => NodeKind.PlayerCastle,
        _ when AreaId.StartsWith("Conquerors_", StringComparison.Ordinal) => NodeKind.Battle,
        _ => NodeKind.Map,
    };

    /// <summary>Still under the fog of the atlas. The game holds it in memory, but the player has never seen it: nothing may be planned with it.</summary>
    public bool Hidden;

    /// <summary>A castle that was fought for, or may have been reopened by a battle, since the game told about it last.</summary>
    public bool Unsure;

    public bool Ready => Unlocked && !Completed && !Hidden;
    /// <summary>
    /// Drawn with burning swords: half again the enemy Power of the others, and the most reliable Beckon Warlord. The game does not say so, it is
    /// the same four kinds of battle everywhere. A Powerful Map Boss has nothing to do with it.
    /// </summary>
    public bool Burning => AreaId is "Conquerors_Ziggurat_Endgame" or "Conquerors_Karui_Defence_Endgame" or "Conquerors_WaterTemple_Endgame" or "Conquerors_Village_Defence_Endgame";
    public bool WarSupplies => Content.Contains("IncreasedSupplies");
    public bool HuntingGround => Content.Any(x => x.StartsWith("ConquerorsSpecialVampire", StringComparison.Ordinal));
    public bool Tower => Content.Contains("FortressTower");
}

/// <param name="Cost">Gold for one soldier in the game files.</param>
public sealed record Recruit(string TroopId, string Name, int Cost, int BasePower, double Rank)
{
    public double GoldPerPower => BasePower > 0 ? Cost / (BasePower * Rank) : double.MaxValue;
}

/// <summary>One building of the faction's stronghold. Production: soldiers per hour.</summary>
public sealed record Building(string Id, string Name, int Supplies, int Production, string? TroopId, string? Previous);

public sealed class WarState
{
    public string League = "", Faction = "", AreaId = "", AreaName = "";
    public bool InHub, AtlasOpen;
    public int Supplies, Gold;
    public List<Squad> Army = [], Reserve = [], Waiting = [];
    public List<Building> Buildings = [];
    /// <summary>Base Power of one soldier by troop id.</summary>
    public Dictionary<string, int> TroopPower = [];
    public Dictionary<Pt, AtlasNode> Nodes = [];
    public Dictionary<Pt, HashSet<Pt>> Links = [];
    /// <summary>Waystones by tier, as far as the game has loaded the stash tabs.</summary>
    public int[] Waystones = new int[17];
    /// <summary>Sevira's First, Second and Third Signet.</summary>
    public int[] Signets = new int[3];
    public bool[] CommanderAlert = new bool[3];
    /// <summary>Time until the whole queue of a commander is done, null when they have no orders.</summary>
    public Countdown?[] CommanderTime = new Countdown?[3];
    /// <summary>What the game says they do, such as "Running Map" or "Travelling to Map".</summary>
    public string[] CommanderStatus = ["", "", ""];
    /// <summary>What stands on the taken places of each commander, out of eight; null until read.</summary>
    public Stand[]?[] Armies = new Stand[]?[3];
    /// <summary>Time until a travelling commander reaches the map.</summary>
    public Countdown?[] Arrival = new Countdown?[3];
    /// <summary>The portrait clicked last while the atlas has been open, -1 for none.</summary>
    public int Selected = -1;
    /// <summary>The panel of the game shows the Power of the selected commander, so there is no doubt whose queue is drawn.</summary>
    public bool SelectedSure;
    /// <summary>The maps each commander is to do next, in order. Lasts while the queue is being rearranged.</summary>
    public readonly List<Pt>[] Ahead = [[], [], []];
    public bool AheadOutward, AheadScout, AheadRecruit;
    /// <summary>The side of the world each commander scouts.</summary>
    public Compass? Compass;
    /// <summary>Where each commander stood when their scouting was planned.</summary>
    public Pt?[] AheadFrom = new Pt?[3];
    /// <summary>The atlas has been open for a while: the game needs some seconds to load what is around the screen.</summary>
    public bool Settled;
    /// <summary>The atlas is on the screen, not just about to be drawn.</summary>
    public bool Shown;
    /// <summary>Since when the next map of each plan has had no ring although the commander is selected.</summary>
    public DateTime?[] Blocked = new DateTime?[3];
    /// <summary>The portraits have been read since the plugin started.</summary>
    public bool CommandersSeen;
    /// <summary>Kinds of troops the player fights with: they are never offered to a commander.</summary>
    public HashSet<string> Mine = [];
    /// <summary>Power asked for by the maps each commander has finished since their army was read last.</summary>
    public double[] FinishedAsk = new double[3];
    /// <summary>Queued maps of all commanders. The atlas draws only the queue of the selected one, the others are remembered.</summary>
    public Dictionary<Pt, Trip> Trips = [];
    /// <summary>Maps the game ringed while a commander was selected: those they can be sent to.</summary>
    public HashSet<Pt> CanSend = [];
    /// <summary>Open maps on the screen without a ring while a commander was selected: nobody can be sent there.</summary>
    public HashSet<Pt> NoRing = [];
    public string RarityBonus = "", CastlesHeld = "";
    public Dictionary<Pt, int> EnemyPower = [];
    /// <summary>Power a map asks for before it can be entered, by you or by the selected commander.</summary>
    public Dictionary<Pt, int> RequiredPower = [];
    /// <summary>Maps the player reported as not selectable for a commander.</summary>
    public HashSet<Pt> Refused = [];
    /// <summary>Fights that ask for a siege weapon.</summary>
    public HashSet<Pt> NeedSiege = [];
    /// <summary>Power in each commander's own army, null until the army window has been opened once.</summary>
    public double?[] CommanderPower = new double?[3];

    /// <summary>The map next to which each commander was last seen standing or walking; null until their portrait has been clicked.</summary>
    public Pt?[] Avatar = new Pt?[3];
    /// <summary>The queue drawn now differs from the one remembered and waits for another look.</summary>
    public bool Pending { get; private set; }
    /// <summary>A map was added to the queue, and the maps it opened have been read: the rest of the plan is made anew.</summary>
    public bool[] Regrow = new bool[3];
    /// <summary>Something changed that the plan should answer at once.</summary>
    public bool News;
    /// <summary>The atlas should be read again without delay: a queue is being confirmed, or a new map opens others.</summary>
    public bool Hurry => Pending || _grew >= 0;
    /// <summary>All castles of the faction as the Faction Influence Panel showed them last, and which faction that was. They change hands every day.</summary>
    public HeldCastle[] Held = [];
    public string HeldOf = "";
    public HeldCastle[] Castles => HeldOf == Faction ? Held : [];
    /// <summary>When a scan looked at each of them.</summary>
    public readonly Dictionary<Pt, DateTime> SeenAt = [];
    /// <summary>Battles the player has won, until the game opens them again.</summary>
    public readonly Dictionary<Pt, DateTime> DoneAt = [];
    /// <summary>Kinds of battle the player has entered: others are finished on the atlas as well, when a castle changes hands.</summary>
    public readonly HashSet<string> Fought = [];
    /// <summary>The castle of the faction in the middle of the screen, or the last one that was: its battles need no journey.</summary>
    public Pt? Here;
    /// <summary>The place of the step to do now, or the castle next to it, is on the screen: no need to travel.</summary>
    public bool NowInSight;

    /// <summary>How far from a castle a battle counts as one of its own: half a screen.</summary>
    private const double Around = 20;
    /// <summary>The castle to travel to for a place, null when none is close to it.</summary>
    public HeldCastle? CastleAt(Pt at) => Castles.Where(x => x.At.Distance(at) <= Around).MinBy(x => x.At.Distance(at));
    /// <summary>Open battles around a castle, each battle at one castle only.</summary>
    public AtlasNode[] BattlesAt(HeldCastle castle) => [.. Of(NodeKind.Battle).Where(x => x.Ready && x.At.Distance(castle.At) <= Around && CastleAt(x.At) == castle)];

    /// <summary>How many battles around a castle the player has won.</summary>
    public int DoneBy(HeldCastle castle) => DoneAt.Keys.Count(x => CastleAt(x) == castle);

    /// <summary>A battle as the atlas shows it now, after it could be fought before.</summary>
    public void Track(AtlasNode battle, bool before)
    {
        if (battle.Ready) DoneAt.Remove(battle.At);
        else if (before && battle.Completed && Fought.Contains(battle.AreaId)) DoneAt[battle.At] = DateTime.Now;
    }

    /// <summary>Told when a queue changes, for the log.</summary>
    public Action<string>? Note;

    private int _misfits, _order, _looks, _waited, _lookOf, _grew = -1;
    private HashSet<Pt> _look = [];
    private readonly DateTime?[] _idleSince = new DateTime?[3];
    private readonly Dictionary<Pt, int> _seen = [];

    /// <summary>The commander is busy for longer than the maps known of them take: their queue has not been read, or only in part.</summary>
    public bool Unread(int i) => CommanderTime[i] is { } total && Trips.Values.Where(x => x.Owner == i).Sum(x => x.Time.Left.TotalSeconds) < total.Left.TotalSeconds * 0.8;

    /// <summary>The atlas was closed: what is read right after it opens again says little.</summary>
    public void Rest()
    {
        Array.Clear(_idleSince);
        (_looks, _look, Pending, _grew) = (0, [], false, -1);
    }

    /// <summary>
    /// One look at the whole atlas. Queues once read are kept: a commander has to be without orders for a while before the queue is forgotten,
    /// and a queue with other maps than before has to be seen twice, or four times when it looks like that of another commander.
    /// </summary>
    public void Look(IReadOnlyDictionary<Pt, (Countdown Time, int Power)> drawn, Countdown? marker, DateTime now)
    {
        const double idleSeconds = 15;
        for (var i = 0; i < 3; i++) _idleSince[i] = CommandersSeen && CommanderTime[i] == null && CommanderStatus[i] == "" ? _idleSince[i] ?? now : null;
        int[] Counts() => [.. Enumerable.Range(0, 3).Select(i => Trips.Values.Count(x => x.Owner == i))];
        var before = Counts();
        Pending = false;
        if (drawn.Count > 0)
        {
            var keys = drawn.Keys.ToHashSet();
            _looks = _lookOf == Selected && _look.SetEquals(keys) ? _looks + 1 : 1;
            (_look, _lookOf) = (keys, Selected);
            Queued(drawn);
            var owners = keys.Where(Trips.ContainsKey).GroupBy(x => Trips[x].Owner).ToArray();
            var same = owners is [var one] && one.Count() == keys.Count && before[one.Key] == keys.Count && (Selected < 0 || Selected == one.Key);
            var strangers = Selected < 0 ? 0 : owners.Where(x => x.Key != Selected).Sum(x => x.Count());
            Pending = _looks < (same ? 1 : strangers * 2 >= keys.Count ? 4 : 2);
        }
        _waited = Pending ? _waited + 1 : 0;
        SetQueue(Pending ? new Dictionary<Pt, (Countdown, int)>() : drawn, marker, i => _idleSince[i] is not { } since || (now - since).TotalSeconds < idleSeconds);
        if (_waited > 10) Pending = false; // no hurry any more
        var after = Counts();
        if (!before.SequenceEqual(after)) News = true;
        if (Selected >= 0 && (after[Selected] > before[Selected] || after[Selected] == 0 && before[Selected] > 0)) _grew = Selected; // the next look shows what it opened, or what an empty queue leaves
        else if (_grew >= 0 && !Pending)
        {
            if (Selected == _grew) Regrow[_grew] = true;
            _grew = -1;
            News = true;
        }
        if (!before.SequenceEqual(after)) Note?.Invoke($"queues {string.Join("/", before)} -> {string.Join("/", after)}, drawn {drawn.Count}, selected {Selected}{(SelectedSure ? " sure" : "")}, status {string.Join("/", CommanderStatus)}");
    }

    /// <summary>Maps are queued one by one: one new map since the last look is the next in line. Several at once could be in any order.</summary>
    private void Queued(IReadOnlyDictionary<Pt, (Countdown Time, int Power)> drawn)
    {
        var fresh = drawn.Keys.Where(x => !_seen.ContainsKey(x)).ToArray();
        foreach (var at in fresh) _seen[at] = fresh.Length == 1 ? ++_order : Trips.TryGetValue(at, out var t) ? t.Seq : 0;
        _order = Math.Max(_order, _seen.Values.Max());
    }

    /// <summary>
    /// Takes over the queue drawn on the atlas: that of the selected commander. Without a click to go by, the times of the maps have to match
    /// the time below one portrait only; when they do not, nothing is changed.
    /// </summary>
    /// <param name="keep">Commanders whose queue stays although no time is shown for them.</param>
    /// <param name="marker">Time on the label of the commander: until they arrive, or once they have arrived until the map is done.</param>
    public void SetQueue(IReadOnlyDictionary<Pt, (Countdown Time, int Power)> drawn, Countdown? marker = null, Func<int, bool>? keep = null)
    {
        for (var i = 0; i < 3; i++)
            if (CommandersSeen && CommanderTime[i] == null && keep?.Invoke(i) != true) Drop(i);
        // Finished maps leave the queue of every commander, drawn or not.
        foreach (var (at, trip) in Trips.Where(x => !drawn.ContainsKey(x.Key) && Nodes.TryGetValue(x.Key, out var n) && (n.Completed || n.Loot)).ToArray())
        {
            FinishedAsk[trip.Owner] += trip.Power;
            Trips.Remove(at);
        }
        if (drawn.Count == 0) return;

        Queued(drawn);

        var sum = drawn.Values.Sum(x => x.Time.Left.TotalSeconds);
        // The time below the portrait runs ahead of the maps, so it may be shorter, hardly longer. Far off: maps are being added, not yet sent.
        bool Fits(int i, double least = 0.75) => CommanderTime[i] is { } total && total.Left.TotalSeconds is var x && x <= sum + 150 && x >= sum * least;
        Pt? Next(double minutes) => marker == null ? null : drawn.Where(x => Math.Abs(x.Value.Time.Left.TotalMinutes - marker.Left.TotalMinutes - minutes) < 0.5)
            .OrderBy(x => Math.Abs(x.Value.Time.Left.TotalMinutes - marker.Left.TotalMinutes - minutes)).Select(x => (Pt?)x.Key).FirstOrDefault();
        var arrived = Next(0);
        var walking = arrived == null ? Next(Routes.ClearMinutes) : null;
        bool Suits(int i) => CommanderStatus[i] == "" || arrived == null && walking == null || CommanderStatus[i].StartsWith("Running", StringComparison.Ordinal) == (arrived != null);
        var who = Selected;
        if (who >= 0)
        {
            if (!SelectedSure && !Fits(who)) return;
        }
        else
        {
            var fits = Enumerable.Range(0, 3).Where(i => Fits(i) && Suits(i)).ToArray();
            var known = drawn.Keys.Where(Trips.ContainsKey).GroupBy(x => Trips[x].Owner).OrderByDescending(x => x.Count()).Select(x => x.Key).DefaultIfEmpty(-1).First();
            if (fits.Contains(known)) who = known;
            else if (known >= 0 && ++_misfits < 3) return;
            else if (fits.Where(x => Fits(x, 0.92)).ToArray() is [var only]) who = only;
            else return;
        }
        _misfits = 0;
        Arrival[who] = walking != null ? marker : null;
        var before = Trips.Where(x => x.Value.Owner == who).ToDictionary(x => x.Key, x => x.Value);
        Drop(who);
        foreach (var (at, (time, power)) in drawn) Trips[at] = new(time, power, drawn.Count == 1, who, _seen[at]);
        foreach (var at in _seen.Keys.Where(x => !Trips.ContainsKey(x)).ToArray()) _seen.Remove(at);

        // Travel times change whenever the queue is edited, but only one of them runs with the clock.
        var running = drawn.Keys.Where(before.ContainsKey).Select(at => (At: at, Old: before[at], Ran: (drawn[at].Time.Read - before[at].Time.Read).TotalSeconds, Fell: before[at].Time.Seconds - drawn[at].Time.Seconds))
            .Where(x => x.Old.Running ? x.Fell >= 0 : x.Fell > 0 && Math.Abs(x.Fell - x.Ran) <= Math.Max(3, x.Ran * 0.1))
            .OrderByDescending(x => x.Old.Running).ThenBy(x => Math.Abs(x.Fell - x.Ran)).Take(1).ToArray();
        // The label names the map right away.
        if ((arrived ?? walking) is { } current)
        {
            Trips[current] = Trips[current] with { Running = true };
            return;
        }
        foreach (var x in running) Trips[x.At] = Trips[x.At] with { Running = true };

        void Drop(int commander)
        {
            foreach (var at in Trips.Where(x => x.Value.Owner == commander).Select(x => x.Key).ToArray()) Trips.Remove(at);
        }
    }

    public double OwnPower => Army.Sum(x => x.Power) + Reserve.Sum(x => x.Power);
    public double WaitingPower => Waiting.Sum(x => x.Power);
    public IEnumerable<AtlasNode> Of(NodeKind kind) => Nodes.Values.Where(x => x.Kind == kind);
    /// <summary>Battles since all three story castles were seen on the atlas: each of them may have reopened one.</summary>
    public int FightsSince;
    /// <summary>Castles that were closed when they were seen last, and may be open by now.</summary>
    public int MaybeOpen => Math.Max(0, 3 - Of(NodeKind.StoryCastle).Count()) + Math.Min(FightsSince, Of(NodeKind.StoryCastle).Count(x => x is { Unsure: true, Ready: false }));

    /// <summary>"2 of 3", or "1-2 of 3" when a battle may have opened one that has not been seen since.</summary>
    public string CastlesOpen => Of(NodeKind.StoryCastle).Count(x => x.Ready) is var open && MaybeOpen > 0 ? $"{open}-{Math.Min(3, open + MaybeOpen)} of 3" : $"{open} of 3";

    /// <summary>A battle can reopen any castle, a siege closes its own. The game tells about neither until the castle is near the part of the atlas on the screen.</summary>
    public void Entered(string areaId)
    {
        var kind = new AtlasNode { AreaId = areaId }.Kind;
        if (kind == NodeKind.Battle) FightsSince++;
        if (kind == NodeKind.Battle) Fought.Add(AreaId);
        if (kind is NodeKind.Battle or NodeKind.StoryCastle)
            foreach (var c in Of(NodeKind.StoryCastle))
                if (kind == NodeKind.Battle || c.AreaId == areaId) c.Unsure = true;
    }

    /// <summary>The game has just told how things stand with this castle.</summary>
    public void Saw(AtlasNode castle)
    {
        castle.Unsure = false;
        if (Of(NodeKind.StoryCastle).Count(x => !x.Unsure) >= 3) FightsSince = 0;
    }

    public bool StoryDone => Of(NodeKind.Sanctuary).Any(x => x.Completed);
    public int HighWaystones => Waystones.Skip(15).Sum();
}

/// <param name="Way">Maps that open the way to a battle, which a commander can run as well.</param>
/// <param name="Look">Nothing to run there: the place has to be on the screen for a moment.</param>
/// <param name="Travel">The castle to travel to first, null when the place is near the own ones.</param>
public sealed record Step(string Title, string Why, string[] How, Pt[] Targets, bool Done = false, bool Look = false, bool Way = false, HeldCastle? Travel = null);

public sealed record Upkeep(string Title, string Detail, bool Urgent, Pt[] Targets)
{
    /// <summary>Recruits wait in the stronghold: shown on the atlas only.</summary>
    public bool Hire { get; init; }
}

/// <param name="Army">What to add from the reserve; empty when the commander has enough.</param>
/// <param name="Has">Power the commander already leads, null when unknown.</param>
/// <param name="Maps">Maps the army is good for, those already queued included.</param>
/// <param name="Queued">Maps in the queue now.</param>
/// <param name="Needs">Power those maps ask for together.</param>
/// <param name="First">Number of the first map of the shared list to send them to, 0 for none.</param>
/// <param name="Send">How many from there on.</param>
public sealed record CommanderPlan(string Name, Squad[] Army, double Power, double? Has, int Maps, double Hours, int First = 0, int Send = 0, int Queued = 0, double Needs = 0)
{
    /// <summary>Power missing for the maps already in the queue, as if each took all the Power it asks for.</summary>
    public double Short => Has is { } has && Queued > 0 ? Math.Max(0, Needs - has) : 0;
    /// <summary>Maps to cancel when nothing is added.</summary>
    public int Cancel => Short > 0 ? Math.Min(Queued, (int)Math.Ceiling(Short / (Needs / Queued))) : 0;
}

/// <summary>Who leads how much: the player first, then the commanders.</summary>
public sealed record Share(string Who, double Has, bool Ok, string Advice);

/// <param name="Path">The maps to run, in order, and the battle at the end.</param>
public sealed record Soon(AtlasNode Battle, Pt[] Path)
{
    public int Maps => Path.Length - 1;
}

public sealed record Plan(StrategyInfo Strategy, Step[] Steps, Upkeep[] Upkeep, Share[] Split, CommanderPlan[] Commanders, Pt[] SendTo, CommanderRoute[] Routes, TroopPlan? Troops, Pt[] NotForCommanders, string ArmyAdvice, string BuyAdvice, Stage? Stage = null, bool Scouting = false)
{
    /// <summary>Castles to move the atlas to: those to siege now, and those that have to be seen again.</summary>
    public CastleLine[] Lines { get; init; } = [];
    /// <summary>Burning battles that are still locked, with the few maps that open them.</summary>
    public Soon[] Soon { get; init; } = [];
}

/// <param name="Look">Only has to come on the screen for a moment: it may be open by now.</param>
public sealed record CastleLine(Pt At, string Name, bool Look);

/// <summary>Where the player stands in the cycle of battles and castles.</summary>
public sealed record Stage(string Title, string Detail);



public enum StrategyId { Auto, Story, Campaign, SignetLoop, SeviraLoop, SmallArmy, BigArmy, Commanders }

/// <param name="PerHour">Divine Orbs an hour; null when nobody has published a number that can be priced.</param>
/// <param name="Basis">Where the number comes from.</param>
public sealed record StrategyInfo(StrategyId Id, string Name, string Summary, double? PerHour, double? PerCycle, string CycleName,
    string Basis, string[] Breakdown, bool Possible, string Blocker);

/// <summary>One finished run, measured from entering the map to being back in the hideout.</summary>
public sealed record RunRecord(DateTime Ended, string AreaId, string Kind, double Minutes, int Supplies, int Gold, double PowerLost, double LootEx);
