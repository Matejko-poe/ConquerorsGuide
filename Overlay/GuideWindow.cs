using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Numerics;
using ExileCore2.Shared.Nodes;

namespace ConquerorsGuide;

/// <summary>Everything the window shows, prepared by the plugin core.</summary>
public sealed record GuideView(WarState War, Plan Plan, List<StrategyInfo> Strategies, StrongholdView Hold, List<RunRecord> Runs, string Notice, double ExaltsPerDivine);

/// <summary>Cards with the few things to do now. The reasons are in the tooltips, every part folds away.</summary>
public sealed class GuideWindow(ConquerorsGuideSettings settings, TroopMover mover, CastleTravel travel)
{
    private static readonly Vector4 Good = new(0.45f, 0.93f, 0.55f, 1), Warn = new(1f, 0.78f, 0.35f, 1), Bad = new(1f, 0.45f, 0.4f, 1), Dim = new(0.6f, 0.63f, 0.69f, 1), Plain = new(0.92f, 0.93f, 0.95f, 1),
        Gold = new(0.93f, 0.76f, 0.44f, 1), Ground = new(0.045f, 0.052f, 0.07f, 1), Raised = new(0.095f, 0.108f, 0.14f, 1), Edge = new(0.24f, 0.26f, 0.32f, 1);

    private static readonly (ImGuiCol Part, Vector4 Color)[] Colours =
    [
        (ImGuiCol.WindowBg, Ground), (ImGuiCol.Border, Gold with { W = 0.35f }), (ImGuiCol.PopupBg, Raised), (ImGuiCol.Separator, Edge),
        (ImGuiCol.Button, new(0.17f, 0.19f, 0.24f, 1)), (ImGuiCol.ButtonHovered, new(0.26f, 0.29f, 0.36f, 1)), (ImGuiCol.ButtonActive, new(0.32f, 0.35f, 0.43f, 1)),
        (ImGuiCol.FrameBg, new(0.16f, 0.18f, 0.23f, 1)), (ImGuiCol.FrameBgHovered, new(0.21f, 0.24f, 0.3f, 1)), (ImGuiCol.FrameBgActive, new(0.26f, 0.29f, 0.36f, 1)), (ImGuiCol.CheckMark, Gold),
        (ImGuiCol.Header, Gold with { W = 0.2f }), (ImGuiCol.HeaderHovered, Gold with { W = 0.3f }), (ImGuiCol.HeaderActive, Gold with { W = 0.4f }),
        (ImGuiCol.ScrollbarBg, Ground), (ImGuiCol.ScrollbarGrab, Edge), (ImGuiCol.ResizeGrip, Gold with { W = 0.15f }), (ImGuiCol.ResizeGripHovered, Gold with { W = 0.5f }),
    ];

    private readonly HashSet<int> _open = [];
    private readonly HashSet<string> _steps = [];

