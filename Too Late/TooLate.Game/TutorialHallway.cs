using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Stride.Core.Mathematics;
using Stride.Core.Serialization.Contents;
using Stride.Engine;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Rendering.Materials;
using Stride.Rendering.Materials.ComputeColors;
using Buffer = Stride.Graphics.Buffer;

namespace TooLate;

/// <summary>
/// Inner size of the "How to play" hallway. It runs from <see cref="Origin"/> (center of the entrance wall, at floor
/// level) along -Z, so a player spawned there with yaw 0 looks down it.
/// </summary>
internal readonly record struct HallwayLayout(Vector3 Origin, float Width, float Length, float Height)
{
    /// <summary>Center of the far (end) wall at floor level.</summary>
    public Vector3 EndCenter => Origin - new Vector3(0f, 0f, Length);
}

/// <summary>
/// The "How to play" level: a dark, neglected hallway built in code far away from the room, shelves and boxes on both
/// sides and a table at the end with the battery on it, under an LED sign pointing down at it. Built once at game
/// start; it stays in the scene (out of sight of the room) and <see cref="GameManager"/> sends the player here for the
/// tutorial.
/// </summary>
/// <remarks>
/// Positions below are hallway coordinates: x to the right of a player looking down the hallway, y up from the floor
/// and d the distance from the entrance wall. The furniture (<see cref="TutorialProps"/>) owns the floor along the side
/// walls and the end, so the shell keeps its detail on the doors, the trims and above ~1.9 m.
/// </remarks>
internal sealed class TutorialHallway
{
    public static readonly HallwayLayout Layout = new(new Vector3(100f, 0f, -60f), 3f, 14f, 2.7f);

    private const float Thickness = 0.3f;    // walls, floor and ceiling
    private const float DoorWidth = 0.9f;
    private const float DoorHeight = 2.05f;
    private const float Casing = 0.085f;     // door trim width on the wall
    private const float LeftDoorAt = 4.2f;   // d of the closed side door
    private const float RightDoorAt = 8.5f;  // d of the boarded-up side door
    private const float SignWidth = 2f;      // fits "THIS IS THE BATTERY" without scrolling
    private const float SignHeight = 0.5f;
    private const float SignBottom = 1.95f;  // high enough not to fill the view at the table
    private const float SignTilt = 10f;      // degrees the face leans down toward the player

    // Where the ceiling came down (d, then x) and the wall plaster next to it fell off (d, then y), both showing lath,
    // plus an older hole above the coat hooks by the entrance (x, then y).
    private static readonly Opening CeilingHole = new(9.35f, 10.6f, -0.95f, -0.3f, 0.04f);
    private static readonly Opening WallHole = new(10.15f, 10.85f, 1.95f, 2.38f, 0.04f);
    private static readonly Opening EntranceHole = new(0.72f, 1.28f, 1.95f, 2.42f, 0.04f);
    private static readonly Opening Vent = new(6.3f, 6.7f, 2.02f, 2.26f, 0.09f);

    /// <summary>The walls as seen from inside: u runs along the wall (d on the sides, x on the ends).</summary>
    private enum Face { Left, Right, Entrance, End }

    /// <summary>A hole in a wall or the ceiling, set back <see cref="Depth"/> from its face (through if that's the full thickness).</summary>
    private readonly record struct Opening(float U0, float U1, float V0, float V1, float Depth);

    private readonly GraphicsDevice device;
    private readonly HallwayLayout layout;
    private readonly Entity root = new("Tutorial Hallway");
    private readonly Random random = new(1234);
    private readonly LedSign sign;
    private readonly LedRing ring;
    private readonly List<(Entity Pivot, float Phase)> pendants = new();
    private readonly Material wall, ceiling, darkWood, paintedPlanks, pineDoor, weatheredPlanks, lath, plaster;
    private readonly Material rustyMetal, rustyWhiteMetal, greenMetal, hollow, bakelite, cord, deadGlass, waterFill, waterEdge;
    private float time;

    /// <summary>Where the player's feet start (the entrance end), looking down the hallway (yaw 0).</summary>
    public Vector3 SpawnPosition { get; }
    /// <summary>Bottom center of the battery standing on the table.</summary>
    public Vector3 BatteryPosition { get; }
    public Quaternion BatteryRotation { get; }

    private float Half => layout.Width * 0.5f;

    public TutorialHallway(Scene scene, ContentManager content, GraphicsDevice device, GraphicsContext graphics)
    {
        this.device = device;
        layout = Layout;

        Material Props(string name) => content.Load<Material>("Materials/Props/" + name);
        wall = content.Load<Material>("Materials/Room/RoomWall");
        ceiling = Props("WornPlaster"); // grimier and darker than the room's white stucco
        darkWood = Props("DarkWood");
        paintedPlanks = Props("PaintedPlanks");
        pineDoor = Props("PineDoor");
        weatheredPlanks = Props("WeatheredPlanks");
        lath = Props("WeatheredPlanks");
        plaster = Props("WornPlaster");
        rustyMetal = Props("RustyMetal");
        rustyWhiteMetal = Props("RustyWhiteMetal");
        greenMetal = Props("GreenPaintedMetal");
        hollow = Matte(new Color4(0.012f, 0.011f, 0.01f, 1f));
        waterFill = Stain(new Color4(0.34f, 0.22f, 0.08f, 1f), 0.3f);
        waterEdge = Stain(new Color4(0.13f, 0.08f, 0.03f, 1f), 0.5f);
        bakelite = Matte(new Color4(0.09f, 0.05f, 0.03f, 1f));
        cord = Matte(new Color4(0.03f, 0.028f, 0.026f, 1f));
        deadGlass = Matte(new Color4(0.45f, 0.43f, 0.39f, 1f));

        BuildShell(content.Load<Material>("Materials/Room/RoomFloor"));
        BuildTrim();
        Door(Face.Entrance, 0f, boarded: false);
        Door(Face.Left, LeftDoorAt, boarded: false);
        Door(Face.Right, RightDoorAt, boarded: true);
        BuildCeilingDetail();
        BuildPipes();
        BuildWiring();
        BuildDamage();

        TutorialProps.Build(root, content, device, layout, out var batteryPosition, out var batteryRotation);
        BatteryPosition = batteryPosition;
        BatteryRotation = batteryRotation;
        SpawnPosition = At(0f, 0.1f, 1.2f);

        var foot = BatteryFoot(content.Load<Model>("Models/Props/Battery").BoundingBox, batteryPosition, batteryRotation);
        sign = BuildSign(graphics, foot);
        ring = new LedRing(device, 0.05f);
        ring.Entity.Transform.Position = foot;
        root.AddChild(ring.Entity);

        scene.Entities.Add(root);
    }

    /// <summary>Shows the current pick-up key on the sign.</summary>
    public void SetPickUpKey(string keyName) => sign.SetLines("THIS IS THE BATTERY", $"GRAB IT WITH {keyName.ToUpperInvariant()}");

    /// <summary>Animations (the sign, the dead bulbs swaying in a draft); call every frame while the tutorial runs.</summary>
    public void Update(float dt)
    {
        time += dt;
        sign.Update(dt);
        ring.Update(dt);
        foreach (var (pivot, phase) in pendants)
        {
            pivot.Transform.Rotation = Quaternion.RotationX(0.035f * MathF.Sin(time * 1.3f + phase))
                                       * Quaternion.RotationZ(0.022f * MathF.Sin(time * 0.83f + phase * 1.7f));
        }
    }

    // ---- Shell ----

