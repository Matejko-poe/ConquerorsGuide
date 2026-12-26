using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using ExileCore2.Shared.Attributes;
using ExileCore2.Shared.Interfaces;
using ExileCore2.Shared.Nodes;

namespace ConquerorsGuide;

public class ConquerorsGuideSettings : ISettings
{
    public ToggleNode Enable { get; set; } = new(true);

    [Submenu]
    [Menu("Strategy", "What the guide leads you through")]
    public StrategySettings Strategy { get; set; } = new();

    [Submenu]
    [Menu("Atlas marks", "Numbered rings and paths on the atlas")]
    public MarkSettings Marks { get; set; } = new();

    [Submenu]
    [Menu("Window", "The guide window")]
    public WindowSettings Window { get; set; } = new();
}

[Submenu]
public class StrategySettings
{
    public static readonly (string Name, StrategyId Id)[] Choices =
    [
        ("Auto (best income)", StrategyId.Auto), ("Finish the questline", StrategyId.Story), ("Army campaign (most fighting)", StrategyId.Campaign), ("Signet loop (sell)", StrategyId.SignetLoop),
        ("Signet loop + Sevira", StrategyId.SeviraLoop), ("Smallest army", StrategyId.SmallArmy), ("Big army", StrategyId.BigArmy),
        ("Commanders (passive)", StrategyId.Commanders),
    ];

    [Menu("Strategy", "Also in the guide window. Auto: the questline first, then the Signet loop that pays more at current prices")]
    public ListNode Choice { get; set; } = new() { Values = [.. Choices.Select(x => x.Name)], Value = Choices[0].Name };

    [Menu("Burning swords first", "Stronger enemies, but Beckon Warlord is almost certain there. Only when you own enough Power")]
    public ToggleNode BurningFirst { get; set; } = new(true);

    [Menu("Smallest army: lower enemy Power", "Use Tier 1 Waystones to push enemy Power down instead of farming loot")]
    public ToggleNode LowerEnemyPower { get; set; } = new(false);

    [Menu("Plan the commanders", "Split spare troops between Althea, Vandros and Castrian and mark maps for them")]
    public ToggleNode Commanders { get; set; } = new(true);

    [Menu("Commanders go outwards", "Offer them maps that lead away from the centre of the atlas and into new ground, not just the nearest ones")]
    public ToggleNode Outward { get; set; } = new(false);

    public const string Battles = "Open battles", Outposts = "Open outposts", Loot = "Maps for loot";

    [Menu("Commanders work on", "Also in the guide window. Open battles: the way to battles and castles you cannot reach yet. Open outposts: the way to Recruitment Outposts, where you buy more troops. Maps for loot: the nearest maps")]
    public ListNode Work { get; set; } = new() { Values = [Battles, Outposts, Loot], Value = Battles };

    [Menu("Buy troops for this many maps", "For each commander. Routes are as long as their Power allows")]
    public RangeNode<int> LongestQueue { get; set; } = new(20, 1, 40);

    [Menu("Battles to keep troops for", "Your own stock: the next battle and the losses of this many. The rest goes to the commanders")]
    public RangeNode<int> StockBattles { get; set; } = new(6, 1, 50);

    [Menu("Power per commander map", "Troops lost on one map. About 3,000 by the guides, raise it if they come back empty")]
    public RangeNode<int> CommanderPower { get; set; } = new(3000, 500, 15000);

    [Menu("Power above the enemy", "How much more Power than the enemy to bring to your own battles")]
    public RangeNode<int> PowerMargin { get; set; } = new(2500, 0, 20000);

    [Menu("Measure my runs", "Time, Supplies, Gold, troops lost and loot value of each battle. After three runs they replace the guide values")]
    public ToggleNode MeasureRuns { get; set; } = new(true);

    public StrategyId Selected() => Choices.FirstOrDefault(x => x.Name == Choice.Value).Id;
}

