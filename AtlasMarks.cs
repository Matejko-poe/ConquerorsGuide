using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Numerics;
using ExileCore2;
using RectangleF = ExileCore2.Shared.RectangleF;
using Graphics = ExileCore2.Graphics;

namespace ConquerorsGuide;

/// <summary>Numbered rings, paths and arrows over the atlas.</summary>
public sealed class AtlasMarks(MarkSettings settings)
{
    private const int Segments = 32;
    // The game writes the name of a map right below it.
    private const float BelowName = 50;
    private static readonly Color Back = Color.FromArgb(215, 8, 8, 10);

    public void Draw(Graphics g, GameReader reader, Plan plan, Func<Vector3, Vector2> project, RectangleF screen)
    {
        var done = new HashSet<Pt>();
        var tips = new List<Vector2>();
        var number = 0;
        var first = true;
        foreach (var step in plan.Steps.Where(x => !x.Done && settings.ShowGoals.Value))
        {
            var color = first ? settings.Now.Value : settings.Later.Value;
            Path(step.Targets.Length > 1 && !step.Title.StartsWith("Refill", StringComparison.Ordinal) || step.Targets.Length > 3 ? step.Targets : [], color);
            foreach (var at in step.Targets)
            {
                number++;
                if (!done.Add(at)) continue;
                Mark(at, number.ToString(), number == 1 ? Short(step, reader, at) : null, color, number == 1 ? 1.35f : 1f, number == 1 && settings.Arrows.Value);
            }
            if (step.Targets.Length > 0) first = false;
        }
        if (settings.ShowUpkeep.Value)
            foreach (var (u, at) in plan.Upkeep.Where(x => x.Title == "Buy troops").SelectMany(x => x.Targets.Select(t => (x, t))).ToArray())
                if (done.Add(at))
                {
                    var troop = reader.War.Nodes.TryGetValue(at, out var n) ? n.Recruit?.Name : null;
                    Mark(at, "BUY", troop, settings.Side.Value, 0.8f, settings.Arrows.Value);
                }
        if (settings.ShowRoutes.Value) foreach (var route in plan.Routes.Where(x => settings.ShowCommander(x.Commander).Value)) Route(route);
        if (settings.ShowLoot.Value)
            foreach (var n in reader.War.Nodes.Values)
                if (n.Loot && done.Add(n.At))
                    Mark(n.At, "LOOT", null, settings.Later.Value, 1f, settings.Arrows.Value);
        if (settings.ShowAvoid.Value)
            foreach (var at in plan.NotForCommanders.Where(done.Add))
                if (Screen(at) is { } p && screen.Contains(p.X, p.Y))
                {
                    const float r = 9;
                    var red = Color.FromArgb(220, 255, 70, 60);
                    g.DrawLine(p + new Vector2(-r, -r), p + new Vector2(r, r), 3, red);
                    g.DrawLine(p + new Vector2(-r, r), p + new Vector2(r, -r), 3, red);
                }
        return;

        // The next maps of a commander: green what is queued in the right place, violet what is to be added. Red: the present way, when it is
        // a detour. Numbers and orders only for the selected commander, the others stay faint.
        void Route(CommanderRoute route)
        {
            var selected = reader.War.Selected;
            var mine = selected < 0 || selected == route.Commander;
            Color Shade(Color c) => mine ? c : Color.FromArgb(c.A / 3, c);
            var add = route.Add.ToHashSet();
            if (route.Out.Length > 0) Thick([route.Start, .. route.Actual!], Shade(settings.RouteBad.Value), 0);
            Pt[] way = [route.Start, .. route.Plan];
            var war = reader.War;
            var walks = war.Trips.TryGetValue(route.Start, out var trip) && trip.Running;
            // From the commander, not from the castle: the first leg waits until it is known where they stand.
            var from = selected == route.Commander && reader.AvatarAt is { } avatar ? avatar : walks || war.Avatar[route.Commander] != null ? Screen(route.Start) : null;
            if (from is { } a && way.Length > 1 && Screen(walks ? way[0] : way[1]) is { } b && Vector2.Distance(a, b) > 1)
                g.DrawLine(a, b, settings.Thickness.Value * 1.8f, Shade(walks || !add.Contains(way[1]) ? settings.RouteGood.Value : settings.RouteBetter.Value));
            var later = route.Later.ToHashSet();
            for (var i = walks ? 1 : 2; i < way.Length; i++)
            {
                // Faint: the game does not offer the map yet.
                if (later.Contains(way[i])) Path([way[i - 1], way[i]], Color.FromArgb(110, Shade(settings.RouteBetter.Value)));
                else Thick([way[i - 1], way[i]], Shade(add.Contains(way[i]) ? settings.RouteBetter.Value : settings.RouteGood.Value), route.Out.Length > 0 ? 5 : 0);
            }
            if (!mine) return;
            var who = $"{route.Commander + 1} {Planner.CommanderNames[route.Commander]}";
            for (var i = 0; i < route.Plan.Length; i++)
                if (Screen(route.Plan[i]) is { } p && screen.Contains(p.X, p.Y)) Text(reader.SlotFoot(route.Plan[i], p) ?? p + new Vector2(0, BelowName), later.Contains(route.Plan[i]) ? $"{who} later" : $"{who} #{i + 1}", later.Contains(route.Plan[i]) ? Color.FromArgb(150, settings.Commander(route.Commander)) : settings.Commander(route.Commander));
            // One thing at a time: first everything out, then add in order.
            for (var i = 0; i < route.Out.Length; i++)
                if (done.Add(route.Out[i])) Mark(route.Out[i], "OUT", $"take out of {who}", settings.RouteBad.Value, 1f, i == 0 && selected >= 0 && settings.Arrows.Value);
            if (route.Out.Length == 0 && route.Add.Length > 0 && !later.Contains(route.Add[0]) && done.Add(route.Add[0]))
                Mark(route.Add[0], "ADD", $"send {who} here", settings.RouteBetter.Value, 1f, selected >= 0 && settings.Arrows.Value);
        }

        static IEnumerable<(Pt, Pt)> Legs(Pt[] path) => path.Zip(path.Skip(1));

        void Thick(Pt[] path, Color color, float aside)
        {
            foreach (var (from, to) in Legs(path))
                if (Screen(from) is { } a && Screen(to) is { } b && (screen.Contains(a.X, a.Y) || screen.Contains(b.X, b.Y)) && Vector2.Distance(a, b) > 1)
                {
                    var side = Vector2.Normalize(new Vector2(a.Y - b.Y, b.X - a.X)) * aside;
                    g.DrawLine(a + side, b + side, settings.Thickness.Value * 1.8f, color);
                }
        }

        void Path(Pt[] nodes, Color color)
        {
            for (var i = 1; i < nodes.Length; i++)
                if (Screen(nodes[i - 1]) is { } a && Screen(nodes[i]) is { } b && (screen.Contains(a.X, a.Y) || screen.Contains(b.X, b.Y)))
                    g.DrawLine(a, b, Math.Max(1, settings.Thickness.Value * 0.6f), Color.FromArgb(color.A * 2 / 3, color));
        }

        void Mark(Pt at, string label, string? caption, Color color, float scale, bool arrow)
        {
            if (Screen(at) is not { } p) return;
            var r = settings.Size.Value * scale;
            if (!screen.Contains(p.X, p.Y))
            {
                if (arrow) Arrow(p, caption ?? label, color);
                return;
            }
            g.DrawCircle(p, r + 1, Back, settings.Thickness.Value + 2, Segments);
            g.DrawCircle(p, r, color, settings.Thickness.Value, Segments);
            Text(p + new Vector2(0, -r - 20), label, color);
            if (caption != null) Text(p + new Vector2(0, Math.Max(r + 6, BelowName)), caption, color);
        }

        void Arrow(Vector2 to, string label, Color color)
        {
            const float margin = 90;
            var centre = new Vector2(screen.X + screen.Width / 2, screen.Y + screen.Height / 2);
            var dir = to - centre;
            if (dir.LengthSquared() < 1) return;
            var fit = Math.Min((screen.Width / 2 - margin) / Math.Max(1, Math.Abs(dir.X)), (screen.Height / 2 - margin) / Math.Max(1, Math.Abs(dir.Y)));
            var tip = centre + dir * fit;
            dir = Vector2.Normalize(dir);
            // Several targets often lie the same way: line their arrows up instead of stacking them.
            while (tips.Any(x => Vector2.Distance(x, tip) < 95) && tips.Count < 12) tip -= dir * 100;
            tips.Add(tip);
            var side = new Vector2(-dir.Y, dir.X);
            var thick = settings.Thickness.Value + 1;
            g.DrawLine(tip, tip - dir * 26 + side * 15, thick, color);
            g.DrawLine(tip, tip - dir * 26 - side * 15, thick, color);
            g.DrawLine(tip, tip - dir * 46, thick, color);
            Text(tip - dir * 70, label, color);
        }

        void Text(Vector2 at, string text, Color color)
        {
            var size = g.MeasureText(text);
            var corner = at - new Vector2(size.X / 2, 0);
            g.DrawBox(corner - new Vector2(4, 1), corner + size + new Vector2(4, 1), Back, 3);
            g.DrawText(text, corner, color);
        }

        Vector2? Screen(Pt at)
        {
            if (!reader.Positions.TryGetValue(at, out var world)) return null;
            var p = project(world);
            return float.IsFinite(p.X) && float.IsFinite(p.Y) ? p : null;
        }
    }

    private static string Short(Step step, GameReader reader, Pt at) =>
        reader.War.Nodes.TryGetValue(at, out var n) && n.Name != "" && !step.Title.Contains(n.Name) ? $"{step.Title}: {n.Name}" : step.Title;
}