    /// <summary>Floor, ceiling and walls: thick solid boxes overlapping at the corners, so nothing can be seen or walked out of.</summary>
    private void BuildShell(Material floor)
    {
        var length = layout.Length;
        // Turned a quarter so the floorboards run down the hallway.
        root.AddChild(LevelBuilder.Box(device, "Floor", At(0f, -Thickness * 0.5f, length * 0.5f),
            new Vector3(length + 2f * Thickness, Thickness, layout.Width + 2f * Thickness), floor, 2f,
            rotation: Quaternion.RotationY(MathUtil.PiOverTwo)));

        WallFace(Face.Entrance, -Half - Thickness, Half + Thickness, DoorOpening(0f), EntranceHole);
        WallFace(Face.End, -Half - Thickness, Half + Thickness);
        WallFace(Face.Left, 0f, length, DoorOpening(LeftDoorAt), Vent, WallHole);
        WallFace(Face.Right, 0f, length, DoorOpening(RightDoorAt));
        Solid(new[] { CeilingHole }, -Thickness, length + Thickness, -Half - Thickness, Half + Thickness, (u0, u1, v0, v1, inset) =>
            Block("Ceiling", v0, v1, layout.Height + inset, layout.Height + Thickness, u0, u1, inset > 0f ? hollow : ceiling, 1.5f, collider: true));
    }

    private static Opening DoorOpening(float u) => new(u - DoorWidth * 0.5f, u + DoorWidth * 0.5f, 0f, DoorHeight, Thickness);

    private void WallFace(Face face, float u0, float u1, params Opening[] openings) =>
        Solid(openings, u0, u1, 0f, layout.Height, (a, b, c, d, inset) =>
            Part(face, $"Wall {face}", a, b, c, d, -Thickness, -inset, inset > 0f ? hollow : wall, 2.5f, collider: true));

    /// <summary>
    /// Splits a slab spanning u0..u1, v0..v1 around its openings (sorted along u, never overlapping) into boxes;
    /// <paramref name="part"/> gets each box and how far its face is set back (0 for the slab itself, else the hollow
    /// behind a shallow opening).
    /// </summary>
    private static void Solid(Opening[] openings, float u0, float u1, float v0, float v1, Action<float, float, float, float, float> part)
    {
        var cursor = u0;
        foreach (var o in openings.OrderBy(o => o.U0))
        {
            if (o.U0 > cursor) part(cursor, o.U0, v0, v1, 0f);
            if (o.V0 > v0) part(o.U0, o.U1, v0, o.V0, 0f);
            if (o.V1 < v1) part(o.U0, o.U1, o.V1, v1, 0f);
            if (o.Depth < Thickness) part(o.U0, o.U1, o.V0, o.V1, o.Depth);
            cursor = o.U1;
        }
        if (u1 > cursor) part(cursor, u1, v0, v1, 0f);
    }

    /// <summary>Wainscot, chair rail, baseboard and crown molding around the hallway, broken by the door casings.</summary>
    private void BuildTrim()
    {
        var doorSpan = DoorWidth * 0.5f + Casing;
        var walls = new[]
        {
            (Face.Entrance, new[] { -doorSpan, doorSpan }),
            (Face.End, Array.Empty<float>()),
            (Face.Left, new[] { LeftDoorAt - doorSpan, LeftDoorAt + doorSpan }),
            (Face.Right, new[] { RightDoorAt - doorSpan, RightDoorAt + doorSpan }),
        };
        foreach (var (face, door) in walls)
        {
            Run(face, door, "Wainscot", 0f, 0.9f, 0.012f, paintedPlanks, 1.5f);
            Run(face, door, "Chair Rail", 0.88f, 0.93f, 0.022f, darkWood, 0.6f);
            Run(face, door, "Chair Rail Cap", 0.925f, 0.942f, 0.03f, darkWood, 0.6f);
            Run(face, door, "Baseboard", 0f, 0.14f, 0.025f, darkWood, 0.6f);
            Run(face, door, "Baseboard Cap", 0.13f, 0.152f, 0.03f, darkWood, 0.6f);
            Run(face, Array.Empty<float>(), "Crown", 2.6f, layout.Height, 0.018f, darkWood, 0.6f);
            Run(face, Array.Empty<float>(), "Crown Lip", layout.Height - 0.07f, layout.Height, 0.034f, darkWood, 0.6f);
        }
    }

    /// <summary>
    /// A trim strip <paramref name="depth"/> deep along a whole wall except the span in <paramref name="gap"/> (empty or
    /// start, end). The side walls' strips stop at the end walls' strips of the same depth, so no faces coincide.
    /// </summary>
    private void Run(Face face, float[] gap, string name, float y0, float y1, float depth, Material material, float tile)
    {
        var sides = face is Face.Left or Face.Right;
        var start = sides ? depth : -Half;
        var end = sides ? layout.Length - depth : Half;
        if (gap.Length == 0)
        {
            Part(face, name, start, end, y0, y1, 0f, depth, material, tile);
            return;
        }
        Part(face, name, start, gap[0], y0, y1, 0f, depth, material, tile);
        Part(face, name, gap[1], end, y0, y1, 0f, depth, material, tile);
    }

    // ---- Doors ----

