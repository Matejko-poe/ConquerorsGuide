using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Newtonsoft.Json;

namespace ConquerorsGuide;

/// <summary>
/// Everything seen of the atlas, kept over a restart. The game holds only the part around the screen, but the way to a far castle or an outpost
/// is planned from what was seen before.
/// </summary>
public sealed class AtlasBook
{
    /// <param name="F">Flags: 1 visited, 2 unlocked, 4 completed, 8 loot waits, 16 castle that may have changed since, 32 seen by the player.</param>
    public sealed record Entry(int X, int Y, string A, string N, int F, string[]? C, string? T, Recruit? R, float[]? P);

    public string League = "";
    public List<Entry> Nodes = [];
    /// <summary>Pairs of neighbours, four numbers each.</summary>
    public List<int> Links = [];

    public static AtlasBook From(WarState war, IReadOnlyDictionary<Pt, Vector3> positions) => new()
    {
        League = war.League,
        Nodes = [.. war.Nodes.Values.Select(x => new Entry(x.At.X, x.At.Y, x.AreaId, x.Name, (x.Visited ? 1 : 0) | (x.Unlocked ? 2 : 0) | (x.Completed ? 4 : 0) | (x.Loot ? 8 : 0) | (x.Unsure ? 16 : 0) | (x.Hidden ? 0 : 32),
            x.Content.Length > 0 ? x.Content : null, x.Territory, x.Recruit, positions.TryGetValue(x.At, out var p) ? [p.X, p.Y, p.Z] : null))],
        Links = [.. war.Links.SelectMany(x => x.Value.Where(y => x.Key.X < y.X || x.Key.X == y.X && x.Key.Y < y.Y).SelectMany(y => new[] { x.Key.X, x.Key.Y, y.X, y.Y }))],
    };

    /// <summary>Adds what is not known yet: what the game has told since the start is newer.</summary>
    public void Into(WarState war, IDictionary<Pt, Vector3> positions)
    {
        if (League != war.League) return;
        foreach (var x in Nodes)
        {
            var at = new Pt(x.X, x.Y);
            var hidden = (x.F & (32 | 7)) == 0;
            if (!hidden && war.Nodes.TryGetValue(at, out var known)) known.Hidden = false;
            if (!war.Nodes.TryAdd(at, new AtlasNode { Hidden = hidden, At = at, AreaId = x.A, Name = x.N, Visited = (x.F & 1) != 0, Unlocked = (x.F & 2) != 0, Completed = (x.F & 4) != 0, Loot = (x.F & 8) != 0, Unsure = (x.F & 16) != 0, Content = x.C ?? [], Territory = x.T, Recruit = x.R })) continue;
            if (x.P is [var px, var py, var pz]) positions.TryAdd(at, new(px, py, pz));
        }
        for (var i = 0; i + 3 < Links.Count; i += 4)
        {
            Join(new(Links[i], Links[i + 1]), new(Links[i + 2], Links[i + 3]));
            Join(new(Links[i + 2], Links[i + 3]), new(Links[i], Links[i + 1]));
        }

        void Join(Pt a, Pt b)
        {
            if (!war.Links.TryGetValue(a, out var set)) war.Links[a] = set = [];
            set.Add(b);
        }
    }

    public static AtlasBook? Load(string file) => File.Exists(file) ? JsonConvert.DeserializeObject<AtlasBook>(File.ReadAllText(file)) : null;

    /// <summary>Never leaves half a file behind.</summary>
    public void Save(string file)
    {
        File.WriteAllText(file + ".new", JsonConvert.SerializeObject(this, new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore }));
        File.Move(file + ".new", file, true);
    }
}