[Submenu]
public class MarkSettings
{
    [Menu("Show marks")] public ToggleNode Show { get; set; } = new(true);
    [Menu("Show commander routes", "Thick lines: green for a good order, red for a detour, violet for the shorter way")] public ToggleNode ShowRoutes { get; set; } = new(true);
    [Menu("Show goals", "Numbered battles and castles")] public ToggleNode ShowGoals { get; set; } = new(true);
    [Menu("Show lines to the castles", "From the middle of the screen to the castles to siege or to look at")] public ToggleNode ShowLines { get; set; } = new(true);
    [Menu("Show Althea's maps")] public ToggleNode ShowAlthea { get; set; } = new(true);
    [Menu("Show Vandros' maps")] public ToggleNode ShowVandros { get; set; } = new(true);
    [Menu("Show Castrian's maps")] public ToggleNode ShowCastrian { get; set; } = new(true);
    [Menu("Show loot to collect")] public ToggleNode ShowLoot { get; set; } = new(true);
    [Menu("Cross out maps to keep", "Red x: open maps a commander should not get, because they are worth playing yourself")] public ToggleNode ShowAvoid { get; set; } = new(true);
    [Menu("Show where to get troops", "Outposts worth buying from, and the stronghold when recruits wait there")] public ToggleNode ShowUpkeep { get; set; } = new(true);
    [Menu("Arrow to targets off screen")] public ToggleNode Arrows { get; set; } = new(true);
    [Menu("Ring size")] [MenuUnit("px")] public RangeNode<int> Size { get; set; } = new(26, 10, 80);
    [Menu("Line thickness")] [MenuUnit("px")] public RangeNode<int> Thickness { get; set; } = new(4, 1, 10);
    [Menu("Current target")] public ColorNode Now { get; set; } = new(Color.FromArgb(255, 80, 255, 120));
    [Menu("Later targets")] public ColorNode Later { get; set; } = new(Color.FromArgb(255, 255, 200, 70));
    [Menu("Side targets")] public ColorNode Side { get; set; } = new(Color.FromArgb(255, 190, 150, 255));
    [Menu("Good route")] public ColorNode RouteGood { get; set; } = new(Color.FromArgb(170, 70, 230, 100));
    [Menu("Detour")] public ColorNode RouteBad { get; set; } = new(Color.FromArgb(220, 255, 60, 60));
    [Menu("Shorter way")] public ColorNode RouteBetter { get; set; } = new(Color.FromArgb(220, 190, 90, 255));
    [Menu("Althea")] public ColorNode Althea { get; set; } = new(Color.FromArgb(255, 90, 190, 255));
    [Menu("Vandros")] public ColorNode Vandros { get; set; } = new(Color.FromArgb(255, 255, 120, 120));
    [Menu("Castrian")] public ColorNode Castrian { get; set; } = new(Color.FromArgb(255, 255, 150, 220));

    public ToggleNode ShowCommander(int i) => i switch { 0 => ShowAlthea, 1 => ShowVandros, _ => ShowCastrian };
    public Color Commander(int i) => (i switch { 0 => Althea, 1 => Vandros, _ => Castrian }).Value;
}

[Submenu]
public class WindowSettings
{
    [Menu("Show window")] public ToggleNode Show { get; set; } = new(true);
    [Menu("Button on the atlas", "Shows and hides the window. Stands beside the button of ExileMaps, drag it to move it")] public ToggleNode Button { get; set; } = new(true);
    [Menu("Only while the atlas is open", "Off: also in the hideout and in towns")] public ToggleNode AtlasOnly { get; set; } = new(false);
    [Menu("Checklist inside battles", "The current step while you are in a battle or a castle")] public ToggleNode InBattles { get; set; } = new(true);
    [Menu("Write diagnostics", "For bug reports: what the plugin reads from the atlas goes to files in its config folder")] public ToggleNode Probe { get; set; } = new(false);
    [Menu("Small window", "Only the next step and the commanders")] public ToggleNode Small { get; set; } = new(false);
    [Menu("Unfold: next steps")] public ToggleNode StepsOpen { get; set; } = new(true);
    [Menu("Unfold: travel to your castles")] public ToggleNode TravelOpen { get; set; } = new(true);
    [Menu("Unfold: commanders")] public ToggleNode CommandersOpen { get; set; } = new(true);
    [Menu("Unfold: troops I keep")] public ToggleNode KeepOpen { get; set; } = new(false);
    [Menu("Unfold: my runs")] public ToggleNode RunsOpen { get; set; } = new(true);
    [Menu("Text scale")] public RangeNode<float> TextScale { get; set; } = new(1f, 0.7f, 2f);
    [Menu("Opacity")] public RangeNode<float> Opacity { get; set; } = new(0.92f, 0.3f, 1f);
}