    /// <summary>
    /// A closed old door in the wall opening at <paramref name="u"/>: jambs, casing, a solid slab with its hardware, and
    /// planks nailed across when <paramref name="boarded"/>.
    /// </summary>
    private void Door(Face face, float u, bool boarded)
    {
        // Door space: origin at the opening's bottom center on the wall face, +Z into the hallway, +X to the right.
        var door = new Entity(boarded ? "Boarded Door" : "Door")
        {
            Transform = { Position = FacePoint(face, u, 0f, 0f), Rotation = FaceRotation(face) },
        };
        root.AddChild(door);
        const float w = DoorWidth * 0.5f, h = DoorHeight, jamb = 0.02f;

        Local(door, "Jamb", -w, -w + jamb, 0f, h, -Thickness, 0f, darkWood, vertical: true);
        Local(door, "Jamb", w - jamb, w, 0f, h, -Thickness, 0f, darkWood, vertical: true);
        Local(door, "Head Jamb", -w, w, h - jamb, h, -Thickness, 0f, darkWood);
        Local(door, "Threshold", -w, w, 0f, 0.015f, -Thickness, 0.014f, darkWood);
        Local(door, "Stop", -w + jamb, -w + jamb + 0.014f, 0.015f, h - jamb, -0.03f, -0.012f, darkWood, vertical: true);
        Local(door, "Stop", w - jamb - 0.014f, w - jamb, 0.015f, h - jamb, -0.03f, -0.012f, darkWood, vertical: true);
        Local(door, "Stop", -w + jamb, w - jamb, h - jamb - 0.014f, h - jamb, -0.03f, -0.012f, darkWood);
        Local(door, "Casing", -w - Casing, -w + 0.005f, 0f, h + Casing, 0f, 0.022f, darkWood, vertical: true);
        Local(door, "Casing", w - 0.005f, w + Casing, 0f, h + Casing, 0f, 0.022f, darkWood, vertical: true);
        Local(door, "Head Casing", -w - Casing - 0.01f, w + Casing + 0.01f, h - 0.005f, h + 0.1f, 0f, 0.028f, darkWood);
        Local(door, "Head Cap", -w - Casing - 0.025f, w + Casing + 0.025f, h + 0.1f, h + 0.122f, 0f, 0.04f, darkWood);
        Local(door, "Plinth", -w - Casing - 0.004f, -w + 0.005f, 0f, 0.17f, 0f, 0.034f, darkWood);
        Local(door, "Plinth", w - 0.005f, w + Casing + 0.004f, 0f, 0.17f, 0f, 0.034f, darkWood);

        // The slab fills the opening between the jambs, set 3 cm back; its texture places the boards' rail at mid height.
        var slabSize = new Vector3(2f * (w - jamb), h - jamb - 0.015f, 0.045f);
        var slab = new Entity("Door Slab") { Transform = { Position = new Vector3(0f, 0.015f + slabSize.Y * 0.5f, -0.0525f) } };
        slab.Add(new ModelComponent(LevelBuilder.BoxModel(device, slabSize, pineDoor, 0.95f, new Vector3(0.4465f, -0.96f, 0f))));
        LevelBuilder.AddBoxCollider(slab, slabSize, Vector3.Zero);
        door.AddChild(slab);
        Local(door, "Top Rail", -w + jamb, w - jamb, h - 0.2f, h - 0.07f, -0.03f, -0.02f, pineDoor, 0.95f);
        Local(door, "Bottom Rail", -w + jamb, w - jamb, 0.1f, 0.26f, -0.03f, -0.02f, pineDoor, 0.95f);

        // Hardware: hinges on the left edge, knob and keyhole plate on the right.
        for (var i = 0; i < 3; i++)
        {
            var y = 0.25f + i * 0.78f;
            Local(door, "Hinge", -w + jamb, -w + jamb + 0.036f, y - 0.05f, y + 0.05f, -0.03f, -0.026f, rustyMetal);
            Shape("Hinge Knuckle", Cylinder(0.007f, 0.1f, rustyMetal, 0.2f), new Vector3(-w + jamb + 0.002f, y, -0.026f), Quaternion.Identity, door);
        }
        var knobX = w - jamb - 0.075f;
        Rod("Rose", new Vector3(knobX, 0.95f, -0.03f), new Vector3(knobX, 0.95f, -0.021f), 0.028f, rustyMetal, door);
        Rod("Spindle", new Vector3(knobX, 0.95f, -0.021f), new Vector3(knobX, 0.95f, 0.025f), 0.008f, rustyMetal, door);
        Shape("Knob", Sphere(0.027f, rustyMetal, 0.2f), new Vector3(knobX, 0.95f, 0.042f), Quaternion.Identity, door, new Vector3(1f, 1f, 0.8f));
        Local(door, "Key Plate", knobX - 0.017f, knobX + 0.017f, 0.79f, 0.88f, -0.03f, -0.025f, rustyMetal);
        Local(door, "Keyhole", knobX - 0.004f, knobX + 0.004f, 0.815f, 0.84f, -0.025f, -0.0242f, hollow);

        if (!boarded) return;
        // Planks nailed across the frame, overlapping the wall on both sides, and one brace across them.
        var planks = new[] { (0.55f, 3f), (1.22f, -4f), (1.86f, 2f) };
        foreach (var (y, degrees) in planks)
        {
            var tilt = Quaternion.RotationZ(MathUtil.DegreesToRadians(degrees));
            Plank(door, new Vector3(0f, y, 0.0345f), new Vector3(1.32f, 0.15f, 0.025f), tilt);
        }
        var brace = Quaternion.RotationZ(MathF.Atan2(1.86f - 0.55f, 0.9f));
        Plank(door, new Vector3(0f, 1.2f, 0.059f), new Vector3(1.5f, 0.13f, 0.024f), brace);
    }

    /// <summary>A rough plank with a pair of nails at each end.</summary>
    private void Plank(Entity door, Vector3 center, Vector3 size, Quaternion rotation)
    {
        var plank = LevelBuilder.Box(device, "Plank", center, size, weatheredPlanks, 1f, collider: false, rotation: rotation);
        door.AddChild(plank);
        foreach (var x in new[] { -0.5f, 0.5f })
        foreach (var y in new[] { -0.3f, 0.3f })
        {
            var nail = new Vector3(x * size.X - MathF.Sign(x) * 0.04f, y * size.Y, size.Z * 0.5f + 0.002f);
            plank.AddChild(LevelBuilder.Box(device, "Nail", nail, new Vector3(0.011f, 0.011f, 0.004f), rustyMetal, collider: false));
        }
    }

    // ---- Ceiling ----

    /// <summary>Exposed beams and two dead bulbs hanging on their cords.</summary>
    private void BuildCeilingDetail()
    {
        for (var d = 1f; d < layout.Length; d += 2f)
            Block("Beam", -Half, Half, layout.Height - 0.16f, layout.Height, d - 0.07f, d + 0.07f, darkWood, 0.6f);
        Pendant(4f, 0.45f, broken: false, phase: 0f);
        Pendant(8f, 0.55f, broken: true, phase: 2.1f);
    }

    /// <summary>A ceiling rose and a bulb on a cord; the cord and bulb sway in <see cref="Update"/>.</summary>
    private void Pendant(float d, float cordLength, bool broken, float phase)
    {
        var top = At(0f, layout.Height, d);
        Shape("Ceiling Rose", Cylinder(0.05f, 0.022f, bakelite, 0.3f), top - new Vector3(0f, 0.011f, 0f), Quaternion.Identity);
        var pivot = new Entity(broken ? "Broken Bulb" : "Dead Bulb") { Transform = { Position = top } };
        root.AddChild(pivot);
        Rod("Cord", new Vector3(0f, -0.02f, 0f), new Vector3(0f, -0.022f - cordLength, 0f), 0.0035f, cord, pivot);
        var y = -0.022f - cordLength;
        Shape("Socket", Cylinder(0.017f, 0.065f, bakelite, 0.3f), new Vector3(0f, y - 0.0325f, 0f), Quaternion.Identity, pivot);
        Shape("Socket Ring", Cylinder(0.021f, 0.012f, bakelite, 0.3f), new Vector3(0f, y - 0.059f, 0f), Quaternion.Identity, pivot);
        Shape("Bulb Base", Cylinder(0.0125f, 0.022f, rustyWhiteMetal, 0.2f), new Vector3(0f, y - 0.075f, 0f), Quaternion.Identity, pivot);
        if (broken)
        {
            // Jagged bits of glass still in the base.
            for (var i = 0; i < 4; i++)
            {
                var angle = i * MathUtil.PiOverTwo + 0.4f;
                var shard = Quaternion.RotationY(angle) * Quaternion.RotationZ(0.25f + 0.15f * i);
                Shape("Glass Shard", Box(new Vector3(0.012f, 0.018f + 0.006f * i, 0.0015f), deadGlass),
                    new Vector3(0.009f * MathF.Cos(angle), y - 0.092f, 0.009f * MathF.Sin(angle)), shard, pivot);
            }
        }
        else
        {
            Shape("Bulb Neck", Cylinder(0.016f, 0.02f, deadGlass, 0.2f), new Vector3(0f, y - 0.094f, 0f), Quaternion.Identity, pivot);
            Shape("Bulb", Sphere(0.032f, deadGlass, 0.2f), new Vector3(0f, y - 0.128f, 0f), Quaternion.Identity, pivot, new Vector3(1f, 1.15f, 1f));
        }
        pendants.Add((pivot, phase));
    }

    // ---- Pipes and wiring ----

