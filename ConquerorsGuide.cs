using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using ExileCore2;
using ExileCore2.PoEMemory.MemoryObjects;
using Newtonsoft.Json;
using RectangleF = ExileCore2.Shared.RectangleF;

namespace ConquerorsGuide;

public class ConquerorsGuide : BaseSettingsPlugin<ConquerorsGuideSettings>
{
    /// <summary>What survives a restart of the HUD.</summary>
    private sealed class Memory
    {
        /// <summary>Three castles were open and are being cleared in a row.</summary>
        public bool CastlePhase;
        public List<RunRecord> Runs = [];
        public Dictionary<string, int> EnemyPower = [];
        public string Faction = "";
        public List<string> Refused = [];
        /// <summary>Maps a commander can be sent to, and the maps in their queues.</summary>
        public List<string> CanSend = [];
        public Dictionary<string, Trip> Orders = [];
        /// <summary>Kinds of troops kept for the own battles, null until the player's army has been seen.</summary>
        public HashSet<string>? Mine;
        /// <summary>The next maps planned for each commander.</summary>
        public string[][] Ahead = [];
        public bool AheadOutward, AheadScouting, AheadRecruit;
        public int Rules;
        public Compass? Compass;
        /// <summary>Where the commanders were seen last.</summary>
        public string[] Avatars = [];
        /// <summary>Power lost on commander maps, as a part of the Power those maps asked for.</summary>
        public List<double> CommanderLosses = [];
        /// <summary>Power of the commanders over time: shows what their maps cost.</summary>
        public List<string> CommanderLog = [];
        public HashSet<string> Built = [];
        /// <summary>Castles, battles to fight and the other landmarks: the game tells only about those near the screen.</summary>
        public List<Place> Places = [];
        /// <summary>The league they belong to.</summary>
        public string PlacesOf = "";
        public int FightsSince;
        /// <summary>Where the player dragged the button on the atlas.</summary>
        public float[]? ButtonAt;
        /// <summary>Castles of the faction and when a scan looked at them.</summary>
        public List<Held> Castles = [];
        public string CastlesOf = "";
        /// <summary>Battles the player has won.</summary>
        public Dictionary<string, DateTime> Done = [];
    }

    private sealed record Held(string Name, int X, int Y, DateTime? Seen);
    private sealed record Place(int X, int Y, string AreaId, string Name, bool Visited, bool Unlocked, bool Completed, bool Unsure, float[]? World, string[]? Content = null);

    private readonly SettingsMenu _menu = new();
    private GameReader? _reader;
    private RunLedger _ledger = new([]);
    private Memory _memory = new();
    private AtlasMarks? _marks;
    private GuideWindow? _window;
    private AtlasButton? _button;
    private PriceBook _prices = new();
    private Task<PriceBook>? _loading;
    private UiProbe? _probe;
    private GuideView? _view;
    private long _nextPlan, _nextPrices, _nextReport;
    private TroopMover? _mover;
    private CastleTravel? _travel;
    /// <summary>Whichever of them moves the mouse now, or has something to say about it.</summary>
    private Hand[] Hands => _mover == null || _travel == null ? [] : [_mover, _travel];
    private double _loot, _lastOwn;
    private readonly double?[] _lastLed = new double?[3];
    private string _fault = "";
    private bool _recalled, _atlasSeen;
    private long _nextAtlas;
    private string _places = "";

    private string MemoryFile => Path.Combine(ConfigDirectory, "memory.json");

