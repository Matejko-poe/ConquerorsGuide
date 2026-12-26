using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using ExileCore2;
using ExileCore2.PoEMemory;
using ExileCore2.PoEMemory.Components;
using ExileCore2.PoEMemory.Elements.AtlasElements;
using ExileCore2.PoEMemory.FilesInMemory.Conquerors;
using ExileCore2.PoEMemory.MemoryObjects;
using ExileCore2.PoEMemory.MemoryObjects.Conquerors;
using WorldMapElement = ExileCore2.PoEMemory.Elements.WorldMapElement;

namespace ConquerorsGuide;

/// <summary>Reads the game into a <see cref="WarState"/>. The atlas is read in slices, so that no frame carries thousands of nodes.</summary>
public sealed partial class GameReader(GameController game)
{
    // Milliseconds a frame may spend on nodes: more until the atlas is known, then only to notice changes.
    private const double FirstPass = 4, Refresh = 0.8, Watching = 1.6;
    private int _cursor;
    private long _nextTroops, _nextItems, _nextLinks, _nextHover;
    private bool _quick, _down, _clicked;
    // The game needs a moment to draw the queue of a commander that has just been selected.
    private const long Settle = 500;
    private long _selectedAt, _passAt;
    private readonly Dictionary<Pt, Element> _slots = [];
    private readonly double[] _armyPower = new double[3];
    private readonly Dictionary<Pt, (Countdown Time, int Power)> _drawn = [];

    public WarState War { get; } = new();
    /// <summary>Where each node lies on the atlas: the camera turns this into a screen position every frame.</summary>
    public Dictionary<Pt, Vector3> Positions { get; } = [];
    /// <summary>Where the selected commander stands on the screen; null when nobody is selected.</summary>
    public Vector2? AvatarAt { get; private set; }
    /// <summary>The lower edge of the square the game draws over a map for a Waystone; null when there is none.</summary>
    public Vector2? SlotFoot(Pt at, Vector2 node) =>
        _slots.TryGetValue(at, out var slot) && slot.IsVisible && slot.GetClientRectCache is { Width: > 0 } r && r.Bottom < node.Y && Vector2.Distance(new(r.Center.X, r.Bottom), node) < 250 ? new(r.Center.X, r.Bottom) : null;
    /// <summary>How long the last look at the whole atlas took.</summary>
    public long PassMs { get; private set; }
    /// <summary>Every node has been read at least once since the plugin started.</summary>
    public bool AtlasRead { get; private set; }
    /// <summary>Looks at the whole atlas since it was opened, and the nodes the game holds now.</summary>
    public int Passes => _passes;
    public int Count { get; private set; }
    /// <summary>When the castles of the faction were read last, 0 for not since the start.</summary>
    public long CastlesReadAt { get; private set; }
    private readonly InfluencePanel _influence = new(game);

    public bool Tick(long now)
    {
        var area = game.Area.CurrentArea;
        War.AreaId = area?.Area?.Id ?? "";
        War.AreaName = area?.Name ?? "";
        War.InHub = area is { IsHideout: true } or { IsTown: true } || War.AreaId.Contains("Hideout") || War.AreaId.Contains("Town");
        if (!War.InHub && War.AreaId != "" && area!.Hash != _area)
        {
            _area = area.Hash; // not again through another portal to the same place
            War.Entered(War.AreaId);
        }
        var map = game.IngameState.IngameUi.WorldMap;
        War.AtlasOpen = map is { IsVisible: true } && map.AtlasPanel is { IsVisible: true };

        var changed = false;
        if (now >= _nextTroops) { _nextTroops = now + 1000; ReadTroops(); changed = true; }
        if (War.InHub && now >= _nextItems) { _nextItems = now + 5000; ReadItems(); }
        if (!War.AtlasOpen)
        {
            (War.Selected, War.SelectedSure, _clicked, AvatarAt) = (-1, false, false, null);
            (_openedAt, _passes, War.Settled, War.Shown) = (0, 0, false, false);
            War.Rest();
            return changed;
        }
        if (_openedAt == 0) _openedAt = now;
        War.Shown = _passes >= 1 && now - _openedAt > 700;
        War.Settled = _passes >= 2 && now - _openedAt > 6000;
        ReadClick(map!);
        AvatarAt = War.Selected >= 0 && Environment.TickCount64 - _selectedAt > Settle && Label(map.AtlasPanel)?.GetClientRectCache is { Width: > 0 } r ? new(r.Center.X, r.Y + r.Height * 0.6f) : null;

        if (now >= _nextLinks) { _nextLinks = now + 10000; ReadLinks(map.AtlasPanel); }
        ReadNodes(map.AtlasPanel);
        if (now >= _nextHover)
        {
            _nextHover = now + 200;
            ReadPopup(map, 20);
            ReadPopup(map, 21);
            ReadCommanders(map);
        }
        return changed;
    }