    /// <summary>A rusty water pipe and a painted one along the right wall under the ceiling, on wall brackets.</summary>
    private void BuildPipes()
    {
        var length = layout.Length;
        const float yA = 2.38f, rA = 0.032f, nA = 0.075f;
        const float yB = 2.22f, rB = 0.022f, nB = 0.06f;
        Rod("Pipe", FacePoint(Face.Right, -0.1f, yA, nA), FacePoint(Face.Right, length - nA, yA, nA), rA, rustyMetal);
        Rod("Pipe", FacePoint(Face.Right, -0.1f, yB, nB), FacePoint(Face.Right, length + 0.1f, yB, nB), rB, rustyWhiteMetal);

        // Pipe A turns down in the far corner into the floor, through a valve.
        var corner = FacePoint(Face.Right, length - nA, 0f, nA);
        Shape("Elbow", Sphere(rA + 0.006f, rustyMetal, 0.3f), corner + new Vector3(0f, yA, 0f), Quaternion.Identity);
        Rod("Pipe", corner + new Vector3(0f, yA, 0f), corner - new Vector3(0f, 0.05f, 0f), rA, rustyMetal);
        Rod("Floor Collar", corner, corner + new Vector3(0f, 0.014f, 0f), rA + 0.03f, rustyMetal);
        var valve = corner + new Vector3(0f, 1.25f, 0f);
        var outward = Vector3.Normalize(new Vector3(-1f, 0f, 1f)); // out of the corner, into the hallway
        Shape("Valve", Sphere(0.05f, rustyMetal, 0.3f), valve, Quaternion.Identity, scale: new Vector3(1f, 1.2f, 1f));
        Rod("Valve Stem", valve, valve + outward * 0.11f, 0.012f, rustyMetal);
        var wheel = valve + outward * 0.11f;
        var facing = Quaternion.BetweenDirections(Vector3.UnitZ, outward);
        Shape("Valve Wheel", Torus(0.08f, 0.008f, rustyMetal, 0.3f), wheel, facing);
        foreach (var spoke in new[] { Vector3.UnitX, Vector3.UnitY })
        {
            var arm = Vector3.Transform(spoke, facing) * 0.078f;
            Rod("Spoke", wheel - arm, wheel + arm, 0.004f, rustyMetal);
        }

        foreach (var (y, r, n, material) in new[] { (yA, rA, nA, rustyMetal), (yB, rB, nB, rustyWhiteMetal) })
        {
            Rod("Wall Collar", FacePoint(Face.Right, 0f, y, n), FacePoint(Face.Right, 0.012f, y, n), r + 0.018f, material);
            for (var u = 3.2f; u < length - 0.5f; u += 3.2f)
                Rod("Coupling", FacePoint(Face.Right, u - 0.035f, y, n), FacePoint(Face.Right, u + 0.035f, y, n), r * 1.25f, material);
        }
        Rod("Wall Collar", FacePoint(Face.Right, length - 0.012f, yB, nB), FacePoint(Face.Right, length, yB, nB), rB + 0.018f, rustyWhiteMetal);

        for (var u = 0.8f; u < length - 0.4f; u += 1.6f)
        {
            Part(Face.Right, "Bracket Plate", u - 0.025f, u + 0.025f, yB - 0.04f, yA + 0.05f, 0f, 0.006f, rustyMetal);
            foreach (var (y, r, n) in new[] { (yA, rA, nA), (yB, rB, nB) })
            {
                Part(Face.Right, "Bracket Arm", u - 0.012f, u + 0.012f, y - r - 0.012f, y - r, 0f, n, rustyMetal);
                Rod("Pipe Strap", FacePoint(Face.Right, u - 0.013f, y, n), FacePoint(Face.Right, u + 0.013f, y, n), r + 0.004f, rustyMetal);
            }
        }
    }

    /// <summary>
    /// Old surface wiring: a fuse box by the entrance door, conduit along the left wall with junction boxes, branches
    /// across the ceiling to the bulbs, a switch and an outlet.
    /// </summary>
    private void BuildWiring()
    {
        const float y = 2.47f, n = 0.05f, r = 0.011f;
        var length = layout.Length;

        // Fuse box on the entrance wall, in the corner with the left wall where the conduit runs.
        Part(Face.Entrance, "Fuse Box", -1.28f, -0.98f, 1.5f, 1.92f, 0f, 0.11f, greenMetal, 0.5f);
        Part(Face.Entrance, "Fuse Box Lid", -1.265f, -0.995f, 1.515f, 1.905f, 0.11f, 0.116f, greenMetal, 0.5f);
        Part(Face.Entrance, "Fuse Box Latch", -1.015f, -1.003f, 1.68f, 1.74f, 0.116f, 0.13f, rustyMetal);
        Part(Face.Entrance, "Fuse Box Label", -1.2f, -1.07f, 1.82f, 1.865f, 0.116f, 0.118f, plaster, 0.3f);
        var riser = FacePoint(Face.Entrance, -1.13f, y, n);
        Rod("Conduit", FacePoint(Face.Entrance, -1.13f, 1.92f, n), riser, r, rustyWhiteMetal);
        var corner = At(-Half + n, y, n);
        Rod("Conduit", riser, corner, r, rustyWhiteMetal);
        Shape("Conduit Elbow", Sphere(r + 0.004f, rustyWhiteMetal, 0.2f), riser, Quaternion.Identity);
        Shape("Conduit Elbow", Sphere(r + 0.004f, rustyWhiteMetal, 0.2f), corner, Quaternion.Identity);
        Rod("Conduit", corner, FacePoint(Face.Left, length + 0.05f, y, n), r, rustyWhiteMetal);

        var boxes = new[] { 0.6f, 4f, 8f };
        foreach (var u in boxes)
        {
            Part(Face.Left, "Junction Box", u - 0.05f, u + 0.05f, y - 0.05f, y + 0.05f, 0f, 0.072f, rustyWhiteMetal, 0.3f);
            Part(Face.Left, "Junction Box Cover", u - 0.054f, u + 0.054f, y - 0.054f, y + 0.054f, 0.072f, 0.077f, rustyMetal, 0.3f);
        }
        for (var u = 1f; u < length; u += 1f)
        {
            if (boxes.Any(b => MathF.Abs(b - u) < 0.2f)) continue;
            Part(Face.Left, "Conduit Strap", u - 0.008f, u + 0.008f, y - 0.016f, y + 0.016f, 0f, n + 0.014f, rustyMetal);
        }
        Part(Face.Entrance, "Conduit Strap", -1.138f, -1.122f, 2.15f, 2.182f, 0f, n + 0.014f, rustyMetal);

        // Branches up the wall and across the ceiling to the two bulbs.
        foreach (var d in boxes.Skip(1))
        {
            var up = FacePoint(Face.Left, d, layout.Height - 0.02f, n);
            Rod("Conduit", FacePoint(Face.Left, d, y + 0.05f, n), up, r, rustyWhiteMetal);
            Shape("Conduit Elbow", Sphere(r + 0.004f, rustyWhiteMetal, 0.2f), up, Quaternion.Identity);
            Rod("Conduit", up, At(-0.048f, layout.Height - 0.02f, d), r, rustyWhiteMetal);
            Block("Conduit Strap", -0.9f, -0.884f, layout.Height - 0.034f, layout.Height, d - 0.016f, d + 0.016f, rustyMetal);
        }

        // Light switch by the entrance, fed down from the first junction box.
        Rod("Conduit", FacePoint(Face.Left, 0.6f, y - 0.05f, n), FacePoint(Face.Left, 0.6f, 1.36f, n), r, rustyWhiteMetal);
        Part(Face.Left, "Switch Box", 0.565f, 0.635f, 1.24f, 1.36f, 0f, 0.065f, rustyWhiteMetal, 0.3f);
        Part(Face.Left, "Switch Plate", 0.572f, 0.628f, 1.255f, 1.345f, 0.065f, 0.068f, bakelite, 0.3f);
        var lever = LevelBuilder.Box(device, "Switch Lever", FacePoint(Face.Left, 0.6f, 1.31f, 0.078f), new Vector3(0.022f, 0.01f, 0.012f),
            bakelite, collider: false, rotation: Quaternion.RotationZ(0.45f)); // flipped up
        root.AddChild(lever);

        // Outlet low on the right wall, near the entrance.
        Part(Face.Right, "Outlet Box", 0.665f, 0.735f, 0.29f, 0.41f, 0f, 0.045f, rustyWhiteMetal, 0.3f);
        Part(Face.Right, "Outlet Plate", 0.672f, 0.728f, 0.3f, 0.4f, 0.045f, 0.049f, bakelite, 0.3f);
        foreach (var socket in new[] { 0.325f, 0.375f })
        foreach (var u in new[] { 0.69f, 0.71f })
            Part(Face.Right, "Outlet Slot", u - 0.002f, u + 0.002f, socket - 0.007f, socket + 0.007f, 0.049f, 0.0498f, hollow);

        // Coat hooks on the entrance wall, on the other side of the door.
        Part(Face.Entrance, "Coat Rail", 0.75f, 1.3f, 1.62f, 1.72f, 0f, 0.022f, darkWood, 0.6f);
        foreach (var u in new[] { 0.85f, 1.025f, 1.2f })
        {
            Rod("Coat Hook", FacePoint(Face.Entrance, u, 1.66f, 0.02f), FacePoint(Face.Entrance, u, 1.66f, 0.075f), 0.005f, rustyMetal);
            Rod("Coat Hook", FacePoint(Face.Entrance, u, 1.658f, 0.075f), FacePoint(Face.Entrance, u, 1.7f, 0.082f), 0.005f, rustyMetal);
        }
    }

