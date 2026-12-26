using System.Collections.Generic;
using System.Linq;

namespace ConquerorsGuide;

/// <summary>Numbers the game does not show. Defaults come from published guides (patch 1.0.1); measured runs replace them.</summary>
public sealed class Tuning
{
    public const int EnoughRuns = 3;

    public double BattleSupplies = 3500, CastleSupplies = 3500;
    public double MinutesPerRun = 4.7;      // 12 maps in under an hour (Kowa)
    public double PowerMargin = 2500;       // bring 2,000-3,000 more than the enemy (XBoosty)
    public double PowerLostPerRun = 1500;
    public double TypicalEnemyPower = 8000; // story castles usually stay under 8,000 (XBoosty)
    public double CommanderPowerPerMap = 3000, CommanderMinutesPerMap = 36, CommanderMapsPerDivine = 3.5; // Spud the King
    /// <summary>Most maps planned for one commander; their Power is what normally ends the plan.</summary>
    public int CommanderQueue = 40;
    /// <summary>Maps per commander worth buying troops for.</summary>
    public int BuyFor = 20;
    public int StockBattles = 6;
    /// <summary>Part of the Power a commander map asks for that is lost on it: all of it until measured, the careful side.</summary>
    public double CommanderLoss = 1;
    public double BeckonChance = 0.4;       // plain battles, a third to a half (guides)
    public double SignetChance = 0.9;       // "usually", no published rate
    public double SmallArmyDivPerMap = 1.0; // Spud the King, Tier 15
    public int MeasuredRuns;

    public Tuning WithRuns(IReadOnlyList<RunRecord> runs)
    {
        var t = (Tuning)MemberwiseClone();
        var war = runs.Where(x => x.Kind is "Battle" or "Castle").TakeLast(30).ToArray();
        t.MeasuredRuns = war.Length;
        if (war.Length < EnoughRuns)
            return t;
        t.MinutesPerRun = Median(war.Select(x => x.Minutes));
        t.PowerLostPerRun = war.Average(x => x.PowerLost);
        // Supplies: what a run costs net of the caches found in it.
        var battles = war.Where(x => x.Kind == "Battle" && x.Supplies < 0).Select(x => (double)-x.Supplies).ToArray();
        var castles = war.Where(x => x.Kind == "Castle" && x.Supplies < 0).Select(x => (double)-x.Supplies).ToArray();
        if (battles.Length >= EnoughRuns) t.BattleSupplies = Median(battles);
        if (castles.Length >= EnoughRuns) t.CastleSupplies = Median(castles);
        return t;
    }

    public static double Median(IEnumerable<double> values)
    {
        var v = values.OrderBy(x => x).ToArray();
        return v.Length == 0 ? 0 : v.Length % 2 == 1 ? v[v.Length / 2] : (v[v.Length / 2 - 1] + v[v.Length / 2]) / 2;
    }
}
