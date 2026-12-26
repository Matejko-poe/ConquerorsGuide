using System;
using System.Collections.Generic;
using System.Linq;

namespace ConquerorsGuide;

/// <summary>
/// A side of the world for each of the three commanders, a third of the circle each, so that together they uncover as much of the atlas as
/// possible. Chosen once from where they stand and kept: a direction that changes with every step would lead them together again.
/// </summary>
public sealed record Compass(Pt Centre, double[] Headings)
{
    private static readonly int[][] Orders = [[0, 1, 2], [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0]];

    /// <param name="stand">Where the commanders are.</param>
    /// <param name="edges">Places at the edge of the known atlas. A side without any is of no use to a scout.</param>
    public static Compass Share(Pt centre, Pt[] stand, Pt[] edges)
    {
        double[] best = [0, 120, 240];
        var least = double.MaxValue;
        for (var turn = 0; turn < 120; turn += 10)
            foreach (var order in Orders)
            {
                double[] headings = [.. order.Select(x => (turn + 120.0 * x) % 360)];
                var cost = stand.Select((x, i) => x == centre ? 0 : Math.Pow(Between(Angle(centre, x), headings[i]), 2)).Sum()
                    + 20000 * headings.Count(h => !edges.Any(e => Between(Angle(centre, e), h) <= 60));
                if (cost < least) (best, least) = (headings, cost);
            }
        return new(centre, best);
    }

    /// <summary>Whether a place lies on the side of this commander.</summary>
    public bool Own(int commander, Pt at) => Headings.Select((h, i) => (Off: Between(Angle(Centre, at), h), i)).OrderBy(x => x.Off).First().i == commander;

    /// <summary>How far out a place lies in the direction of this commander.</summary>
    public double Out(int commander, Pt at)
    {
        var h = Headings[commander] * Math.PI / 180;
        return (at.X - Centre.X) * Math.Cos(h) + (at.Y - Centre.Y) * Math.Sin(h);
    }

    /// <summary>The direction as it looks on the screen, where the grid of the atlas stands on its corner.</summary>
    public string Name(int commander)
    {
        var h = Headings[commander] * Math.PI / 180;
        var (right, up) = (52 * Math.Cos(h) - 46 * Math.Sin(h), 43 * Math.Cos(h) + 31 * Math.Sin(h));
        string[] names = ["right", "up right", "up", "up left", "left", "down left", "down", "down right"];
        return names[(int)Math.Round((Math.Atan2(up, right) * 180 / Math.PI + 360) % 360 / 45) % 8];
    }

    /// <summary>How far one place lies beside the direction to another, in degrees.</summary>
    public static double Turn(Pt from, Pt towards, Pt at) => Between(Angle(from, towards), Angle(from, at));

    private static double Angle(Pt from, Pt to) => Math.Atan2(to.Y - from.Y, to.X - from.X) * 180 / Math.PI;
    private static double Between(double a, double b) => Math.Abs(((a - b) % 360 + 540) % 360 - 180);
}