    public override bool Initialise()
    {
        _menu.Tab("Status", DrawStatus);
        try
        {
            if (File.Exists(MemoryFile))
                _memory = JsonConvert.DeserializeObject<Memory>(File.ReadAllText(MemoryFile)) ?? new();
        }
        catch (Exception e) when (e is IOException or JsonException) { _fault = "memory.json could not be read: " + e.Message; }

        _reader = new GameReader(GameController);
        foreach (var (key, power) in _memory.EnemyPower)
            if (At(key) is { } at) _reader.War.EnemyPower[at] = power;
        foreach (var key in _memory.Refused)
            if (At(key) is { } at) _reader.War.Refused.Add(at);
        foreach (var key in _memory.CanSend)
            if (At(key) is { } at) _reader.War.CanSend.Add(at);
        foreach (var (key, trip) in _memory.Orders)
            if (At(key) is { } at) _reader.War.Trips[at] = trip;
        for (var i = 0; i < Math.Min(3, _memory.Ahead.Length); i++) _reader.War.Ahead[i].AddRange(_memory.Ahead[i].Select(At).OfType<Pt>());
        (_reader.War.AheadOutward, _reader.War.AheadScout, _reader.War.AheadRecruit) = (_memory.AheadOutward, _memory.AheadScouting && _memory.Rules == Rules, _memory.AheadRecruit);
        _reader.War.Compass = _memory.Compass is { Headings.Length: 3 } compass ? compass : null;
        for (var i = 0; i < Math.Min(3, _memory.Avatars.Length); i++) _reader.War.Avatar[i] = At(_memory.Avatars[i]);
        _reader.War.Note = QueueLog;
        Array.Fill(_reader.War.Regrow, true);
        _ledger = new RunLedger(_memory.Runs);
        _marks = new AtlasMarks(Settings.Marks);
        _mover = new TroopMover(GameController);
        _travel = new CastleTravel(GameController, _reader);
        foreach (var hand in Hands) hand.Told = QueueLog;
        _window = new GuideWindow(Settings, _mover, _travel);
        _button = new AtlasButton(Settings.Window) { Place = _memory.ButtonAt is [var x, var y] ? new(x, y) : null };
        return true;
    }

    private string Beside(Pt at)
    {
        var war = _reader!.War;
        return $"({at.X},{at.Y}{(war.Trips.TryGetValue(at, out var trip) ? $" queued {trip.Owner}" : "")}{(war.Nodes.TryGetValue(at, out var n) ? n.Completed ? " done" : n.Unlocked ? " open" : "" : " ?")})";
    }

    /// <summary>Every change of a queue, so that a lost one can be explained afterwards.</summary>
    private void QueueLog(string text)
    {
        Save();
        if (!Settings.Window.Probe.Value) return;
        try { File.AppendAllText(Path.Combine(ConfigDirectory, "queue-log.txt"), $"{DateTime.Now:MM-dd HH:mm:ss} {text}\n"); }
        catch (IOException) { }
    }

    private static Pt? At(string key) => key.Split(',') is [var x, var y] && int.TryParse(x, out var px) && int.TryParse(y, out var py) ? new Pt(px, py) : null;

    public override void OnUnload() { GameFocus.Release(); foreach (var x in Hands) x.Release(); Save(); SaveAtlas(); }
    public override void OnClose() { GameFocus.Release(); foreach (var x in Hands) x.Release(); Save(); SaveAtlas(); }

    /// <summary>Counts up when routes are made in a new way: those planned before are dropped.</summary>
    private const int Rules = 2;
    private string AtlasFile => Path.Combine(ConfigDirectory, "atlas.json");

    /// <summary>When the atlas is closed, once in a while when it stays open, and at the end.</summary>
    private void SaveAtlas()
    {
        if (_reader is not { AtlasRead: true } || !_recalled || !_atlasSeen) return;
        _atlasSeen = false;
        try { AtlasBook.From(_reader.War, _reader.Positions).Save(AtlasFile); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _fault = "atlas.json could not be written: " + e.Message; }
    }

    private static bool Landmark(AtlasNode x) => x.Kind is NodeKind.StoryCastle or NodeKind.Sanctuary or NodeKind.FrozenLake or NodeKind.Bastion || x is { Kind: NodeKind.Battle, Ready: true };