    private bool _named;
    private uint _area;
    private long _openedAt;
    private int _passes;

    private void ReadTroops()
    {
        var server = game.IngameState.ServerData;
        War.League = server.League ?? "";
        War.Gold = server.Gold;
        var state = server.Conquerors;
        if (state == null) return;
        var faction = state.Faction?.Id ?? "";
        if (faction != War.Faction) War.Buildings = [];
        War.Faction = faction;
        if (!_named && game.Files.ConquerorsCommanders?.EntriesList is { Count: >= 3 } leaders && leaders.Take(3).All(x => x.Name is { Length: > 0 }))
        {
            Planner.CommanderNames = [.. leaders.Take(3).Select(x => x.Name)];
            _named = true;
        }
        War.Supplies = state.Supplies;
        War.Army = Squads(state.Army);
        War.Reserve = Squads(state.Reserves);
        War.Waiting = Squads(state.WaitingRecruits);
        var influence = game.IngameState.IngameUi.ConquerorsFactionInfluencePanel;
        if (influence?.CastlesControlled is { Length: > 0 } castles)
        {
            War.CastlesHeld = castles;
            War.RarityBonus = influence.RarityBonus ?? "";
        }
        if (War.Faction != "" && _influence.Read(War) is { } held)
        {
            CastlesReadAt = Environment.TickCount64;
            if (War.HeldOf != War.Faction || !War.Held.SequenceEqual(held)) War.News = true;
            (War.Held, War.HeldOf) = (held, War.Faction);
        }

        if (War.Faction != "" && War.Buildings.Count == 0)
            War.Buildings = [.. game.Files.ConquerorsCastleUpgrades.EntriesList.Where(x => x.Faction?.Id == War.Faction)
                .Select(x => new Building(x.Id, x.Name, x.GoldCost, x.TroopType == null ? 0 : x.Production, x.TroopType?.Id, x.PreviousUpgrade?.Id))];
        if (War.TroopPower.Count == 0)
            foreach (var t in game.Files.ConquerorsTroopTypes.EntriesList)
                War.TroopPower.TryAdd(t.Id, t.Power);
    }

    private static List<Squad> Squads(IEnumerable<ConquerorsTroops>? troops) => troops == null ? [] :
        [.. troops.Where(x => x is { Count: > 0, Type.Id.Length: > 0 }).Select(x => new Squad(x.Type.Id, x.Type.Name, x.Type.Power, Rank(x.Type), Shoots(x.Type), x.Count))];

    // Patch notes: Veterans have 50% more Power, Elites twice the Power.
    private static double Rank(ConquerorsTroopType type) =>
        type.Veterancy?.Id switch { "Elite" => 2, "Veteran" => 1.5, _ => 1 };

    // The Longbowman shoots, but the game tags it Melee.
    private static bool Shoots(ConquerorsTroopType type) => type.Id.Contains("Archer") || type.Tags?.Any(x => x?.Id == "Ranged") == true;