    // ---- Damage ----

    /// <summary>
    /// Neglect: lath behind the fallen ceiling and wall plaster, a loose piece of ceiling hanging down, plaster debris
    /// under it, water stains, soot over the vent and bare plaster where the paint came off.
    /// </summary>
    private void BuildDamage()
    {
        var h = layout.Height;

        LathHole(Face.Left, WallHole);
        LathHole(Face.Entrance, EntranceHole);

        // Ceiling hole: laths across the beams, i.e. along the hallway, the same broken edge and plaster keys.
        for (var x = CeilingHole.V0 + 0.008f; x + 0.032f < CeilingHole.V1; x += 0.044f)
            Laths(CeilingHole.U0, CeilingHole.U1, (d0, d1) => Block("Lath", x, x + 0.032f, h + CeilingHole.Depth - 0.012f, h + CeilingHole.Depth, d0, d1, lath, 0.5f));
        BrokenEdge(CeilingHole, (d0, d1, x0, x1) => Block("Plaster Edge", x0, x1, h, h + 0.028f, d0, d1, ceiling, 1.5f));
        for (var i = 0; i < 12; i++)
        {
            var d = R(CeilingHole.U0 + 0.04f, CeilingHole.U1 - 0.09f);
            var x = CeilingHole.V0 + 0.04f + 0.044f * random.Next(0, 13);
            Block("Plaster Key", x - 0.001f, x + 0.013f, h + 0.025f, h + 0.04f, d, d + R(0.02f, 0.05f), plaster, 0.3f);
        }

        // The piece of ceiling that came loose, still hanging from the hole's near edge, its plaster facing whoever comes down the hallway.
        var flap = new Entity("Hanging Plaster")
        {
            Transform =
            {
                Position = At((CeilingHole.V0 + CeilingHole.V1) * 0.5f, h - 0.002f, CeilingHole.U0 + 0.02f),
                Rotation = Quaternion.RotationX(-0.75f),
            },
        };
        root.AddChild(flap);
        var flapWidth = CeilingHole.V1 - CeilingHole.V0 - 0.1f;
        Local(flap, "Plaster", -flapWidth * 0.5f, flapWidth * 0.5f, -0.022f, 0f, -0.46f, 0f, ceiling, 1.5f);
        for (var x = -flapWidth * 0.5f + 0.02f; x < flapWidth * 0.5f - 0.03f; x += 0.044f)
            Local(flap, "Lath", x, x + 0.03f, 0f, 0.011f, -0.43f - 0.02f * MathF.Sin(x * 40f), -0.01f, lath, 0.5f);

        // Debris on the floor under the hole, kept in the walkway between the furniture.
        for (var i = 0; i < 14; i++)
        {
            var size = new Vector3(R(0.03f, 0.1f), R(0.008f, 0.02f), R(0.03f, 0.08f));
            var position = At(R(-0.85f, -0.35f), size.Y * 0.4f, R(9.4f, 10.5f));
            var rotation = Quaternion.RotationY(R(0f, MathUtil.TwoPi)) * Quaternion.RotationX(R(-0.2f, 0.2f));
            root.AddChild(LevelBuilder.Box(device, "Plaster Chunk", position, size, i % 3 == 0 ? wall : ceiling, 0.5f, collider: false, rotation: rotation));
        }
        foreach (var (x, d, yaw) in new[] { (-0.55f, 9.7f, 0.4f), (-0.7f, 10.25f, -1.1f) })
        {
            root.AddChild(LevelBuilder.Box(device, "Broken Lath", At(x, 0.006f, d), new Vector3(0.03f, 0.012f, R(0.2f, 0.34f)), lath, 0.5f,
                collider: false, rotation: Quaternion.RotationY(yaw)));
        }

        // Vent: a rusty grille with louvers over the hollow in the wall.
        var vent = (u0: Vent.U0, u1: Vent.U1, y0: Vent.V0, y1: Vent.V1);
        Part(Face.Left, "Vent Frame", vent.u0 - 0.02f, vent.u1 + 0.02f, vent.y1, vent.y1 + 0.02f, 0f, 0.012f, rustyWhiteMetal, 0.3f);
        Part(Face.Left, "Vent Frame", vent.u0 - 0.02f, vent.u1 + 0.02f, vent.y0 - 0.02f, vent.y0, 0f, 0.012f, rustyWhiteMetal, 0.3f);
        Part(Face.Left, "Vent Frame", vent.u0 - 0.02f, vent.u0, vent.y0, vent.y1, 0f, 0.012f, rustyWhiteMetal, 0.3f);
        Part(Face.Left, "Vent Frame", vent.u1, vent.u1 + 0.02f, vent.y0, vent.y1, 0f, 0.012f, rustyWhiteMetal, 0.3f);
        for (var y = vent.y0 + 0.025f; y < vent.y1 - 0.01f; y += 0.04f)
        {
            // The left wall faces +X; the louvers lean with their outer edge down.
            var louver = LevelBuilder.Box(device, "Vent Louver", FacePoint(Face.Left, (vent.u0 + vent.u1) * 0.5f, y, -0.012f),
                new Vector3(0.04f, 0.004f, vent.u1 - vent.u0), rustyWhiteMetal, 0.3f, collider: false,
                rotation: Quaternion.RotationZ(-0.7f));
            root.AddChild(louver);
        }

        // Water stains: a tan fill with a darker tide line, transparent and just off the surfaces; soot over the vent.
        var ceilingFacing = Quaternion.RotationX(MathUtil.PiOverTwo); // patch faces down
        var holeCenter = At((CeilingHole.V0 + CeilingHole.V1) * 0.5f, h - 0.002f, (CeilingHole.U0 + CeilingHole.U1) * 0.5f);
        WaterStain(holeCenter, ceilingFacing, 1.1f, 1.6f, 0f, 11, new Vector3(0.48f, 1f, 1f)); // around the hole, never over it
        WaterStain(FacePoint(Face.Left, 9.65f, 2.4f, 0.002f), FaceRotation(Face.Left), 0f, 0.22f, 2.6f, 13);
        WaterStain(FacePoint(Face.Right, 6.4f, 2.08f, 0.002f), FaceRotation(Face.Right), 0f, 0.17f, 3.2f, 14);
        WaterStain(FacePoint(Face.End, 1.22f, 2.38f, 0.002f), FaceRotation(Face.End), 0f, 0.18f, 2.2f, 15); // behind the corner pipe
        var soot = Stain(new Color4(0.02f, 0.018f, 0.016f, 1f), 0.45f);
        Shape("Soot", Blob(0f, 0.1f, 0f, 16, soot), FacePoint(Face.Left, 6.5f, 2.44f, 0.002f), FaceRotation(Face.Left), scale: new Vector3(1.9f, 1f, 1f), shadows: false);

        // Bare plaster where the paint flaked off.
        Shape("Bare Plaster", Blob(0f, 0.2f, 0.4f, 17, plaster), FacePoint(Face.Right, 11.3f, 2.12f, 0.0015f), FaceRotation(Face.Right), shadows: false);
        Shape("Bare Plaster", Blob(0f, 0.17f, 0.3f, 18, plaster), FacePoint(Face.End, -1.0f, 2.32f, 0.0015f), FaceRotation(Face.End), shadows: false);
        Shape("Bare Plaster", Blob(0f, 0.2f, 0.5f, 19, plaster), FacePoint(Face.Right, 3f, 2.05f, 0.0015f), FaceRotation(Face.Right), shadows: false);
        Shape("Bare Plaster", Blob(0f, 0.12f, 0.2f, 20, plaster), FacePoint(Face.Left, 2.3f, 2.2f, 0.0015f), FaceRotation(Face.Left), shadows: false);
    }