    /// <summary>Puts the landmarks back that were seen in this league, once the league is known.</summary>
    private void Recall(GameReader reader)
    {
        var war = reader.War;
        if (_recalled || war.League == "") return;
        _recalled = true;
        if (_memory.PlacesOf != war.League)
        {
            (_memory.PlacesOf, _memory.Places) = (war.League, []);
            return;
        }
        if (war.HeldOf == "")
        {
            (war.Held, war.HeldOf) = ([.. _memory.Castles.Select(x => new HeldCastle(x.Name, new(x.X, x.Y)))], _memory.CastlesOf);
            foreach (var x in _memory.Castles) if (x.Seen is { } seen) war.SeenAt[new(x.X, x.Y)] = seen;
        }
        foreach (var (key, when) in _memory.Done) if (At(key) is { } won) war.DoneAt.TryAdd(won, when);
        war.FightsSince += _memory.FightsSince;
        foreach (var p in _memory.Places)
        {
            var at = new Pt(p.X, p.Y);
            var missed = war.FightsSince > _memory.FightsSince; // a battle entered before this was read
            if (!war.Nodes.TryAdd(at, new AtlasNode { At = at, AreaId = p.AreaId, Name = p.Name, Visited = p.Visited, Unlocked = p.Unlocked, Completed = p.Completed, Unsure = p.Unsure || missed, Content = p.Content ?? [] })) continue;
            if (p.World is [var x, var y, var z]) reader.Positions.TryAdd(at, new(x, y, z));
        }
        try { AtlasBook.Load(AtlasFile)?.Into(war, reader.Positions); }
        catch (Exception e) when (e is IOException or JsonException) { _fault = "atlas.json could not be read: " + e.Message; }
    }

    private void Save()
    {
        if (_reader == null) return;
        if (_recalled)
        {
            _memory.Places = [.. _reader.War.Nodes.Values.Where(Landmark)
                .Select(x => new Place(x.At.X, x.At.Y, x.AreaId, x.Name, x.Visited, x.Unlocked, x.Completed, x.Unsure, _reader.Positions.TryGetValue(x.At, out var w) ? [w.X, w.Y, w.Z] : null, x.Content))];
            _memory.FightsSince = _reader.War.FightsSince;
            _memory.Done = _reader.War.DoneAt.ToDictionary(x => $"{x.Key.X},{x.Key.Y}", x => x.Value);
            (_memory.Castles, _memory.CastlesOf) = ([.. _reader.War.Held.Select(x => new Held(x.Name, x.At.X, x.At.Y, _reader.War.SeenAt.TryGetValue(x.At, out var seen) ? seen : null))], _reader.War.HeldOf);
        }
        _memory.EnemyPower = _reader.War.EnemyPower.ToDictionary(x => $"{x.Key.X},{x.Key.Y}", x => x.Value);
        _memory.Refused = [.. _reader.War.Refused.Select(x => $"{x.X},{x.Y}")];
        _memory.CanSend = [.. _reader.War.CanSend.Select(x => $"{x.X},{x.Y}")];
        _memory.Ahead = [.. _reader.War.Ahead.Select(x => x.Select(p => $"{p.X},{p.Y}").ToArray())];
        _memory.Compass = _reader.War.Compass;
        _memory.Rules = Rules;
        (_memory.AheadOutward, _memory.AheadScouting, _memory.AheadRecruit) = (_reader.War.AheadOutward, _reader.War.AheadScout, _reader.War.AheadRecruit);
        _memory.Avatars = [.. _reader.War.Avatar.Select(x => x is { } p ? $"{p.X},{p.Y}" : "")];
        _memory.Orders = _reader.War.Trips.ToDictionary(x => $"{x.Key.X},{x.Key.Y}", x => x.Value);
        try
        {
            Directory.CreateDirectory(ConfigDirectory);
            File.WriteAllText(MemoryFile, JsonConvert.SerializeObject(_memory, Formatting.Indented));
        }
        catch (IOException e) { _fault = "memory.json could not be written: " + e.Message; }
    }

