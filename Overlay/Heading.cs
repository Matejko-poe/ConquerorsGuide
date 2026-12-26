using System;
using System.Collections.Generic;
using System.Numerics;

namespace ConquerorsGuide;

/// <summary>
/// Which way a far place of the atlas lies on the screen. The camera looks at the atlas at an angle, so places far behind it are projected to the
/// wrong side or not at all. The way there is taken from a place in sight instead.
/// </summary>
public static class Heading
{
    /// <param name="At">Where the place is on the screen, or for one the camera cannot tell a point in its direction.</param>
    /// <param name="Pixels">How far to move the atlas.</param>
    public readonly record struct Aim(Vector2 At, float Pixels);

    /// <param name="near">A place of the atlas that is in sight.</param>
    public static Aim? To(Vector3 target, Vector3 near, Func<Vector3, Vector2> project)
    {
        const float probe = 100;
        var from = project(near);
        var way = target - near;
        var far = way.Length();
        if (!Fine(from)) return null;
        if (far < 1) return new(from, 0);
        var step = project(near + way / far * Math.Min(probe, far)) - from;
        if (!Fine(step) || step.LengthSquared() < 1e-4f) return null;
        var pixels = step.Length() * far / Math.Min(probe, far);
        var direction = Vector2.Normalize(step);
        // A straight line stays one on the screen: a point beside it, or behind, comes from the wrong side of the camera.
        var there = project(target);
        return Fine(there) && there != from && Vector2.Dot(Vector2.Normalize(there - from), direction) > 0.99f ? new(there, pixels) : new(from + direction * pixels, pixels);
    }

    /// <summary>The place closest to the middle of the screen.</summary>
    public static Vector3? Nearest(IEnumerable<Vector3> places, Vector2 middle, Func<Vector3, Vector2> project)
    {
        Vector3? best = null;
        var least = float.MaxValue;
        foreach (var x in places)
            if (project(x) is var p && Fine(p) && p != Vector2.Zero && Vector2.DistanceSquared(p, middle) is var d && d < least) (best, least) = (x, d);
        return best;
    }

    private static bool Fine(Vector2 p) => float.IsFinite(p.X) && float.IsFinite(p.Y);
}