    public void Draw(GuideView view, bool compact)
    {
        ImGui.SetNextWindowSize(new Vector2(480, 680), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowPos(new Vector2(30, 160), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowBgAlpha(settings.Window.Opacity.Value);
        foreach (var (part, color) in Colours) ImGui.PushStyleColor(part, color);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 9f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12, 10));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 5f);
        // Two windows, so that the small one in battles keeps its own place and size.
        var shown = compact ? ImGui.Begin("Conquerors Guide: battle", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoTitleBar)
            : ImGui.Begin("Conquerors Guide", ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoTitleBar);
        if (shown)
        {
            ImGui.PushFont(ImGui.GetFont(), ImGui.GetStyle().FontSizeBase * settings.Window.TextScale.Value);
            if (compact) Text(Warn, "Before leaving the last room: Beckon Warlord, if it is there.");
            else Full(view);
            ImGui.PopFont();
        }
        GameFocus.Over |= shown && ImGui.IsWindowHovered(ImGuiHoveredFlags.RootAndChildWindows | ImGuiHoveredFlags.AllowWhenBlockedByActiveItem | ImGuiHoveredFlags.AllowWhenBlockedByPopup);
        ImGui.End();
        ImGui.PopStyleVar(3);
        ImGui.PopStyleColor(Colours.Length);
    }

    /// <summary>What is being done with the mouse. The mouse goes through it.</summary>
    public void Working(Hand hand)
    {
        var view = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(view.Pos + new Vector2(view.Size.X / 2, 60), ImGuiCond.Always, new Vector2(0.5f, 0));
        if (ImGui.Begin("Conquerors Guide: troops", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoSavedSettings))
            Text(hand.Busy ? Warn : hand.Good ? Good : Bad, hand.Note);
        ImGui.End();
    }

    private void Full(GuideView view)
    {
        ImGui.PushTextWrapPos(0);
        Header(view);
        if (!settings.Window.Small.Value) OnAtlas();
        if (view.Notice != "") Text(Warn, view.Notice);
        Now(view);
        if (!settings.Window.Small.Value) Travel(view.War, view.Plan.Soon);
        Commanders(view);
        if (!settings.Window.Small.Value)
        {
            Keep(view);
            Runs(view);
        }
        ImGui.PopTextWrapPos();
    }

    // ---- parts ----

    private void Header(GuideView view)
    {
        var small = settings.Window.Small;
        Big(1.15f, Gold, "CONQUERORS GUIDE");
        var h = ImGui.GetFrameHeight();
        ImGui.SameLine();
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0, ImGui.GetContentRegionAvail().X - 2 * h - 4));
        if (ImGui.Button(small.Value ? "+###size" : "-###size", new Vector2(h, h))) small.Value = !small.Value;
        Tip(small.Value ? "Show everything" : "Only the next step and the commanders");
        ImGui.SameLine(0, 4);
        if (ImGui.Button("x###close", new Vector2(h, h))) settings.Window.Show.Value = false;
        Tip(settings.Window.Button.Value ? "Close. The Conquerors button on the atlas opens it again" : "Close. It opens again in the plugin settings: Window, Show window");
        if (small.Value) return;

        var choice = settings.Strategy.Choice;
        var s = view.Plan.Strategy;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##strategy", (settings.Strategy.Selected() == StrategyId.Auto ? $"Auto: {s.Name}" : choice.Value) + (s.PerHour is { } now ? $"   ~{now:0.#} div/h" : "")))
        {
            foreach (var (name, id) in StrategySettings.Choices)
            {
                var info = view.Strategies.FirstOrDefault(x => x.Id == id);
                if (ImGui.Selectable(name + (info?.PerHour is { } p ? $"   ~{p:0.#} div/h" : "") + (info is { Possible: false } ? $"   ({info.Blocker})" : ""), choice.Value == name))
                    choice.Value = name;
                if (info != null) Tip(string.Join("\n", new[] { info.Summary }.Concat(info.Breakdown).Append("Based on: " + info.Basis).Where(x => x != "")));
            }
            ImGui.EndCombo();
        }
    }

    /// <summary>What is drawn on the atlas, one switch each.</summary>
    private void OnAtlas()
    {
        var m = settings.Marks;
        Text(Dim, "Show on the atlas");
        Chip("Goals", Tint(m.Now.Value), m.ShowGoals, "Numbered castles and battles", true);
        Chip("Castle lines", Tint(m.Now.Value), m.ShowLines, "Lines from the middle of the screen to the castles to siege or to look at: move the atlas along them");
        for (var i = 0; i < 3; i++) Chip($"{i + 1} {Planner.CommanderNames[i]}", Tint(m.Commander(i)), m.ShowCommander(i), "Route, numbers and orders of this commander");
        Chip("Loot", Tint(m.Later.Value), m.ShowLoot, "Maps where loot of a commander waits");
        Chip("Buy", Tint(m.Side.Value), m.ShowUpkeep, "Outposts worth buying from, and the stronghold when recruits wait there");
        Chip("Keep", Bad, m.ShowAvoid, "Red x: maps too good for a commander");
        ImGui.Spacing();
    }

    /// <summary>The step to do now with everything it takes, then the ones after it. The numbers are those of the rings on the atlas.</summary>
    private void Now(GuideView view)
    {
        var war = view.War;
        var steps = view.Plan.Steps.Where(x => !x.Done).ToArray();
        var numbers = new string[steps.Length];
        for (int i = 0, n = 0; i < steps.Length; n += steps[i++].Targets.Length)
            numbers[i] = steps[i].Targets.Length switch { 0 => "", 1 => $"{n + 1}  ", var many => $"{n + 1}-{n + many}  " };
        if (view.Plan.Stage is { } stage) Card("stage", Gold, () =>
        {
            Text(Gold, stage.Title);
            var first = true;
            foreach (var c in war.Of(NodeKind.StoryCastle).OrderBy(x => x.AreaId, StringComparer.Ordinal))
            {
                Badge(first, $"{c.Name.Replace(" Castle", "")}: {(c.Ready ? "OPEN" : c.Unsure && war.FightsSince > 0 ? "closed?" : "closed")}", c.Ready ? Good : c.Unsure ? Warn : Dim);
                if (c.Unsure) Tip("Closed when it was last on the screen. A battle since then may have opened it");
                first = false;
            }
            if (!settings.Window.Small.Value) Text(Dim, stage.Detail);
        });
        Card("now", Good, () =>
        {
            if (steps.Length == 0) { Text(Dim, "Nothing to do right now."); return; }
            var step = steps[0];
            Text(Dim, "NOW");
            if (step.Targets.Length > 0 && settings.Marks.ShowGoals.Value) Right(Dim, war.AtlasOpen ? step.Travel != null && !war.NowInSight ? "travel there first" : "follow the arrow to 1" : "open the atlas for the way");
            Big(1.25f, Good, numbers[0] + step.Title);
            if (Fight(step) && war.Nodes[step.Targets[0]] is var n)
            {
                Tip(step.Why);
                Badge(true, war.EnemyPower.TryGetValue(n.At, out var enemy) ? $"Enemy {Economy.Num(enemy)}" : "Enemy ? hover it once", Plain);
                if (war.NeedSiege.Contains(n.At) || n.Kind == NodeKind.StoryCastle) Badge(false, "Siege engine", Warn);
                if (n.Burning) Badge(false, "Burning: Beckon likely", Bad);
            }
            else if (step.Why != "") Text(Dim, step.Why);
            if (step.Travel is { } castle && !war.NowInSight && GoldButton($"TRAVEL TO {castle.Name.ToUpperInvariant()}###travelnow", "Moves the atlas to this castle of your faction, the battle is next to it.\nMoves the mouse for you: let go of it until it is done. Esc stops it", war.AtlasOpen, true)) travel.Travel(castle);
            if (step.Travel is { } there && war.BattlesAt(there) is { Length: > 0 } battles) Text(Dim, $"Open there: {Count(battles)}");
            if (!settings.Window.Small.Value && !Fight(step)) Todo(step, Plain);
        });
        foreach (var u in view.Plan.Upkeep.Where(x => x.Urgent && !x.Hire && x.Title != "Buy troops"))
        {
            Text(Bad, "! " + u.Title);
            Tip(u.Detail);
        }
        if (steps.Length < 2 || !Section("NEXT STEPS", settings.Window.StepsOpen)) return;
        for (var i = 1; i < steps.Length; i++)
        {
            Text(Warn, numbers[i] + steps[i].Title);
            var hover = ImGui.IsItemHovered();
            if (!Fight(steps[i]))
            {
                if (ImGui.IsItemClicked() && !_steps.Remove(steps[i].Title)) _steps.Add(steps[i].Title);
                if (hover) Tip("Click for what to do there");
            }
            if (settings.Window.Small.Value) continue;
            if (steps[i].Why != "") Text(Dim, steps[i].Why);
            if (_steps.Contains(steps[i].Title) && !Fight(steps[i])) Todo(steps[i], Dim);
        }

        // Battles need no instructions.
        bool Fight(Step step) => !step.Look && step.Targets.Length > 0 && war.Nodes.TryGetValue(step.Targets[0], out var n) && n.Kind is NodeKind.Battle or NodeKind.StoryCastle;
        static void Todo(Step step, Vector4 color)
        {
            for (var i = 0; i < step.How.Length; i++) Text(color, step.How.Length > 1 ? $"{(char)('a' + i)}) {step.How[i]}" : step.How[i]);
        }
    }

    /// <summary>Castles of the faction as places to travel to, those with the most to do first.</summary>
    private void Travel(WarState war, Soon[] soon)
    {
        if (war.Faction == "" || !Section("TRAVEL TO YOUR CASTLES", settings.Window.TravelOpen)) return;
        const string hands = "Moves the mouse for you: let go of it until it is done. Esc stops it";
        ImGui.BeginDisabled(!war.AtlasOpen);
        if (ImGui.Button(war.Castles.Length == 0 ? "READ AND SCAN MY CASTLES###scan" : $"SCAN ALL {war.Castles.Length} CASTLES###scan", new Vector2(-1, 0))) travel.Scan();
        ImGui.EndDisabled();
        Tip($"Clicks each castle in the Faction Influence Panel and remembers the open battles around it, a few seconds for each.\nA scan that was stopped goes on where it ended.\n{hands}");
        if (war.Castles.Length == 0)
        {
            Text(Dim, "Castles of your faction are not known yet. Scan them, or open the Faction Influence Panel once: the button with the crossed swords on the left edge of the atlas.");
            return;
        }
        var later = soon.Where(x => war.CastleAt(x.Battle.At) != null).ToLookup(x => war.CastleAt(x.Battle.At)!);
        var all = war.Castles.Select(x => (Castle: x, Battles: war.BattlesAt(x))).Where(x => x.Battles.Length > 0 || later.Contains(x.Castle))
            .OrderByDescending(x => x.Battles.Count(b => b.Burning)).ThenBy(x => later[x.Castle].Select(l => l.Maps).DefaultIfEmpty(99).Min()).ThenByDescending(x => x.Battles.Length).ThenBy(x => x.Castle.Name, StringComparer.Ordinal).ToArray();
        Text(Dim, all.Length == 0 ? "No open battle is known around them: scan them" : $"Open around {all.Length} of them: {Count([.. all.SelectMany(x => x.Battles)])}");
        if (war.Castles.Sum(war.DoneBy) is > 0 and var won) Text(Dim, $"Won by you: {won}");
        foreach (var (castle, battles) in all.Take(_allCastles ? all.Length : ShownCastles))
        {
            ImGui.BeginDisabled(!war.AtlasOpen);
            if (ImGui.SmallButton($"TRAVEL###to{castle.Name}")) travel.Travel(castle);
            ImGui.EndDisabled();
            Tip(war.AtlasOpen ? $"Moves the atlas to {castle.Name}. {hands}" : "Open the atlas first");
            ImGui.SameLine();
            Text(Plain, castle.Name);
            Tip(string.Join("\n", battles.OrderByDescending(x => x.Burning).Select(x => x.Name + (x.Burning ? "  (burning swords)" : "")))
                + string.Concat(later[castle].Select(x => $"\n{x.Battle.Name}  (burning swords, after {(x.Maps == 1 ? "1 map" : $"{x.Maps} maps")})"))
                + (war.DoneBy(castle) is > 0 and var done ? $"\nWon by you: {done}" : "") + (war.SeenAt.TryGetValue(castle.At, out var seen) ? $"\nScanned {seen:MM-dd HH:mm}" : ""));
            var burning = battles.Count(x => x.Burning);
            Right(burning > 0 ? Bad : Dim, burning > 0 ? $"{burning} burning of {battles.Length}" : later[castle].Any() ? later[castle].Min(x => x.Maps) is 1 ? "burning in 1 map" : $"burning in {later[castle].Min(x => x.Maps)} maps" : Count(battles));
        }
        if (all.Length > ShownCastles && ImGui.SmallButton(_allCastles ? "Show fewer###castles" : $"Show {all.Length - ShownCastles} more###castles")) _allCastles = !_allCastles;
    }

    private static string Count(AtlasNode[] battles) =>
        (battles.Length == 1 ? "1 battle" : $"{battles.Length} battles") + (battles.Count(x => x.Burning) is > 0 and var burning ? $", {burning} burning" : "");

    private const int ShownCastles = 5;
    private bool _allCastles;

    /// <summary>The button of something the plugin does with the mouse. It blinks when that is the next thing to do.</summary>
    private static bool GoldButton(string label, string tip, bool enabled = true, bool blink = false)
    {
        // Once a second, between a dark and a bright gold.
        var light = blink && enabled ? 0.5f + 0.5f * MathF.Sin(Environment.TickCount64 % 1000 / 1000f * MathF.Tau) : 0;
        ImGui.PushStyleColor(ImGuiCol.Button, blink && enabled ? Vector4.Lerp(Gold with { W = 0.45f }, new Vector4(1, 0.93f, 0.6f, 1), light) : Gold with { W = 0.85f });
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Gold);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, Gold with { W = 0.7f });
        ImGui.PushStyleColor(ImGuiCol.Text, Ground);
        ImGui.BeginDisabled(!enabled);
        var pressed = ImGui.Button(label, new Vector2(-1, ImGui.GetFrameHeight() * 1.25f));
        ImGui.EndDisabled();
        ImGui.PopStyleColor(4);
        Tip(enabled ? tip : "Open the atlas first");
        return pressed;
    }

    private void Commanders(GuideView view)
    {
        var war = view.War;
        if (view.Plan.Commanders.Length == 0 || !Section("COMMANDERS", settings.Window.CommandersOpen)) return;
        var moves = Troops.Moves(view.Plan.Commanders, war.Mine, war.Armies);
        if (moves.Length > 0)
        {
            if (GoldButton($"HAND OUT SPARE TROOPS ({moves.Length})###handout", "Moves the mouse for you: let go of it until it is done. Esc stops it.\n" + string.Join("\n", moves.Select(x =>
                $"{x.Commander + 1} {Planner.CommanderNames[x.Commander]}: {(x.Join ? $"join the stacks of {x.Name}" : $"+{x.Count} {x.Name}")}")))) mover.Start(moves);
        }
        Work();
        for (var i = 0; i < view.Plan.Commanders.Length; i++) Commander(view, i);
        if (settings.Window.Small.Value) return;

        var outward = settings.Strategy.Outward.Value;
        if (!view.Plan.Scouting && ImGui.Checkbox("Lead them away from the centre", ref outward)) settings.Strategy.Outward.Value = outward;
        if (view.Plan.Scouting && war.Compass != null)
        {
            if (ImGui.SmallButton("Share out the directions anew")) war.Compass = null;
            Tip("Every commander gets a third of the atlas, from where they stand now");
        }
        var loot = war.Nodes.Values.Where(x => x.Loot).Select(x => x.Name).ToArray();
        if (loot.Length > 0 && !view.Plan.Scouting) Text(Good, $"Loot waits: {string.Join(", ", loot)}");
        if (view.Plan.Upkeep.Any(x => x.Title == "Buy troops"))
        {
            Text(Warn, "More troops are worth buying: follow the BUY arrows");
            Tip(view.Plan.BuyAdvice);
        }
    }

    /// <summary>What all three work on: three buttons side by side, the one in use is filled.</summary>
    private void Work()
    {
        var work = settings.Strategy.Work;
        var passive = settings.Strategy.Selected() == StrategyId.Commanders;
        var now = passive && work.Value == StrategySettings.Battles ? StrategySettings.Loot : work.Value;
        Text(Dim, "They work on");
        var width = (ImGui.GetContentRegionAvail().X - 2 * 6) / 3;
        One(StrategySettings.Battles, "BATTLES", "They open the way to battles and castles you cannot reach yet, each on a side of the atlas of their own");
        ImGui.SameLine(0, 6);
        One(StrategySettings.Outposts, "OUTPOSTS", "They open the way to the nearest Recruitment Outposts. Buy troops there and hand them out: more Power, more maps");
        ImGui.SameLine(0, 6);
        One(StrategySettings.Loot, "LOOT", "The nearest maps, for their loot");

        void One(string value, string label, string tip)
        {
            var on = now == value;
            ImGui.PushStyleColor(ImGuiCol.Button, on ? Gold with { W = 0.85f } : Raised);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, on ? Gold : Edge);
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, Gold with { W = 0.7f });
            ImGui.PushStyleColor(ImGuiCol.Text, on ? Ground : Plain);
            if (ImGui.Button($"{label}###work{value}", new Vector2(width, 0))) work.Value = value;
            ImGui.PopStyleColor(4);
            Tip(passive && value == StrategySettings.Battles ? "The strategy Commanders (passive) is for loot: choose another one first" : tip);
        }
    }

    /// <summary>One commander: what they do, when they are done, and the one thing to change in their queue. A click shows the maps.</summary>
    private void Commander(GuideView view, int i)
    {
        var (war, c) = (view.War, view.Plan.Commanders[i]);
        var color = Tint(settings.Marks.Commander(i));
        var trips = war.Trips.Where(x => x.Value.Owner == i).OrderByDescending(x => x.Value.Running).ToArray();
        var route = view.Plan.Routes.FirstOrDefault(x => x.Commander == i);
        var (doing, tone, part) = Doing(war, i, trips);
        Card($"commander{i}", color, () =>
        {
            Big(1.12f, color, $"{i + 1}  {c.Name}");
            Right(Plain, c.Has is { } has ? $"{Economy.Num(has)} Power" : "Power unknown");
            Text(tone, doing);
            if (trips.Length > 0) Right(Dim, $"{Planner.Maps(trips.Length)}, done {End(trips, route):HH:mm}");
            if (part is { } p) Bar(color, p);

            if (route is { Side.Length: > 0 }) Text(color, $"Scouts the atlas: {route.Side}");
            if (route is { Goal.Length: > 0, Outposts: > 0 })
            {
                var troops = route.Goal.Split(", ");
                Text(Good, $"Opens {(route.Outposts == 1 ? "an outpost" : $"{route.Outposts} outposts")}: {string.Join(", ", troops.Take(2))}{(troops.Length > 2 ? $"  +{troops.Length - 2}" : "")}");
                Tip("Troops to buy there:\n" + string.Join("\n", troops));
            }
            else if (route is { Goal.Length: > 0 }) Text(Good, $"Opens the way to {route.Goal}");
            else if (view.Plan.Scouting && route is { Plan.Length: 0 } && trips.Length == 0 && war.Avatar[i] != null) Text(Dim, c.Maps < 1 ? "Too little Power for a map" : "Nothing to scout from here: leave them be");
            if (war.CommanderAlert[i]) Text(Bad, "Asks for you: click the portrait");
            if (c.Has != null) Text(c.Maps < 5 ? Warn : Dim, $"Power for {Planner.Maps(c.Maps)}, {(route?.Plan.Length ?? 0) + trips.Count(x => x.Value.Running)} planned");
            Tip("Every map costs about the Power it asks for. More troops make the route longer: buy at an outpost, then hand them out.");
            if (c.Short > 0) Text(Bad, $"{Economy.Num(c.Short)} Power short for this queue");
            if (war.Unread(i)) Text(Warn, "Click the portrait once to read all their maps");
            else if (war.CommandersSeen && war.CommanderTime[i] == null && war.Avatar[i] == null) Text(Warn, "Click the portrait once: the route starts where they stand");
            else if (route is { Plan.Length: > 0 }) Order(war, route);
            var unknown = Enumerable.Range(0, 3).Where(x => x != i && war.Unread(x)).Select(x => Planner.CommanderNames[x]).ToArray();
            if (unknown.Length > 0 && route is { Add.Length: > 0 }) Text(Bad, $"First click {string.Join(" and ", unknown)}: their maps are not known, some of these may be taken");
            if (_open.Contains(i)) Maps(war, trips, route, i);
        }, () => { if (!_open.Remove(i)) _open.Add(i); });

        string Named(Pt at) => $"#{Array.IndexOf(route!.Plan, at) + 1} {(war.Nodes.TryGetValue(at, out var n) ? n.Name : "?")}";
        string Way(IEnumerable<Pt> path) => string.Join(" > ", path.Select(Named));

        void Order(WarState _, CommanderRoute r)
        {
            if (r.Out.Length > 0)
            {
                Text(Bad, $"Take out: {string.Join(", ", r.Out.Select(Named))}");
                Text(Warn, $"Then add: {Way(r.Add)}{(r.Saves >= 1 ? $"  (saves {r.Saves:0} min)" : "")}");
            }
            else if (r.Add.Length > 0)
            {
                var now = r.Add.TakeWhile(x => !r.Later.Contains(x)).ToArray();
                if (now.Length > 0) Text(Warn, $"Add next: {Way(now.Take(3))}{(now.Length > 3 ? $"  +{now.Length - 3}" : "")}");
                if (now.Length > 0 && Leg(r, now[0]) is > Planner.Far and var walk) Text(Dim, $"Nothing left nearby: a new area, {walk:0} min on foot");
                if (now.Length == 0) Text(Dim, war.Selected == i ? "Nothing to add yet: the game opens no map nearby" : "Click the portrait to see what can be added");
                Tip("One Waystone each, in this order:\n" + string.Join("\n", r.Add.Select(x => Named(x) + (r.Later.Contains(x) ? "  (later, not open yet)" : ""))));
                if (now.Length > 0)
                {
                    if (ImGui.SmallButton($"Ignore {Named(now[0])}###ignore")) war.Refused.Add(now[0]);
                    Tip("The game does not take a map there, or you do not want to: the route is made without it");
                }
                if (war.Refused.Count > 0)
                {
                    if (now.Length > 0) ImGui.SameLine();
                    if (ImGui.SmallButton($"Bring back {war.Refused.Count}###restore")) war.Refused.Clear();
                    Tip("Ignored: " + string.Join(", ", war.Refused.Select(x => war.Nodes.TryGetValue(x, out var n) ? n.Name : "?")));
                }
            }
            else if (r.Actual is { Length: > 1 }) Text(Good, "The order is good");
        }

        static double Leg(CommanderRoute r, Pt to) => Array.IndexOf(r.Plan, to) is > 0 and var k ? r.Plan[k - 1].Distance(to) : r.Start.Distance(to);

        void Maps(WarState state, KeyValuePair<Pt, Trip>[] queue, CommanderRoute? r, int who)
        {
            ImGui.Separator();
            foreach (var (at, trip) in queue)
            {
                Text(trip.Running ? Plain : Dim, state.Nodes.TryGetValue(at, out var n) ? n.Name : "?");
                Right(Dim, trip.Running ? trip.Time.Left > TimeSpan.Zero ? $"{Span(trip.Time.Left)} left" : "should be done" : trip.Power > 0 ? $"{Economy.Num(trip.Power)} Power" : "");
            }
            if (state.Armies[who] is { } stands)
            {
                var free = Troops.Free(stands);
                Text(Dim, free == 0 ? "All 8 army places taken" : $"{free} of 8 army places free");
            }
            if (r is not { Plan.Length: > 0 }) return;
            if (ImGui.SmallButton("New plan")) state.Ahead[who].Clear();
        }
    }

    /// <summary>What a commander is doing, and which part of the present map is done.</summary>
    private static (string Text, Vector4 Color, float? Part) Doing(WarState war, int i, KeyValuePair<Pt, Trip>[] trips)
    {
        if (!war.CommandersSeen) return ("Open the atlas to see", Dim, null);
        if (war.CommanderTime[i] is not { } time) return ("NO ORDERS", Bad, null);
        if (war.CommanderStatus[i].StartsWith("Paused", StringComparison.Ordinal)) return (war.CommanderStatus[i], Bad, null);
        if (time.Left == TimeSpan.Zero) return ("Should be back", Good, null);
        var fights = war.CommanderStatus[i].StartsWith("Running", StringComparison.Ordinal);
        var run = trips.Where(x => x.Value.Running).Select(x => (KeyValuePair<Pt, Trip>?)x).FirstOrDefault();
        var name = run is { } r && war.Nodes.TryGetValue(r.Key, out var n) ? n.Name : "";
        var left = run?.Value.Time.Left.TotalMinutes ?? 0;
        if (!fights && war.Arrival[i] is { } walk && walk.Left > TimeSpan.Zero) return ($"Walking{(name == "" ? "" : " to " + name)}, {Span(walk.Left)}", Plain, null);
        if (!fights && left > Routes.ClearMinutes + 1) return ($"Walking to {name}, {Span(TimeSpan.FromMinutes(left - Routes.ClearMinutes))}", Plain, null);
        if (left > 0) return ($"{name}, {Span(run!.Value.Value.Time.Left)} left", Plain, (float)Math.Clamp(1 - left / Routes.ClearMinutes, 0, 1));
        return (war.CommanderStatus[i] == "" ? "Busy" : war.CommanderStatus[i], Plain, null);
    }

    /// <summary>Each next map takes the fight and the walk from the one before.</summary>
    private static DateTime End(KeyValuePair<Pt, Trip>[] trips, CommanderRoute? route)
    {
        if (trips.Length <= 1 || route == null) return DateTime.Now + TimeSpan.FromSeconds(trips.Sum(x => x.Value.Time.Left.TotalSeconds));
        var first = trips.Where(x => x.Value.Running).Select(x => x.Value.Time.Left.TotalMinutes).DefaultIfEmpty(0).First();
        return DateTime.Now.AddMinutes(first + route.Order.Length * Routes.ClearMinutes + Routes.Length(route.Start, route.Order));
    }

    /// <summary>The kinds the player fights with, to be ticked: they are never offered to a commander.</summary>
    private void Keep(GuideView view)
    {
        if (view.Plan.Troops is not { } split || !Section("TROOPS I KEEP", settings.Window.KeepOpen)) return;
        Text(Dim, $"{Economy.Num(split.KeptPower)} Power stays, for {(split.Battles > 99 ? "over 99" : split.Battles.ToString("0"))} battles");
        foreach (var kind in view.War.Army.Concat(view.War.Reserve).GroupBy(x => x.Id).OrderByDescending(x => x.Sum(s => s.Power)))
        {
            var mine = view.War.Mine.Contains(kind.Key);
            if (ImGui.Checkbox($"{Planner.RankName(kind.First().Rank)}{kind.First().Name}###{kind.Key}", ref mine))
                if (mine) view.War.Mine.Add(kind.Key);
                else view.War.Mine.Remove(kind.Key);
            Right(Dim, $"{split.Kept.Where(x => x.Id == kind.Key).Sum(x => x.Count)} of {kind.Sum(x => x.Count)}");
        }
    }

    private void Runs(GuideView view)
    {
        if (view.Runs.Count == 0 || !Section("MY RUNS", settings.Window.RunsOpen)) return;
        foreach (var g in view.Runs.TakeLast(100).GroupBy(x => x.Kind))
        {
            Text(Gold, $"{g.Key} x{g.Count()}");
            Right(Plain, $"{g.Average(x => x.Minutes):0.0} min{(view.ExaltsPerDivine > 0 ? $", {g.Average(x => x.LootEx) / view.ExaltsPerDivine:0.00} div loot" : "")}");
            Text(Dim, $"{g.Average(x => x.Supplies):+#,0;-#,0} Supplies   {g.Average(x => x.Gold):+#,0;-#,0} Gold   {-g.Average(x => x.PowerLost):+#,0;-#,0} Power");
        }
    }

    // ---- pieces ----

    private static string Span(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00} min" : $"{Math.Ceiling(t.TotalMinutes):0} min";
    private static Vector4 Tint(Color c) => new(c.R / 255f, c.G / 255f, c.B / 255f, 1);
    private static uint Paint(Vector4 c, float alpha = 1) => ImGui.ColorConvertFloat4ToU32(c with { W = c.W * alpha });

    /// <summary>A raised box with a coloured edge on the left. With a click it lights up under the mouse.</summary>
    private static void Card(string id, Vector4 edge, Action body, Action? click = null)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Raised);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 6f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(13, 8));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, ImGui.GetStyle().ItemSpacing with { Y = 3 });
        ImGui.BeginChild(id, new Vector2(0, 0), ImGuiChildFlags.AutoResizeY | ImGuiChildFlags.AlwaysUseWindowPadding, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        ImGui.PushTextWrapPos(0);
        body();
        ImGui.PopTextWrapPos();
        var hover = click != null && ImGui.IsWindowHovered();
        // Buttons inside the card keep their own clicks.
        if (hover && !ImGui.IsAnyItemHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) click!();
        ImGui.EndChild();
        ImGui.PopStyleVar(3);
        ImGui.PopStyleColor();
        var (a, b) = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(a, new Vector2(a.X + 4, b.Y), Paint(edge), 6f, ImDrawFlags.RoundLeft);
        if (hover) draw.AddRect(a, b, Paint(edge, 0.5f), 6f);
    }

    /// <summary>The title of a part. A click folds it, and it stays folded.</summary>
    private static bool Section(string title, ToggleNode open)
    {
        ImGui.Spacing();
        var (at, width, h) = (ImGui.GetCursorScreenPos(), Math.Max(1, ImGui.GetContentRegionAvail().X), ImGui.GetFontSize() + 6);
        if (ImGui.InvisibleButton(title, new Vector2(width, h))) open.Value = !open.Value;
        var (draw, color, c) = (ImGui.GetWindowDrawList(), Paint(Gold, ImGui.IsItemHovered() ? 1f : 0.8f), at + new Vector2(5, h / 2));
        if (open.Value) draw.AddTriangleFilled(c + new Vector2(-4, -2), c + new Vector2(4, -2), c + new Vector2(0, 4), color);
        else draw.AddTriangleFilled(c + new Vector2(-2, -4), c + new Vector2(4, 0), c + new Vector2(-2, 4), color);
        var text = title.Split("###")[0];
        draw.AddText(at + new Vector2(16, 3), color, text);
        var line = 24 + ImGui.CalcTextSize(text).X;
        if (line < width) draw.AddLine(at + new Vector2(line, h / 2), at + new Vector2(width, h / 2), Paint(Gold, 0.22f));
        return open.Value;
    }

    /// <summary>A switch in the shape of a pill: filled is on.</summary>
    private static void Chip(string label, Vector4 color, ToggleNode on, string tip, bool first = false)
    {
        var size = ImGui.CalcTextSize(label) + new Vector2(20, 7);
        Flow(size.X, first);
        var at = ImGui.GetCursorScreenPos();
        if (ImGui.InvisibleButton("chip " + label, size)) on.Value = !on.Value;
        var (draw, hover) = (ImGui.GetWindowDrawList(), ImGui.IsItemHovered());
        draw.AddRectFilled(at, at + size, on.Value ? Paint(color, hover ? 0.42f : 0.3f) : Paint(Raised), size.Y / 2);
        draw.AddRect(at, at + size, on.Value ? Paint(color, 0.95f) : Paint(hover ? Dim : Edge), size.Y / 2);
        draw.AddText(at + new Vector2(10, 3.5f), Paint(on.Value ? Plain : Dim, on.Value ? 1 : 0.75f), label);
        Tip($"{tip}\nNow {(on.Value ? "shown" : "hidden")}, click to {(on.Value ? "hide" : "show")}");
    }

    private static void Badge(bool first, string text, Vector4 color)
    {
        var size = ImGui.CalcTextSize(text) + new Vector2(14, 5);
        Flow(size.X, first);
        var at = ImGui.GetCursorScreenPos();
        ImGui.Dummy(size);
        ImGui.GetWindowDrawList().AddRectFilled(at, at + size, Paint(color, 0.14f), 4f);
        ImGui.GetWindowDrawList().AddText(at + new Vector2(7, 2.5f), Paint(color), text);
    }

    /// <summary>Goes on in the same line while there is room.</summary>
    private static void Flow(float width, bool first)
    {
        if (first) return;
        var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        if (ImGui.GetItemRectMax().X + 6 + width <= right) ImGui.SameLine(0, 6);
    }

    private static void Bar(Vector4 color, float part)
    {
        var (at, width) = (ImGui.GetCursorScreenPos(), ImGui.GetContentRegionAvail().X);
        ImGui.Dummy(new Vector2(width, 5));
        ImGui.GetWindowDrawList().AddRectFilled(at, at + new Vector2(width, 5), Paint(Edge), 2.5f);
        ImGui.GetWindowDrawList().AddRectFilled(at, at + new Vector2(Math.Max(5, width * part), 5), Paint(color), 2.5f);
    }

    private static void Text(Vector4 color, string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.TextUnformatted(text);
        ImGui.PopStyleColor();
    }

    private static void Big(float scale, Vector4 color, string text)
    {
        ImGui.PushFont(ImGui.GetFont(), ImGui.GetStyle().FontSizeBase * scale);
        Text(color, text);
        ImGui.PopFont();
    }

    /// <summary>At the right end of the line before, or in a line of its own when it does not fit there.</summary>
    private static void Right(Vector4 color, string text)
    {
        var width = ImGui.CalcTextSize(text).X;
        ImGui.SameLine();
        var room = ImGui.GetContentRegionAvail().X - width;
        if (room >= 0) ImGui.SetCursorPosX(ImGui.GetCursorPosX() + room);
        else ImGui.NewLine();
        ImGui.PushTextWrapPos(-1);
        Text(color, text);
        ImGui.PopTextWrapPos();
    }

    private static void Tip(string text)
    {
        if (text == "" || !ImGui.IsItemHovered()) return;
        ImGui.BeginTooltip();
        ImGui.PushTextWrapPos(ImGui.GetFontSize() * 28);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.EndTooltip();
    }
}