    public override void Tick()
    {
        if (_reader == null || !GameController.InGame) { foreach (var x in Hands) x.Release(); return; }
        try
        {
            foreach (var x in Hands) x.Tick();
            var now = Environment.TickCount64;
            LoadPrices(now);
            var fresh = _reader.Tick(now);
            var war = _reader.War;
            Recall(_reader);
            _atlasSeen |= war.AtlasOpen;
            if (_atlasSeen && (!war.AtlasOpen || now >= _nextAtlas))
            {
                if (_nextAtlas > 0) SaveAtlas();
                _nextAtlas = now + 60_000;
            }
            // At once: the castles may not come near the screen again for a long time.
            var places = $"{war.FightsSince} {string.Join(" ", war.Nodes.Values.Where(Landmark).Select(x => $"{x.At} {x.Unlocked} {x.Completed} {x.Unsure}"))}";
            if (_recalled && places != _places) { _places = places; Save(); }
            if (fresh && Settings.Strategy.MeasureRuns.Value && war.AreaId != "")
                if (_ledger.Tick(now, war, GameController.Area.CurrentArea?.Hash ?? 0, Loot)) Save();
            if (Settings.Window.Probe.Value) (_probe ??= new UiProbe(GameController, Path.Combine(ConfigDirectory, "ui-probe.txt"))).Tick(now, war.AtlasOpen);
            if (now >= _nextPlan || war.News)
            {
                war.News = false;
                _nextPlan = now + 1500;
                Replan(war);
            }
            _fault = "";
        }
        catch (Exception e)
        {
            var fault = e.GetType().Name + ": " + e.Message;
            if (fault != _fault) DebugWindow.LogError($"ConquerorsGuide: {e}");
            _fault = fault;
        }
    }

    /// <summary>English numbers for the length of a block: the HUD runs with the culture of Windows.</summary>
    private readonly struct EnglishNumbers : IDisposable
    {
        private readonly CultureInfo _before = CultureInfo.CurrentCulture;
        public EnglishNumbers() => CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        public void Dispose() => CultureInfo.CurrentCulture = _before;
    }