    private void ReadItems()
    {
        var waystones = new int[War.Waystones.Length];
        var signets = new int[3];
        foreach (var holder in game.IngameState.ServerData.PlayerInventories ?? [])
            foreach (var slot in holder?.Inventory?.InventorySlotItems ?? [])
            {
                var path = slot.Item?.Path;
                if (string.IsNullOrEmpty(path)) continue;
                if (WaystonePath().Match(path) is { Success: true } m)
                    waystones[Math.Clamp(int.Parse(m.Groups[1].Value), 0, waystones.Length - 1)]++;
                else if (Array.IndexOf(Economy.Signets, game.Files.BaseItemTypes.Translate(path)?.BaseName) is >= 0 and var i)
                    signets[i] += Math.Max(1, slot.Item!.GetComponent<Stack>()?.Size ?? 1);
            }
        War.Waystones = waystones;
        War.Signets = signets;
    }

    [GeneratedRegex(@"MapKeyTier(\d+)")]
    private static partial Regex WaystonePath();

    private void ReadLinks(AtlasPanel atlas)
    {
        var points = atlas.Points;
        if (points == null || points.Count == 0) return;
        var links = new Dictionary<Pt, HashSet<Pt>>();
        foreach (var set in points)
        {
            var from = new Pt(set.Source.X, set.Source.Y);
            foreach (var target in set.Targets)
            {
                if (target is { X: 0, Y: 0 }) continue; // unused slots
                var to = new Pt(target.X, target.Y);
                Join(from, to);
                Join(to, from);
            }
        }
        // The game knows only the links around the screen: those seen before stay.
        foreach (var (at, near) in War.Links)
            if (!links.TryGetValue(at, out var set)) links[at] = near;
            else set.UnionWith(near);
        War.Links = links;

        void Join(Pt a, Pt b)
        {
            if (!links.TryGetValue(a, out var set)) links[a] = set = [];
            set.Add(b);
        }
    }

    private void ReadNodes(AtlasPanel atlas)
    {
        var all = atlas.Descriptions;
        if (all == null || all.Count == 0) return;
        Count = all.Count;
        var clock = Stopwatch.StartNew();
        for (var i = 0; i < all.Count && clock.Elapsed.TotalMilliseconds < (!AtlasRead || _quick ? FirstPass : War.Selected >= 0 ? Watching : Refresh); i++)
        {
            if (_cursor >= all.Count)
            {
                _cursor = 0;
                _passes++;
                AtlasRead = true;
                if (_passAt - _selectedAt >= Settle)
                {
                    War.Look(_drawn, Marker(atlas), DateTime.Now);
                    Stand(atlas);
                    _quick = War.Hurry;
                }
                _drawn.Clear();
                PassMs = Environment.TickCount64 - _passAt;
                _passAt = Environment.TickCount64;
            }
            var d = all[_cursor++];
            if (d?.Element is not { } e || e.Area is not { } area) continue;
            var at = new Pt(d.Coordinate.X, d.Coordinate.Y);
            if (!War.Nodes.TryGetValue(at, out var node))
                War.Nodes[at] = node = new AtlasNode { At = at, Hidden = true };
            if (node.AreaId != area.Id)
            {
                node.AreaId = area.Id ?? "";
                node.Name = area.Name ?? "";
            }
            var ready = node.Ready;
            node.Visited = e.IsVisited;
            node.Completed = e.IsCompleted;
            // Some maps under the fog are flagged as unlocked, across the sea for example: neither the player nor a commander can go there.
            node.Hidden = !node.Visited && !node.Completed && !e.IsVisibleLocal;
            node.Unlocked = !node.Hidden && e.IsUnlocked;
            if (node.Kind == NodeKind.StoryCastle) War.Saw(node);
            if (node.Kind == NodeKind.Battle) War.Track(node, ready);
            if (ready && !node.Ready) { War.EnemyPower.Remove(at); War.RequiredPower.Remove(at); War.NeedSiege.Remove(at); } // finished: a reopened castle has a new enemy
            if (node.Kind == NodeKind.Map) ReadTrip(node, e); // locked ones too: a commander opens the way to them
            // The loader stumbles over a node that the game is just changing: it keeps what was read before.
            try { node.Content = [.. (e.Content ?? []).Select(x => x?.Id ?? "").Where(x => x != "")]; }
            catch (ArgumentOutOfRangeException) { }
            node.Territory = e.TerritoryFaction?.Id;
            node.Recruit = node.Kind == NodeKind.Outpost && e.ConquerorsRecruit is { TroopType: { } troop } r
                ? new Recruit(troop.Id, r.Name, r.Cost, troop.Power, Rank(troop)) : null;
            if (d.Description3D is { } body) Positions[at] = body.Position;
        }
    }