    /// <summary>A hole in a wall's plaster showing the laths behind it, with a broken edge and plaster keys between them.</summary>
    private void LathHole(Face face, Opening hole)
    {
        for (var y = hole.V0 + 0.008f; y + 0.03f < hole.V1; y += 0.042f)
            Laths(hole.U0, hole.U1, (u0, u1) => Part(face, "Lath", u0, u1, y, y + 0.03f, -hole.Depth, -hole.Depth + 0.012f, lath, 0.5f));
        BrokenEdge(hole, (u0, u1, v0, v1) => Part(face, "Plaster Edge", u0, u1, v0, v1, -0.028f, 0f, wall, 2.5f));
        var gaps = (int)((hole.V1 - hole.V0 - 0.05f) / 0.042f);
        for (var i = 0; i < 8; i++)
        {
            var u = R(hole.U0 + 0.04f, hole.U1 - 0.09f);
            var y = hole.V0 + 0.038f + 0.042f * random.Next(0, gaps);
            Part(face, "Plaster Key", u, u + R(0.02f, 0.05f), y - 0.001f, y + 0.013f, -0.04f, -0.025f, plaster, 0.3f);
        }
    }

    /// <summary>A water stain: a tan patch (a ring with an <paramref name="inner"/> radius) and a darker tide line at its edge.</summary>
    private void WaterStain(Vector3 position, Quaternion rotation, float inner, float outer, float drip, int seed, Vector3? scale = null)
    {
        Shape("Water Stain", Blob(inner, outer, drip, seed, waterFill), position, rotation, scale: scale, shadows: false);
        var front = Vector3.Transform(Vector3.UnitZ, rotation) * 0.0006f;
        Shape("Water Stain Edge", Blob(MathF.Max(inner, outer * 0.84f), outer, drip, seed, waterEdge), position + front, rotation, scale: scale, shadows: false);
    }

    /// <summary>Plaster broken off unevenly: teeth of random width and reach along each edge of <paramref name="hole"/>.</summary>
    private void BrokenEdge(Opening hole, Action<float, float, float, float> tooth)
    {
        for (var u = hole.U0; u < hole.U1 - 0.01f;)
        {
            var width = MathF.Min(R(0.03f, 0.12f), hole.U1 - u);
            var (low, high) = (R(-0.03f, 0.08f), R(-0.03f, 0.07f));
            if (low > 0.01f) tooth(u, u + width, hole.V0, hole.V0 + low);
            if (high > 0.01f) tooth(u, u + width, hole.V1 - high, hole.V1);
            u += width;
        }
        for (var v = hole.V0; v < hole.V1 - 0.01f;)
        {
            var width = MathF.Min(R(0.03f, 0.1f), hole.V1 - v);
            var (low, high) = (R(-0.03f, 0.08f), R(-0.03f, 0.08f));
            if (low > 0.01f) tooth(hole.U0, hole.U0 + low, v, v + width);
            if (high > 0.01f) tooth(hole.U1 - high, hole.U1, v, v + width);
            v += width;
        }
    }

    /// <summary>Lath strips over u0..u1: mostly whole, some broken off on one side or with a piece missing.</summary>
    private void Laths(float u0, float u1, Action<float, float> strip)
    {
        var roll = random.NextSingle();
        if (roll < 0.55f) strip(u0, u1);
        else if (roll < 0.75f) strip(u0, R(u0 + 0.15f, u1 - 0.1f));
        else if (roll < 0.9f) strip(R(u0 + 0.1f, u1 - 0.15f), u1);
        else
        {
            var gap = R(u0 + 0.15f, u1 - 0.25f);
            strip(u0, gap);
            strip(gap + 0.12f, u1);
        }
    }

    // ---- Sign and ring ----