    private void Replan(WarState war)
    {
        using var english = new EnglishNumbers();
        var options = Settings.Strategy;
        var tuning = new Tuning
        {
            BuyFor = options.LongestQueue.Value, StockBattles = options.StockBattles.Value,
            CommanderLoss = _memory.CommanderLosses.Count >= Tuning.EnoughRuns ? Math.Clamp(Tuning.Median(_memory.CommanderLosses.TakeLast(20)), 0.05, 2) : 1, CommanderPowerPerMap = options.CommanderPower.Value, PowerMargin = options.PowerMargin.Value,
        }.WithRuns(_ledger.Runs);
        var economy = new Economy(_prices.Get, tuning);
        var strategies = economy.Strategies(war);
        if (_reader!.AtlasRead)
        {
            var phase = Planner.CastlePhase(war, _memory.CastlePhase);
            if (phase != _memory.CastlePhase) { _memory.CastlePhase = phase; Save(); }
        }
        if (war.Faction != "" && war.Faction != _memory.Faction)
        {
            _memory.Faction = war.Faction;
            _memory.Built = [];
        }
        if (_memory.Mine == null && war.OwnPower > 0) _memory.Mine = Troops.Usual(war);
        war.Mine = _memory.Mine ?? [];
        MeasureCommanders(war);
        var led = string.Join("/", war.CommanderPower.Select(x => x?.ToString("0") ?? "?"));
        if (!led.Contains('?') && _memory.CommanderLog.LastOrDefault()?.EndsWith(" " + led, StringComparison.Ordinal) != true)
        {
            _memory.CommanderLog.Add($"{DateTime.Now:MM-dd HH:mm} left {string.Join("/", war.CommanderTime.Select(x => x?.Left.TotalMinutes.ToString("0") ?? "0"))} min {led}");
            if (_memory.CommanderLog.Count > 200) _memory.CommanderLog.RemoveAt(0);
        }
        var hold = StrongholdView.From(war, _memory.Built);
        if (!hold.Built.SetEquals(_memory.Built)) { _memory.Built = [.. hold.Built]; Save(); }
        var planner = new Planner(economy, tuning, new(options.BurningFirst.Value, options.LowerEnemyPower.Value, options.Commanders.Value, options.Outward.Value, options.Work.Value != StrategySettings.Loot, options.Work.Value == StrategySettings.Outposts));
        var plan = planner.Build(war, Economy.Pick(strategies, options.Selected()), _memory.CastlePhase, hold);
        // Without the atlas the story looks unfinished and every step would be wrong.
        if (!_reader.AtlasRead)
            plan = plan with { Steps = [new("Open the atlas", "The plan is made from what it shows.", ["It takes a second or two to read"], [])], Split = [], Commanders = [], SendTo = [], NotForCommanders = [] };
        var notice = !war.AtlasOpen && !_reader.AtlasRead ? ""
            : !_reader.AtlasRead ? "Reading the atlas..."
            : !economy.HasPrices ? "No prices: the Ninja Price plugin has not downloaded this league yet." : "";
        if (Settings.Window.Probe.Value && Environment.TickCount64 >= _nextReport)
        {
            _nextReport = Environment.TickCount64 + 15_000;
            Save();
            File.WriteAllText(Path.Combine(ConfigDirectory, "plan.json"), JsonConvert.SerializeObject(new
            {
                Castles = war.Of(NodeKind.StoryCastle).Select(x => $"{x.Name} {x.At.X},{x.At.Y} {(x.Ready ? "open" : "closed")}{(x.Unsure ? " unsure" : "")}"), war.FightsSince, war.MaybeOpen, war.Settled, Nodes = war.Nodes.Count, Links = war.Links.Count, _reader.AtlasRead, Positions = _reader.Positions.Count, war.InHub, war.AtlasOpen, war.Supplies, war.HighWaystones, war.Signets,
                war.CommanderAlert, war.CommanderPower, war.Armies, war.Avatar, _reader.AvatarAt, _reader.PassMs,
                // Which locked maps the game lets a commander go to, and what they are next to.
                Opened = war.CanSend.Where(x => war.Nodes.TryGetValue(x, out var n) && !n.Unlocked).Select(x => $"{x} next to {string.Join(" ", war.Links.GetValueOrDefault(x, []).Select(Beside))}"),
                Closed = war.Trips.Where(x => x.Value.Owner == war.Selected).SelectMany(x => war.Links.GetValueOrDefault(x.Key, [])).Distinct()
                    .Where(x => !war.CanSend.Contains(x) && !war.Trips.ContainsKey(x) && war.Nodes.TryGetValue(x, out var n) && n is { Unlocked: false, Kind: NodeKind.Map }).Select(x => $"{x} content {war.Nodes[x].Content.Length}"), Required = war.RequiredPower.Select(x => $"{x.Key} {x.Value}"), Enemy = war.EnemyPower.Select(x => $"{x.Key} {x.Value}"), Siege = war.NeedSiege, war.Refused, CanSend = war.CanSend.Count, war.CommanderTime, war.CommanderStatus, war.Arrival, war.Selected, war.Mine, _memory.CommanderLosses, Gold = war.Gold, Trips = war.Trips.OrderBy(x => x.Value.Owner).Select(x => $"{Planner.CommanderNames[x.Value.Owner]} {x.Key} {x.Value.Time.Seconds / 60} min running {x.Value.Running} asks {x.Value.Power} seq {x.Value.Seq}"), Held = war.Castles.Select(x => $"{x.Name} {x.At.X},{x.At.Y} burning {war.BattlesAt(x).Count(b => b.Burning)} battles {war.BattlesAt(x).Length}"), war.Here, war.NowInSight, Done = war.DoneAt.Select(x => $"{x.Key} {x.Value:MM-dd HH:mm}"), Loot = war.Nodes.Values.Where(x => x.Loot).Select(x => x.At), war.CastlesHeld, war.OwnPower, Prices = _prices.Count, Notice = notice, hold.HoursWaiting, hold.Built, Fault = _fault, Lines = _marks?.Drawn.ToArray(), Plan = plan,
                Income = strategies.Select(x => $"{x.Name}: {x.PerHour:0.0} {x.Blocker}"),
            }, Formatting.Indented));
        }
        _view = new(war, plan, strategies, hold, _ledger.Runs, notice, _prices.ExaltsPerDivine);
    }

