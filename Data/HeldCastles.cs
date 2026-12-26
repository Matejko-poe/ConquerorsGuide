using System;
using System.Collections.Generic;
using System.Linq;

namespace ConquerorsGuide;

/// <summary>A castle of the player's faction. The Faction Influence Panel leads there with one click, and the battles around it are open.</summary>
public sealed record HeldCastle(string Name, Pt At);

/// <summary>
/// The rows of the Faction Influence Panel show the name of a castle but not where it is. The place is in the memory of the row, two numbers
/// in a row. It may move with a patch, so it is searched for: the one spot where the rows hold castles known from the atlas.
/// </summary>
public static class HeldCastles
{
    public const int RowSize = 0x600;
    private const int Usual = 0x54C, Furthest = 2000;

    /// <returns>One place for each row, or null when they cannot be told.</returns>
    public static Pt[]? Places(IReadOnlyList<byte[]> rows, IReadOnlySet<Pt> known)
    {
        if (rows.Count == 0) return null;
        var length = rows.Min(x => x.Length);
        Pt[]? best = null;
        var most = 1; // a single one may be a coincidence
        for (var at = 0; at + 8 <= length; at += 4)
        {
            if (Read(at) is not { } places) continue;
            var hits = places.Count(known.Contains);
            if (hits > most) (best, most) = (places, hits);
        }
        return best ?? Read(Usual);

        Pt[]? Read(int at)
        {
            if (at + 8 > length) return null;
            var places = new Pt[rows.Count];
            for (var i = 0; i < places.Length; i++)
            {
                var place = new Pt(BitConverter.ToInt32(rows[i], at), BitConverter.ToInt32(rows[i], at + 4));
                if (place == default || Math.Abs((long)place.X) > Furthest || Math.Abs((long)place.Y) > Furthest) return null;
                places[i] = place;
            }
            return places.Distinct().Count() == places.Length ? places : null; // two castles never share a place
        }
    }

    /// <summary>"0(34)": castles of the player and, in brackets, of the whole faction.</summary>
    public static int OfFaction(string controlled) =>
        controlled.Split('(', ')') is [_, var all, ..] && int.TryParse(string.Concat(all.Where(char.IsAsciiDigit)), out var n) ? n : 0;
}
