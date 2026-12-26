using System;
using System.Collections.Generic;
using System.Linq;

namespace ConquerorsGuide;

/// <summary>Measures battles: from the hub before the run to the first moment back in it.</summary>
public sealed class RunLedger(List<RunRecord> runs)
{
    // The fight is paid for at the map device, shortly before the portal is taken.
    private const int PayWindow = 90_000;
    private readonly record struct Sample(long At, int Supplies, int Gold, double Power, double Loot);
    private readonly List<Sample> _hub = [];
    private Sample _start;
    private string _area = "", _kind = "";
    private uint _hash;
    private long _entered;
    private bool _back;

    public List<RunRecord> Runs { get; } = runs;

    /// <summary>Returns true when a run was added or updated and the list should be saved.</summary>
    public bool Tick(long now, WarState war, uint areaHash, Func<double> lootValue)
    {
        if (war.InHub)
        {
            var sample = new Sample(now, war.Supplies, war.Gold, war.OwnPower, lootValue());
            var added = _area != "" && !_back && Finish(sample);
            _back = true;
            _hub.Add(sample);
            _hub.RemoveAll(x => now - x.At > PayWindow);
            return added;
        }
        _back = false;
        if (areaHash == _hash) return false; // same instance, through another portal
        _hash = areaHash;
        _kind = new AtlasNode { AreaId = war.AreaId }.Kind switch { NodeKind.Battle => "Battle", NodeKind.StoryCastle => "Castle", NodeKind.Map => "Map", _ => "" };
        _area = _hub.Count == 0 || _kind == "" || war.AreaId == "" ? "" : war.AreaId;
        if (_area == "") return false;
        // Paid: the last drop in Supplies. Hiring before it does not count as a loss of the run.
        var paid = _hub.FindLastIndex(x => x.Supplies > _hub[^1].Supplies);
        _start = paid >= 0 ? _hub[^1] with { Supplies = _hub[paid].Supplies } : _hub[^1];
        _entered = now;
        _hub.Clear();
        return false;
    }

    private bool Finish(Sample end)
    {
        var minutes = (end.At - _entered) / 60000.0;
        if (minutes < 0.5) return false;
        var record = new RunRecord(DateTime.Now, _area, _kind, Math.Round(minutes, 1), end.Supplies - _start.Supplies, end.Gold - _start.Gold,
            Math.Round(_start.Power - end.Power), Math.Round(Math.Max(0, end.Loot - _start.Loot), 1));
        Runs.Add(record);
        if (Runs.Count > 500) Runs.RemoveRange(0, Runs.Count - 500);
        _area = "";
        return true;
    }
}