    /// <summary>
    /// A smaller army after finished maps shows what those maps cost. Troops the player has moved meanwhile show up in the reserve: then the
    /// look counts for nothing.
    /// </summary>
    private void MeasureCommanders(WarState war)
    {
        var own = war.OwnPower;
        for (var i = 0; i < 3; i++)
        {
            if (war.CommanderPower[i] is not { } now) continue;
            var lost = _lastLed[i] - now;
            if (lost is > 0 && war.FinishedAsk[i] > 0 && Math.Abs(own - _lastOwn) < 1)
                _memory.CommanderLosses.Add(Math.Round(lost.Value / war.FinishedAsk[i], 3));
            if (lost is null or not 0) war.FinishedAsk[i] = 0;
            _lastLed[i] = now;
        }
        _lastOwn = own;
    }

    private void LoadPrices(long now)
    {
        if (_loading is { IsCompleted: true })
        {
            if (_loading.IsCompletedSuccessfully && _loading.Result.Count > 0) _prices = _loading.Result;
            _loading = null;
        }
        var league = _reader!.War.League;
        if (now < _nextPrices || league == "" || _loading != null) return;
        _nextPrices = now + 5 * 60_000;
        // <hud>\config\<plugin> -> <hud>\Plugins\Temp\NinjaPricer
        var hud = Path.GetFullPath(Path.Combine(ConfigDirectory, "..", ".."));
        var folder = Path.Combine(hud, "Plugins", "Temp", "NinjaPricer", "poescoutdata", league);
        _loading = Task.Run(() => PriceBook.Load(folder));
    }

    /// <summary>Value of the backpack in Exalted Orbs.</summary>
    private double Loot()
    {
        // Asked every time: a kept delegate would go stale when Ninja Price is reloaded.
        var value = GameController.PluginBridge.GetMethod<Func<Entity, double>>("NinjaPrice.GetValue");
        if (value == null) return 0;
        var items = GameController.IngameState.ServerData.PlayerInventories?.FirstOrDefault()?.Inventory?.InventorySlotItems;
        return _loot = items?.Where(x => x.Item != null).Sum(x => value(x.Item)) ?? 0;
    }

    public override void Render()
    {
        try { DrawAll(); }
        finally { GameFocus.Keep(); }
    }

