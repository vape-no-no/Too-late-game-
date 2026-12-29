using System;
using System.Collections.Generic;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Graphics;
using Stride.Graphics.Semantics;
using Stride.Physics;

namespace TooLate;

/// <summary>
/// What a thing sounds like under the player's feet. Add it to a floor, a rug or a piece of furniture in Stride and pick
/// the <see cref="Surface"/>; copies keep it.
///  - Something solid (with a collider): the sound of standing on it. Without this script it sounds like
///    <see cref="Default"/>.
///  - Something flat without a collider that lies on a floor (a rug, a doormat, a newspaper): it covers what is under it,
///    within the real outline of its model, however it is moved, turned or scaled. Without this script it is not
///    heard: the floor below is.
///  - A folder: everything solid in it that has no script of its own.
/// </summary>
public class StepSurface : StartupScript
{
    /// <summary>The surface of solid things without a <see cref="StepSurface"/> (most of the furniture is wood).</summary>
    internal const FloorSurface Default = FloorSurface.OldWood;

    /// <summary>A foot is wider than a point: it still touches a covering this far (meters) outside its outline.</summary>
    private const float FootMargin = 0.05f;
    /// <summary>A covering may float this far (meters) above the ground it lies on (paper on a rug), or be sunk into it.</summary>
    private const float MaxGap = 0.05f;

    /// <summary>The sound of a foot on this.</summary>
    public FloorSurface Surface { get; set; } = Default;

    private static readonly List<StepSurface> coverings = new();

    // A covering seen from above, in the world: its convex outline as edges (X, Y: outward normal in world X and Z,
    // Z: offset; the sum is the distance outside the edge), and its height range.
    private Vector3[] outline;
    private float bottom, top;

    public override void Start()
    {
        // Solid things and folders are found through their collider (At).
        if (Entity.Get<PhysicsComponent>() != null || Entity.Get<ModelComponent>() is not { Model: not null } component) return;

        Entity.Transform.UpdateWorldMatrix(); // also the model's nodes
        var points = new List<Vector2>();
        bottom = float.MaxValue;
        top = float.MinValue;
        foreach (var mesh in component.Model.Meshes)
        {
            mesh.Draw.VertexBuffers[0].AsReadable(Services, out var vertices, out var count);
            var positions = new Vector3[count];
            vertices.Copy<PositionSemantic, Vector3>(positions);
            var world = component.Skeleton is { } skeleton ? skeleton.NodeTransformations[mesh.NodeIndex].WorldMatrix : Entity.Transform.WorldMatrix;
            foreach (var position in positions)
            {
                var p = Vector3.TransformCoordinate(position, world);
                points.Add(new Vector2(p.X, p.Z));
                bottom = Math.Min(bottom, p.Y);
                top = Math.Max(top, p.Y);
            }
        }
        outline = Outline(points);
        coverings.Add(this);
    }

    public override void Cancel() => coverings.Remove(this);

    /// <summary>
    /// What a foot at <paramref name="foot"/> (world, on the ground) steps on: the topmost covering there, or else
    /// <paramref name="ground"/>, the entity of the collider under it.
    /// </summary>
    internal static FloorSurface At(Entity ground, Vector3 foot)
    {
        StepSurface covering = null;
        foreach (var candidate in coverings)
            if (candidate.Covers(foot) && (covering == null || candidate.top > covering.top)) covering = candidate;
        if (covering != null) return covering.Surface;

        for (var entity = ground; entity != null; entity = entity.GetParent())
            if (entity.Get<StepSurface>() is { } step) return step.Surface;
        return Default;
    }

    private bool Covers(Vector3 foot)
    {
        if (foot.Y < bottom - MaxGap || foot.Y > top + MaxGap) return false;
        foreach (var edge in outline)
            if (edge.X * foot.X + edge.Y * foot.Z + edge.Z > FootMargin) return false;
        return true;
    }

    /// <summary>The edges of the convex hull of <paramref name="points"/> (monotone chain).</summary>
    private static Vector3[] Outline(List<Vector2> points)
    {
        points.Sort((a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
        var hull = new List<Vector2>();
        for (var side = 0; side < 2; side++) // there along one side, back along the other
        {
            var first = hull.Count;
            foreach (var p in points)
            {
                while (hull.Count >= first + 2 && Turn(hull[^2], hull[^1], p) <= 0f) hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }
            hull.RemoveAt(hull.Count - 1); // the other side starts with it
            points.Reverse();
        }

        var edges = new Vector3[hull.Count];
        for (var i = 0; i < edges.Length; i++)
        {
            var along = Vector2.Normalize(hull[(i + 1) % hull.Count] - hull[i]);
            var normal = new Vector2(along.Y, -along.X);
            edges[i] = new Vector3(normal, -Vector2.Dot(normal, hull[i]));
        }
        return edges;
    }

    /// <summary>Positive when a, b, c turn counter-clockwise.</summary>
    private static float Turn(Vector2 a, Vector2 b, Vector2 c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
}