    // ---- things only the open atlas shows ----

    [LibraryImport("user32.dll")]
    private static partial short GetAsyncKeyState(int key);

    /// <summary>A click on a portrait selects the commander, whose queue the atlas then draws. The whole atlas is read again at once.</summary>
    private void ReadClick(WorldMapElement map)
    {
        var down = GetAsyncKeyState(1) < 0;
        var pressed = down && !_down;
        _down = down;
        if (!pressed || map.Conquerors?.GetChildAtIndex(3)?.GetChildAtIndex(4) is not { ChildCount: >= 3 } row) return;
        for (var i = 0; i < 3; i++)
            if (row.GetChildAtIndex(i) is { IsVisible: true } portrait && portrait.GetClientRectCache.Contains(Input.MousePosition))
            {
                War.SelectedSure = false;
                Select(i);
                _clicked = true;
            }
    }

    private void Select(int commander)
    {
        War.Selected = commander;
        _drawn.Clear();
        _cursor = 0;
        _quick = true;
        _clicked = false;
        _selectedAt = _passAt = Environment.TickCount64;
        AvatarAt = null;
    }

    /// <summary>The panel next to the portraits shows Gold, Supplies and the Power of the selected commander.</summary>
    private void ReadSelected(Element? panel)
    {
        if (panel?.GetChildAtIndex(3)?.GetChildAtIndex(0)?.GetChildAtIndex(0)?.GetChildAtIndex(2) is not { IsVisible: true } box
            || box.GetChildAtIndex(1)?.Text is not { Length: > 0 } text || !char.IsAsciiDigit(text[0])) return;
        var power = ParsePower(text);
        if (Enumerable.Range(0, 3).Where(i => War.CommanderPower[i] == power).ToArray() is [var who])
        {
            if (War.Selected != who) Select(who);
            War.SelectedSure = true;
        }
        else if (power == War.Army.Sum(x => x.Power)) (War.Selected, War.SelectedSure, _clicked) = (-1, false, false); // the own army: nobody is selected
        else if (_clicked && Environment.TickCount64 - _selectedAt > Settle) (War.CommanderPower[War.Selected], War.SelectedSure) = (power, true); // troops came or went since the army window was read
        else War.SelectedSure = false;
    }

    /// <summary>The label that walks across the atlas with the selected commander: the last element, with the time until they arrive.</summary>
    private static Countdown? Marker(AtlasPanel atlas) =>
        Label(atlas) is { } label && Seconds(label.GetChildAtIndex(1)?.GetChildAtIndex(0)?.Text ?? "") is > 0 and var s ? new(s, DateTime.Now) : null;

    /// <summary>The map next to the commander: their route starts there, also without orders.</summary>
    private void Stand(AtlasPanel atlas)
    {
        if (AvatarAt is not { } point || War.Selected is not (>= 0 and var who) || atlas.Camera?.Snapshot is not { } camera || Positions.Count == 0) return;
        var (at, away) = Positions.Select(x => (x.Key, Vector2.Distance(camera.WorldToScreen(x.Value), point))).Where(x => float.IsFinite(x.Item2)).DefaultIfEmpty((default, float.MaxValue)).MinBy(x => x.Item2);
        if (away > 400 || War.Avatar[who] == at) return;
        // A plan made from another place is worth nothing to a commander without orders.
        if (War.CommanderTime[who] == null && War.Trips.Values.All(x => x.Owner != who) && (War.Avatar[who] is not { } old || old.Distance(at) > 3)) War.Ahead[who].Clear();
        War.Avatar[who] = at;
    }

    private static Element? Label(AtlasPanel atlas)
    {
        for (var i = atlas.ChildCount - 1; i >= Math.Max(0, atlas.ChildCount - 4); i--)
            if (atlas.GetChildAtIndex((int)i) is { IsVisible: true } label && label.TextureName?.Contains("UnitLabelPlayer") == true)
                return label;
        return null;
    }