    private void DrawAll()
    {
        if (_view is not { } view || _reader == null || !GameController.InGame) return;
        using var english = new EnglishNumbers();
        var war = view.War;
        var ui = GameController.IngameState.IngameUi;

        if (war.AtlasOpen && war.Shown && ui.WorldMap?.AtlasPanel?.Camera?.Snapshot is { } camera)
        {
            var screen = GameController.Window.GetWindowRectangleTimeCache with { X = 0, Y = 0 };
            LookAround(war, view.Plan, camera.WorldToScreen, screen);
            if (Settings.Marks.Show.Value) _marks!.Draw(Graphics, _reader, view.Plan, camera.WorldToScreen, screen, Settings.Window.Show.Value);
        }

        if ((Hands.FirstOrDefault(x => x.Busy) ?? Hands.FirstOrDefault(x => x.HasNote)) is { } hand) _window!.Working(hand);
        // The window would catch the clicks meant for the game.
        if (Hands.Any(x => x.Busy)) return;

        if (war.AtlasOpen && Settings.Window.Button.Value && _button!.Draw())
        {
            _memory.ButtonAt = _button.Place is { } at ? [at.X, at.Y] : null;
            Save();
        }

        var inBattle = !war.InHub && !war.AtlasOpen && war.AreaId.StartsWith("Conquerors_", StringComparison.Ordinal);
        if (inBattle)
        {
            // In a castle there is nothing to remember, elsewhere only the warlord is missed easily.
            if (!Settings.Window.InBattles.Value || war.AreaId.StartsWith("Conquerors_Castle", StringComparison.Ordinal)) return;
            _window!.Draw(view, true);
            return;
        }
        if (!Settings.Window.Show.Value || !war.AtlasOpen && (!war.InHub || Settings.Window.AtlasOnly.Value)) return;
        _window!.Draw(view, false);
    }

    private long _nextLook;

    /// <summary>What the player has in sight: the battles at the castle in the middle of the screen come first, and a place on the screen needs no journey.</summary>
    private void LookAround(WarState war, Plan plan, Func<Vector3, Vector2> project, RectangleF screen)
    {
        // While the plugin moves the atlas from castle to castle, nobody is looking.
        if (Environment.TickCount64 < _nextLook || Hands.Any(x => x.Busy)) return;
        _nextLook = Environment.TickCount64 + 250;
        Vector2? Spot(Pt at) => _reader!.Positions.TryGetValue(at, out var world) && project(world) is var p && p != Vector2.Zero && screen.Contains(p.X, p.Y) ? p : null;
        war.NowInSight = plan.Steps.FirstOrDefault(x => !x.Done && x.Targets.Length > 0) is { } now && (Spot(now.Targets[0]) != null || now.Travel is { } stop && Spot(stop.At) != null);
        var middle = new Vector2(screen.Width / 2, screen.Height / 2);
        var here = war.Castles.Select(x => (x.At, Spot: Spot(x.At))).Where(x => x.Spot != null).OrderBy(x => Vector2.Distance(x.Spot!.Value, middle)).FirstOrDefault();
        // On the way over the atlas castles pass by at the edges: only one close to the middle counts.
        if (here.Spot is not { } spot || Math.Abs(spot.X - middle.X) > screen.Width * 0.3f || Math.Abs(spot.Y - middle.Y) > screen.Height * 0.3f || war.Here == here.At) return;
        war.Here = here.At;
        war.News = true;
    }

    public override void DrawSettings() => _menu.Draw(Settings);

    private void DrawStatus()
    {
        var war = _reader?.War;
        if (war == null) return;
        ImGui.TextUnformatted($"Atlas: {war.Nodes.Count} nodes, {war.Links.Count} linked, {(_reader!.AtlasRead ? "complete" : "incomplete")}");
        ImGui.TextUnformatted($"Enemy Power known for {war.EnemyPower.Count} nodes");
        ImGui.TextUnformatted($"Prices: {_prices.Count} items, downloaded {_prices.Updated:g}, 1 div = {_prices.ExaltsPerDivine:0} ex");
        ImGui.TextUnformatted($"Backpack: {_loot:0} ex. Runs measured: {_ledger.Runs.Count}");
        foreach (var item in Economy.WatchList)
            ImGui.TextUnformatted($"  {item}: {Economy.D(_prices.Get(item))}");
        if (_fault != "") ImGui.TextUnformatted("Fault: " + _fault);
        if (ImGui.Button("Forget enemy Power")) { war.EnemyPower.Clear(); Save(); }
        ImGui.SameLine();
        if (ImGui.Button("Forget measured runs")) { _ledger.Runs.Clear(); Save(); }
    }
}