    /// <summary>The battery's visual bottom center on the table: the model's origin isn't at its foot.</summary>
    private static Vector3 BatteryFoot(BoundingBox bounds, Vector3 position, Quaternion rotation)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var corner in bounds.GetCorners())
        {
            var p = Vector3.Transform(corner, rotation);
            min = Vector3.Min(min, p);
            max = Vector3.Max(max, p);
        }
        return position + new Vector3((min.X + max.X) * 0.5f, min.Y, (min.Z + max.Z) * 0.5f);
    }

    /// <summary>
    /// The LED sign, hung on short chains from the ceiling just in front of the end wall over the battery and leaning a
    /// little toward the player, its bottom edge just above head height so it never fills the view at the table.
    /// </summary>
    private LedSign BuildSign(GraphicsContext graphics, Vector3 battery)
    {
        var led = new LedSign(device, graphics, SignWidth, SignHeight);
        var tilt = Quaternion.RotationX(MathUtil.DegreesToRadians(SignTilt));
        // Above the battery across the hallway, but clear of the corner pipe on the right.
        var x = MathUtil.Clamp(battery.X - layout.Origin.X, -0.3f, 0.3f);
        var center = At(x, SignBottom + SignHeight * 0.5f, layout.Length - 0.2f);
        led.Entity.Transform.Position = center;
        led.Entity.Transform.Rotation = tilt;
        root.AddChild(led.Entity);

        var link = Torus(0.016f, 0.0035f, rustyMetal, 0.2f);
        var eye = Torus(0.012f, 0.004f, rustyMetal, 0.2f);
        foreach (var side in new[] { -1f, 1f })
        {
            // Eye bolt on the housing's top (the housing has a 3 cm border and its middle 4.5 cm behind the face).
            var hook = center + Vector3.Transform(new Vector3(side * (SignWidth * 0.5f - 0.2f), SignHeight * 0.5f + 0.03f + 0.012f, -0.045f), tilt);
            Shape("Eye Bolt", eye, hook, Quaternion.RotationY(MathUtil.PiOverTwo));
            var anchor = new Vector3(hook.X, layout.Origin.Y + layout.Height, hook.Z);
            Shape("Chain Plate", Cylinder(0.028f, 0.01f, rustyMetal, 0.2f), anchor - new Vector3(0f, 0.005f, 0f), Quaternion.Identity);
            Shape("Eye Bolt", eye, anchor - new Vector3(0f, 0.022f, 0f), Quaternion.Identity);
            const float pitch = 0.042f;
            var count = (int)MathF.Floor((anchor.Y - 0.03f - hook.Y) / pitch);
            for (var i = 0; i < count; i++)
            {
                var position = anchor - new Vector3(0f, 0.034f + 0.021f + i * pitch, 0f);
                var turn = i % 2 == 0 ? Quaternion.RotationY(MathUtil.PiOverTwo) : Quaternion.Identity;
                Shape("Chain Link", link, position, turn, scale: new Vector3(1f, 1.55f, 1f));
            }
        }
        return led;
    }

    // ---- Placement helpers ----

    private float R(float min, float max) => min + random.NextSingle() * (max - min);

    /// <summary>World position of a hallway point.</summary>
    private Vector3 At(float x, float y, float d) => layout.Origin + new Vector3(x, y, -d);

    /// <summary>World position <paramref name="n"/> meters out of a wall's face (negative: into the wall).</summary>
    private Vector3 FacePoint(Face face, float u, float y, float n) => face switch
    {
        Face.Left => At(-Half + n, y, u),
        Face.Right => At(Half - n, y, u),
        Face.Entrance => At(u, y, n),
        _ => At(u, y, layout.Length - n),
    };

    /// <summary>Turns +Z into the wall's inward normal (things on it face the hallway).</summary>
    private static Quaternion FaceRotation(Face face) => face switch
    {
        Face.Left => Quaternion.RotationY(MathUtil.PiOverTwo),
        Face.Right => Quaternion.RotationY(-MathUtil.PiOverTwo),
        Face.Entrance => Quaternion.RotationY(MathUtil.Pi),
        _ => Quaternion.Identity,
    };

    /// <summary>An axis-aligned box between two hallway corners (x, y, d), world-aligned texture.</summary>
    private Entity Block(string name, float x0, float x1, float y0, float y1, float d0, float d1, Material material, float tile = 1f, bool collider = false)
    {
        var center = At((x0 + x1) * 0.5f, (y0 + y1) * 0.5f, (d0 + d1) * 0.5f);
        var size = new Vector3(MathF.Abs(x1 - x0), MathF.Abs(y1 - y0), MathF.Abs(d1 - d0));
        var entity = LevelBuilder.Box(device, name, center, size, material, tile, collider);
        root.AddChild(entity);
        return entity;
    }

    /// <summary>A box on a wall: u along it, y up, n0..n1 out of its face.</summary>
    private Entity Part(Face face, string name, float u0, float u1, float y0, float y1, float n0, float n1, Material material, float tile = 1f, bool collider = false)
    {
        var half = Half;
        var length = layout.Length;
        return face switch
        {
            Face.Left => Block(name, -half + n0, -half + n1, y0, y1, u0, u1, material, tile, collider),
            Face.Right => Block(name, half - n1, half - n0, y0, y1, u0, u1, material, tile, collider),
            Face.Entrance => Block(name, u0, u1, y0, y1, n0, n1, material, tile, collider),
            _ => Block(name, u0, u1, y0, y1, length - n1, length - n0, material, tile, collider),
        };
    }

    /// <summary>
    /// A box in <paramref name="parent"/>'s space; <paramref name="vertical"/> turns its texture a quarter so wood grain
    /// runs up the uprights of a frame.
    /// </summary>
    private void Local(Entity parent, string name, float x0, float x1, float y0, float y1, float z0, float z1, Material material,
        float tile = 0.6f, bool collider = false, bool vertical = false)
    {
        var center = new Vector3((x0 + x1) * 0.5f, (y0 + y1) * 0.5f, (z0 + z1) * 0.5f);
        var size = new Vector3(x1 - x0, y1 - y0, z1 - z0);
        parent.AddChild(vertical
            ? LevelBuilder.Box(device, name, center, new Vector3(size.Y, size.X, size.Z), material, tile, collider, Quaternion.RotationZ(MathUtil.PiOverTwo))
            : LevelBuilder.Box(device, name, center, size, material, tile, collider));
    }

    private Entity Shape(string name, Model model, Vector3 position, Quaternion rotation, Entity parent = null, Vector3? scale = null, bool shadows = true)
    {
        var entity = new Entity(name) { Transform = { Position = position, Rotation = rotation, Scale = scale ?? Vector3.One } };
        entity.Add(new ModelComponent(model) { IsShadowCaster = shadows });
        (parent ?? root).AddChild(entity);
        return entity;
    }

    /// <summary>A round rod (pipe, conduit, cord) from <paramref name="a"/> to <paramref name="b"/>.</summary>
    private void Rod(string name, Vector3 a, Vector3 b, float radius, Material material, Entity parent = null)
    {
        var axis = b - a;
        var length = axis.Length();
        axis /= length;
        var rotation = Vector3.Dot(axis, Vector3.UnitY) < -0.999f ? Quaternion.Identity : Quaternion.BetweenDirections(Vector3.UnitY, axis);
        Shape(name, Cylinder(radius, length, material, 0.4f), (a + b) * 0.5f, rotation, parent);
    }

    // ---- Materials and meshes ----

    /// <summary>A flat, matte color: no specular at all, as the game's look wants.</summary>
    private Material Matte(Color4 color) => Material.New(device, new MaterialDescriptor
    {
        Attributes =
        {
            Diffuse = new MaterialDiffuseMapFeature(new ComputeColor(color)),
            DiffuseModel = new MaterialDiffuseLambertModelFeature(),
        },
    });

    /// <summary>A see-through matte color for stains, so the surface under it still shows.</summary>
    private Material Stain(Color4 color, float alpha) => Material.New(device, new MaterialDescriptor
    {
        Attributes =
        {
            Diffuse = new MaterialDiffuseMapFeature(new ComputeColor(color)),
            DiffuseModel = new MaterialDiffuseLambertModelFeature(),
            Transparency = new MaterialTransparencyBlendFeature { Alpha = new ComputeFloat(alpha) },
        },
    });

    private Model Box(Vector3 size, Material material) => LevelBuilder.BoxModel(device, size, material, 0.2f);

    /// <summary>A capped cylinder along Y, centered; its texture keeps <paramref name="tile"/> meters per repeat.</summary>
    private Model Cylinder(float radius, float height, Material material, float tile, int sides = 16)
    {
        var mesh = new MeshBuilder();
        for (var cap = -1; cap <= 1; cap += 2)
        {
            var normal = new Vector3(0f, cap, 0f);
            var center = mesh.Add(normal * height * 0.5f, normal, Vector3.UnitX, Vector2.Zero);
            for (var i = 0; i < sides; i++)
            {
                var (a, b) = (Ring(i, sides) * radius, Ring(i + 1, sides) * radius);
                mesh.Triangle(center,
                    mesh.Add(a + normal * height * 0.5f, normal, Vector3.UnitX, new Vector2(a.X, a.Z) / tile),
                    mesh.Add(b + normal * height * 0.5f, normal, Vector3.UnitX, new Vector2(b.X, b.Z) / tile));
            }
        }
        for (var i = 0; i < sides; i++)
        {
            var (a, b) = (Ring(i, sides), Ring(i + 1, sides));
            var (ua, ub) = (i * MathUtil.TwoPi / sides * radius / tile, (i + 1) * MathUtil.TwoPi / sides * radius / tile);
            var top = height * 0.5f / tile;
            mesh.Quad(
                mesh.Add(a * radius - Vector3.UnitY * height * 0.5f, a, Tangent(a), new Vector2(ua, top)),
                mesh.Add(b * radius - Vector3.UnitY * height * 0.5f, b, Tangent(b), new Vector2(ub, top)),
                mesh.Add(b * radius + Vector3.UnitY * height * 0.5f, b, Tangent(b), new Vector2(ub, -top)),
                mesh.Add(a * radius + Vector3.UnitY * height * 0.5f, a, Tangent(a), new Vector2(ua, -top)));
        }
        return mesh.ToModel(device, material);
    }

    private Model Sphere(float radius, Material material, float tile, int sides = 16, int rings = 10)
    {
        var mesh = new MeshBuilder();
        var grid = new int[rings + 1, sides + 1];
        for (var j = 0; j <= rings; j++)
        for (var i = 0; i <= sides; i++)
        {
            var theta = MathUtil.Pi * j / rings;
            var ring = Ring(i, sides);
            var normal = ring * MathF.Sin(theta) + Vector3.UnitY * MathF.Cos(theta);
            grid[j, i] = mesh.Add(normal * radius, normal, Tangent(ring), new Vector2(i * MathUtil.TwoPi / sides, theta) * radius / tile);
        }
        for (var j = 0; j < rings; j++)
        for (var i = 0; i < sides; i++)
            mesh.Quad(grid[j, i], grid[j, i + 1], grid[j + 1, i + 1], grid[j + 1, i]);
        return mesh.ToModel(device, material);
    }

    /// <summary>A ring in the XY plane (its axis along Z).</summary>
    private Model Torus(float major, float minor, Material material, float tile, int sides = 20, int tube = 8)
    {
        var mesh = new MeshBuilder();
        var grid = new int[sides + 1, tube + 1];
        for (var i = 0; i <= sides; i++)
        for (var j = 0; j <= tube; j++)
        {
            var a = MathUtil.TwoPi * i / sides;
            var b = MathUtil.TwoPi * j / tube;
            var direction = new Vector3(MathF.Cos(a), MathF.Sin(a), 0f);
            var normal = direction * MathF.Cos(b) + Vector3.UnitZ * MathF.Sin(b);
            grid[i, j] = mesh.Add(direction * major + normal * minor, normal, new Vector3(-direction.Y, direction.X, 0f),
                new Vector2(a * major, b * minor) / tile);
        }
        for (var i = 0; i < sides; i++)
        for (var j = 0; j < tube; j++)
            mesh.Quad(grid[i, j], grid[i + 1, j], grid[i + 1, j + 1], grid[i, j + 1]);
        return mesh.ToModel(device, material);
    }

    /// <summary>
    /// A flat irregular patch facing +Z, of about <paramref name="outer"/> meters radius, with a hole of about
    /// <paramref name="inner"/> (0: none), its lower edge running down in drips <paramref name="drip"/> times longer.
    /// </summary>
    private Model Blob(float inner, float outer, float drip, int seed, Material material)
    {
        const int points = 36;
        var shape = new Random(seed);
        var phases = Enumerable.Range(0, 5).Select(_ => shape.NextSingle() * MathUtil.TwoPi).ToArray();
        Vector3 Edge(int i, float radius)
        {
            var a = MathUtil.TwoPi * i / points;
            var wobble = 1f + 0.22f * MathF.Sin(3f * a + phases[0]) + 0.12f * MathF.Sin(5f * a + phases[1]) + 0.07f * MathF.Sin(11f * a + phases[2]);
            var point = new Vector3(MathF.Cos(a), MathF.Sin(a), 0f) * radius * wobble;
            if (point.Y < 0f)
            {
                var streak = 0.5f + 0.5f * MathF.Sin(7f * a + phases[3]);
                point.Y *= 1f + drip * streak * streak * MathF.Pow(-point.Y / (radius * wobble), 2f);
            }
            return point;
        }

        var mesh = new MeshBuilder();
        int Vertex(Vector3 p) => mesh.Add(p, Vector3.UnitZ, Vector3.UnitX, new Vector2(p.X, -p.Y) / 0.8f);
        var center = inner > 0f ? -1 : Vertex(Vector3.Zero);
        for (var i = 0; i < points; i++)
        {
            var (a, b) = (Vertex(Edge(i, outer)), Vertex(Edge(i + 1, outer)));
            if (center >= 0) mesh.Triangle(center, a, b);
            else mesh.Quad(Vertex(Edge(i, inner)), a, b, Vertex(Edge(i + 1, inner)));
        }
        return mesh.ToModel(device, material);
    }

    private static Vector3 Ring(int i, int sides)
    {
        var a = MathUtil.TwoPi * i / sides;
        return new Vector3(MathF.Cos(a), 0f, MathF.Sin(a));
    }

    private static Vector3 Tangent(Vector3 ring) => new(-ring.Z, 0f, ring.X);

    /// <summary>Collects a mesh; triangles are wound from their vertex normals, so shapes needn't care about the order.</summary>
    private sealed class MeshBuilder
    {
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct Vertex
        {
            public Vector3 Position;
            public Vector3 Normal;
            public Vector4 Tangent;
            public Vector2 TexCoord;

            public static readonly VertexDeclaration Layout = new(
                VertexElement.Position<Vector3>(),
                VertexElement.Normal<Vector3>(),
                VertexElement.Tangent<Vector4>(),
                VertexElement.TextureCoordinate<Vector2>());
        }

        private readonly List<Vertex> vertices = new();
        private readonly List<int> indices = new();

        public int Add(Vector3 position, Vector3 normal, Vector3 tangent, Vector2 uv)
        {
            vertices.Add(new Vertex { Position = position, Normal = normal, Tangent = new Vector4(tangent, 1f), TexCoord = uv });
            return vertices.Count - 1;
        }

        /// <summary>Adds a triangle facing along its vertices' normals (clockwise seen from outside is front facing).</summary>
        public void Triangle(int a, int b, int c)
        {
            var (pa, pb, pc) = (vertices[a].Position, vertices[b].Position, vertices[c].Position);
            var normal = vertices[a].Normal + vertices[b].Normal + vertices[c].Normal;
            if (Vector3.Dot(Vector3.Cross(pb - pa, pc - pa), normal) > 0f) (b, c) = (c, b);
            indices.Add(a);
            indices.Add(b);
            indices.Add(c);
        }

        public void Quad(int a, int b, int c, int d)
        {
            Triangle(a, b, c);
            Triangle(a, c, d);
        }

        public Model ToModel(GraphicsDevice device, Material material)
        {
            var data = vertices.ToArray();
            var bounds = BoundingBox.FromPoints(data.Select(v => v.Position).ToArray());
            var mesh = new Mesh
            {
                Draw = new MeshDraw
                {
                    PrimitiveType = PrimitiveType.TriangleList,
                    DrawCount = indices.Count,
                    VertexBuffers = new[]
                    {
                        new VertexBufferBinding(Buffer.Vertex.New(device, data, GraphicsResourceUsage.Immutable), Vertex.Layout, data.Length),
                    },
                    IndexBuffer = new IndexBufferBinding(Buffer.Index.New(device, indices.ToArray()), true, indices.Count),
                },
                BoundingBox = bounds,
                BoundingSphere = BoundingSphere.FromBox(bounds),
                MaterialIndex = 0,
            };
            var model = new Model { BoundingBox = bounds, BoundingSphere = mesh.BoundingSphere };
            model.Meshes.Add(mesh);
            model.Materials.Add(new MaterialInstance(material));
            return model;
        }
    }
}