    /// <summary>What the game draws on a map for commanders: a ring, the time and Power of a queued trip, a loot icon.</summary>
    private void ReadTrip(AtlasNode node, Element e)
    {
        bool ring = false, loot = false;
        string time = "", power = "";
        var icons = e.GetChildAtIndex(0);
        // Every queued map has the ring, the first icon. Most nodes have none, and there are a thousand of them.
        var plain = !node.Completed && icons?.GetChildAtIndex(0)?.IsVisible != true;
        foreach (var icon in plain ? [] : icons?.Children ?? [])
        {
            if (icon is not { IsVisible: true } || icon.TextureName is not { Length: > 0 } texture) continue;
            if (texture.Contains("MapProgressBg")) ring = true;
            else if (texture.Contains("MapRewardIcon")) loot = true;
            else if (texture.Contains("BuffTimer")) time = icon.GetChildAtIndex(0)?.Text ?? "";
            else if (texture.Contains("PowerBg")) power = icon.GetChildAtIndex(1)?.Text ?? "";
        }
        node.Loot = loot;
        if (ring && icons?.GetChildAtIndex(0) is { } slot) _slots[node.At] = slot;
        else _slots.Remove(node.At);
        var seconds = Seconds(time);
        if (seconds > 0) _drawn[node.At] = (new(seconds, DateTime.Now), power.Length > 0 && char.IsAsciiDigit(power[0]) ? ParsePower(power) : 0);
        // The ring is also on locked maps: those next to a map that is already queued.
        if (seconds > 0 || loot || node.Completed || !ring && !node.Unlocked && War.Selected >= 0) War.CanSend.Remove(node.At);
        else if (ring) War.CanSend.Add(node.At);
        if (ring) War.NoRing.Remove(node.At);
        else if (node.Unlocked && War.Selected >= 0 && War.SelectedSure && !War.NoRing.Contains(node.At) && OnScreen(e)) War.NoRing.Add(node.At);

        bool OnScreen(Element x)
        {
            var (at, all) = (x.GetClientRect().Center, game.Window.GetWindowRectangleTimeCache.Size);
            return x.IsVisible && at.X > 0 && at.Y > 0 && at.X < all.X && at.Y < all.Y;
        }
    }

    /// <summary>"36:33" is minutes and seconds, "1:10h" hours and minutes. 0 for anything else.</summary>
    public static int Seconds(string text)
    {
        var hours = text.EndsWith('h');
        return text.TrimEnd('h').Split(':') is [var a, var b] && int.TryParse(a, out var x) && int.TryParse(b, out var y) ? (x * 60 + y) * (hours ? 60 : 1) : 0;
    }

    /// <summary>Popup of a node: child 20 while the cursor is on it, child 21 once it is selected.</summary>
    private void ReadPopup(WorldMapElement map, int child)
    {
        if (map.GetChildAtIndex(child) is not { IsVisible: true } popup || popup.GetChildAtIndex(1) is not { } body) return;
        if (body.GetChildAtIndex(25) is not { IsVisible: true } mission) return;
        // The name has to match, so that a popup still open after the cursor moved on is not credited to another node.
        if (NodeNear(map.AtlasPanel, body.GetChildAtIndex(0)?.Text ?? "", child == 20 ? Input.MousePosition : popup.GetClientRectCache.Center) is not { } at) return;
        if (FindText(mission, "Enemy Power", 6) is { } enemy && ParsePower(enemy) is > 0 and var power) War.EnemyPower[at] = power;
        if (mission.GetChildAtIndex(3) is not { IsVisible: true } required) return;
        if (FindText(required, "Siege Weapon", 4) != null) War.NeedSiege.Add(at);
        else War.NeedSiege.Remove(at);
        if (LastNumber(required, 4) is > 0 and var need) War.RequiredPower[at] = need;
    }

    private static int LastNumber(Element root, int depth)
    {
        var last = 0;
        foreach (var c in root.Children)
        {
            if (c is not { IsVisible: true }) continue;
            var n = c.ChildCount == 0 ? c.Text is { Length: > 0 } t && char.IsAsciiDigit(t[0]) ? ParsePower(t) : 0 : depth > 0 ? LastNumber(c, depth - 1) : 0;
            if (n > 0) last = n;
        }
        return last;
    }

