using System.Collections.Generic;
using System.Linq;
using ExileCore2;
using ExileCore2.PoEMemory;

namespace ConquerorsGuide;

/// <summary>The Faction Influence Panel of the atlas, as far as the HUD does not know it itself.</summary>
public sealed class InfluencePanel(GameController game)
{
    public Element? Window => game.IngameState.IngameUi.ConquerorsFactionInfluencePanel is { IsVisible: true } panel ? panel : null;
    /// <summary>The button on the left edge of the atlas that opens and closes the panel.</summary>
    public Element? Button => game.IngameState.IngameUi.WorldMap?.GetChildAtIndex(11)?.GetChildAtIndex(0) is { IsVisible: true } x && x.Tooltip?.Text?.Contains("Influence") == true ? x : null;
    public Element? Close => Window?.GetChildAtIndex(0);
    /// <summary>The part of the panel through which the list is seen.</summary>
    public Element? View => Window?.GetChildAtIndex(2)?.GetChildAtIndex(0)?.GetChildAtIndex(1);
    public IList<Element> Rows => View?.GetChildAtIndex(1)?.Children ?? [];
    public static string Name(Element row) => row.GetChildAtIndex(0)?.GetChildAtIndex(0)?.Text?.Trim() ?? "";
    public Element? Row(string castle) => Rows.FirstOrDefault(x => Name(x) == castle);

    /// <summary>All castles of the faction, null when the panel is closed or shows only some of them.</summary>
    public HeldCastle[]? Read(WarState war)
    {
        if (Window == null || HeldCastles.OfFaction(war.CastlesHeld) is not (> 0 and <= 200 and var all)) return null;
        var rows = Rows;
        if (rows.Count != all) return null; // "Only My Castles" is ticked, or the list is being filled
        var names = rows.Select(Name).ToArray();
        if (names.Contains("")) return null;
        var bytes = rows.Select(x => game.Memory.ReadBytes(x.Address, HeldCastles.RowSize) ?? []).ToArray();
        return HeldCastles.Places(bytes, war.Of(NodeKind.PlayerCastle).Select(x => x.At).ToHashSet()) is { } places ? [.. names.Zip(places, (name, at) => new HeldCastle(name, at))] : null;
    }
}