    private Pt? NodeNear(AtlasPanel atlas, string name, Vector2 point)
    {
        if (name == "" || atlas.Camera?.Snapshot is not { } camera) return null;
        Pt? best = null;
        var reach = 900f;
        foreach (var node in War.Nodes.Values.Where(x => x.Name == name && !x.Completed))
        {
            if (!Positions.TryGetValue(node.At, out var pos)) continue;
            var d = Vector2.Distance(camera.WorldToScreen(pos), point);
            if (d >= reach) continue;
            reach = d;
            best = node.At;
        }
        return best;
    }

    /// <summary>The first text with the label, joined with the ones after it: the number sits in a label of its own, behind an icon.</summary>
    private static string? FindText(Element root, string label, int depth)
    {
        var children = root.Children;
        for (var i = 0; i < children.Count; i++)
        {
            var c = children[i];
            if (c is not { IsVisible: true }) continue;
            if (c.Text is { } t && t.Contains(label, StringComparison.Ordinal))
                return t + " " + string.Join(" ", children.Skip(i + 1).Select(x => x?.Text));
            if (depth > 0 && FindText(c, label, depth - 1) is { } found) return found;
        }
        return null;
    }

    /// <summary>"Enemy Power: 1 799" with any kind of thousands separator.</summary>
    public static int ParsePower(string text)
    {
        var at = text.IndexOf("Enemy Power", StringComparison.Ordinal);
        var m = Regex.Match(at < 0 ? text : text[at..], @"\d[\d\s\u00a0\u202f.,]*");
        return m.Success && int.TryParse(string.Concat(m.Value.Where(char.IsAsciiDigit)), out var n) ? n : 0;
    }

    private void ReadCommanders(WorldMapElement map)
    {
        // The army window keeps its last numbers while it is closed: portrait and army of each commander side by side.
        var armies = Path(game.IngameState.IngameUi.ConquerorsArmyWindow, 0, 0, 1, 0, 0, 1);
        for (var i = 0; i < 3; i++)
            if (Path(armies, i, 1) is { } army && army.GetChildAtIndex(0)?.Text?.StartsWith(Planner.CommanderNames[i], StringComparison.Ordinal) == true
                && Path(army, 2, 1)?.Text is { Length: > 0 } power && char.IsAsciiDigit(power[0]))
            {
                // The closed window keeps an old number: the panel of the atlas may know a newer one.
                if (ParsePower(power) is var led && led != _armyPower[i]) War.CommanderPower[i] = _armyPower[i] = led;
                // A frame without a portrait in it is empty.
                if (army.GetChildAtIndex(1) is { ChildCount: >= 8 } places)
                    War.Armies[i] = [.. places.Children.Take(8).Where(x => x.ChildCount >= 2).Select(x => TroopMover.Troops(x) is { } t ? new Stand(t.Id, t.Name, t.Count) : new Stand("", "", 0))];
            }

        // Three portraits, the fourth child of each is its speech bubble.
        var row = map.Conquerors?.GetChildAtIndex(3)?.GetChildAtIndex(4);
        ReadSelected(map.Conquerors?.GetChildAtIndex(3));
        if (row is not { ChildCount: >= 3 }) return;
        for (var i = 0; i < 3; i++)
        {
            var portrait = row.GetChildAtIndex(i);
            War.CommanderAlert[i] = portrait?.GetChildAtIndex(3)?.IsVisible == true;
            War.CommanderStatus[i] = portrait?.Tooltip?.Text?.Split(" - ") is [_, var doing] ? Regex.Replace(doing, @"<[^>]*>\{([^}]*)\}", "$1").Trim() : ""; // without colour codes
            var seconds = Seconds(portrait?.GetChildAtIndex(2)?.Text ?? "");
            War.CommanderTime[i] = seconds > 0 ? new(seconds, DateTime.Now) : null;
        }
        War.CommandersSeen = true;

        static Element? Path(Element? root, params int[] children)
        {
            foreach (var c in children) root = root?.GetChildAtIndex(c);
            return root;
        }
    }
}
