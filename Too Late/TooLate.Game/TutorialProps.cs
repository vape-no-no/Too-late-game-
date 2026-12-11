using System;
using System.Collections.Generic;
using Stride.Core.Mathematics;
using Stride.Core.Serialization.Contents;
using Stride.Engine;
using Stride.Graphics;
using Stride.Rendering;

namespace TooLate;

/// <summary>
/// Furniture and clutter of the "How to play" hallway (<see cref="TutorialHallway"/>): shelves and boxes on the left
/// and right, and the table at the end that the battery stands on.
/// </summary>
/// <remarks>
/// Positions are given as (x, d, y): x across the hallway (+ = right when looking down it), d the distance from the
/// entrance along the hallway and y the height above the floor. Furniture backs stay at |x| &lt;= <see cref="Back"/>
/// (clear of the shell's baseboards and chair rail) and fronts at |x| &gt;= 0.9 or so, which keeps a walking path of
/// about 1.8 m. Gaps are left in front of the shell's side doors (left d 3.55..4.85, right d 7.75..9.25) and the
/// pipe in the right far corner. Small decor has no colliders: the shelf or furniture under it is solid.
/// </remarks>
internal static class TutorialProps
{
    /// <summary>Distance from the hallway's center line to the back of the furniture standing along the walls.</summary>
    private const float Back = 1.465f;

    /// <summary>Distance from the end wall to the center of the table the battery stands on.</summary>
    private const float TableFromEnd = 1.5f;

    /// <summary>Adds the props under <paramref name="root"/> and tells where the battery stands (its bottom center).</summary>
    public static void Build(Entity root, ContentManager content, GraphicsDevice device, HallwayLayout layout,
        out Vector3 batteryPosition, out Quaternion batteryRotation)
    {
        var props = new Builder(root, content, device, layout);
        props.RightSide();
        props.LeftSide();
        props.Floor();
        props.Table(content, out batteryPosition, out batteryRotation);
    }

    /// <summary>
    /// Places the props. The shelves' contents come from a fixed seed: the hallway looks lived-in and irregular, but
    /// the same in every run.
    /// </summary>
    private sealed class Builder
    {
        private readonly Entity root;
        private readonly GraphicsDevice device;
        private readonly HallwayLayout layout;
        private readonly Random random = new(1907);
        private readonly List<(Mesh Mesh, Material Material, Vector3 Center, Quaternion Rotation)> parts = new();

        private readonly Model bookshelf, cardboard, crate, drawers, sideboard, chair, rockingChair;
        private readonly Material rust, whiteMetal, blueMetal, greenMetal, paper, plywood, strand, oldPlanks,
            weatheredPlanks, brownPlanks, darkWood, tableWood;
        private readonly Material[] books, binders, tins, cans;

        // CardboardBox model size (x, y, z); its long side is along z.
        private static readonly Vector3 CardboardSize = new(0.388f, 0.342f, 0.516f);
        // WoodenCrate model size; long along z.
        private static readonly Vector3 CrateSize = new(0.53f, 0.464f, 1.166f);
        // A sheet of paper lying flat.
        private static readonly Vector3 SheetSize = new(0.21f, 0.003f, 0.297f);

        public Builder(Entity root, ContentManager content, GraphicsDevice device, HallwayLayout layout)
        {
            this.root = root;
            this.device = device;
            this.layout = layout;

            bookshelf = content.Load<Model>("Downloaded/Bookshelf/BookshelfModel");
            cardboard = content.Load<Model>("Downloaded/CardboardBox/CardboardBoxModel");
            crate = content.Load<Model>("Downloaded/WoodenCrate/WoodenCrateModel");
            drawers = content.Load<Model>("Downloaded/DrawerCabinet/DrawerCabinetModel");
            sideboard = content.Load<Model>("Downloaded/Sideboard/SideboardModel");
            chair = content.Load<Model>("Downloaded/WoodenChair/WoodenChairModel");
            rockingChair = content.Load<Model>("Downloaded/RockingChair/RockingChairModel");

            Material Prop(string name) => content.Load<Material>("Materials/Props/" + name);
            rust = Prop("RustyMetal");
            whiteMetal = Prop("RustyWhiteMetal");
            blueMetal = Prop("BluePaintedMetal");
            greenMetal = Prop("GreenPaintedMetal");
            paper = Prop("WornPlaster");
            plywood = Prop("Plywood");
            strand = Prop("StrandBoard");
            oldPlanks = Prop("OldPlanks");
            weatheredPlanks = Prop("WeatheredPlanks");
            brownPlanks = Prop("BrownPlanks");
            darkWood = Prop("DarkWood");
            tableWood = Prop("WornTableWood");

            books = new[] { blueMetal, greenMetal, darkWood, brownPlanks, rust, Prop("PaintedPlanks"), tableWood, Prop("PineDoor"), Prop("RoughWood") };
            binders = new[] { blueMetal, greenMetal, whiteMetal };
            tins = new[] { rust, whiteMetal, greenMetal };
            cans = new[] { blueMetal, greenMetal, whiteMetal, rust };
        }

        // =====================================================================
        // Layout of each side, from the entrance to the end.

        /// <summary>Right-hand side (+X): the boarded-up door at d 7.75..9.25 stays clear.</summary>
        public void RightSide()
        {
            const float s = 1f;
            CardboardStack(s, 1.75f, new[] { 1f, 0.95f, 0.8f });
            Model("Cardboard Box", cardboard, Wall(s, 0.27f * 0.7f + 0.03f, 2.3f, 0f), Yaw(80f), 0.7f);

            Bookshelf(s, 3.0f);
            MetalRack("Metal Rack R1", s, 3.95f, 5.15f, 0.5f, new[] { 0.1f, 0.52f, 0.95f, 1.38f, 1.8f }, rust, whiteMetal);

            Crate(s, 5.95f, 0f, 1.5f);
            Model("Cardboard Box", cardboard, Wall(s, 0.25f, 6.25f, CrateSize.Y), Yaw(-12f), 0.75f);
            Model("Drawer Cabinet", drawers, Wall(s, 0.245f, 7.15f, 0f), Facing(s, 2f));
            // Its open shelves above the drawers (boards measured on the model; 1 m wide inside).
            FillShelf(s, 6.68f, 7.62f, 1.13f, 0.28f, Back - 0.05f, 0.36f, 0.8f, bulky: false);
            FillShelf(s, 6.68f, 7.62f, 1.455f, 0.26f, Back - 0.05f, 0.36f, 0.8f, bulky: false);
            Model("Cardboard Box", cardboard, Wall(s, 0.24f, 7.05f, 1.76f), Yaw(95f), 0.55f, collider: false); // open top shelf

            // In front of the boarded-up door: a box that fell over (and papers, see Floor).
            Toppled(s, 8.45f, 1.1f, 28f);

            WoodRack("Wooden Shelf R2", s, 9.4f, 10.6f, 0.45f, new[] { 0.08f, 0.5f, 0.93f, 1.36f, 1.74f }, darkWood, oldPlanks);

            Model("Sideboard", sideboard, Wall(s, 0.29f, 11.45f, 0f), Facing(s, -1.5f));
            FillShelf(s, 10.85f, 12.05f, 0.83f, 0.38f, Back - 0.02f, 0.5f, 0.55f, bulky: false);

            // Far corner, clear of the pipe at d 13.91.
            CardboardStack(s, 13.35f, new[] { 0.9f, 0.7f });
        }

        /// <summary>Left-hand side (-X): the side door at d 3.55..4.85 stays clear.</summary>
        public void LeftSide()
        {
            const float s = -1f;
            Model("Wooden Chair", chair, At(-1.08f, 1.75f, 0f), Yaw(62f));
            MetalRack("Metal Rack L1", s, 2.2f, 3.45f, 0.5f, new[] { 0.1f, 0.55f, 1.0f, 1.48f, 1.96f }, rust, strand);

            Crate(s, 5.6f, 0f, -1.5f);
            Model("Cardboard Box", cardboard, Wall(s, 0.26f, 5.35f, CrateSize.Y), Yaw(84f), 0.8f);
            Model("Cardboard Box", cardboard, Wall(s, 0.22f, 5.95f, CrateSize.Y), Yaw(-7f), 0.6f);

            Bookshelf(s, 7.0f);
            CardboardStack(s, 8.05f, new[] { 0.85f, 0.9f, 0.6f });

            WoodRack("Wooden Shelf L2", s, 8.5f, 9.7f, 0.4f, new[] { 0.08f, 0.5f, 0.97f, 1.46f }, brownPlanks, weatheredPlanks);
            MetalRack("Metal Rack L3", s, 9.9f, 10.9f, 0.45f, new[] { 0.12f, 0.55f, 0.98f, 1.4f, 1.82f }, greenMetal, plywood);

            Crate(s, 11.7f, 0f, -1f);
            Crate(s, 11.62f, CrateSize.Y, 2.5f);
            Model("Cardboard Box", cardboard, Wall(s, 0.27f, 11.85f, CrateSize.Y * 2f), Yaw(6f), 0.85f);

            // Behind the table's left end, turned towards it as if someone sat there.
            Model("Rocking Chair", rockingChair, At(-0.95f, 13.25f, 0f), Yaw(60f));
        }

        /// <summary>Loose papers, paint cans and a plank on the floor, mostly near the walls.</summary>
        public void Floor()
        {
            (float X, float D, float Yaw)[] sheets =
            {
                (-1.0f, 3.9f, 20f), (-0.85f, 4.3f, -35f), (-1.1f, 4.6f, 70f), (0.95f, 8.0f, 12f), (1.05f, 8.9f, -50f),
                (0.35f, 6.6f, 40f), (-0.55f, 10.3f, -15f), (0.7f, 11.9f, 80f), (-0.2f, 2.6f, 5f),
            };
            foreach (var (x, d, yaw) in sheets)
                Part(At(x, d, SheetSize.Y * 0.5f), SheetSize, paper, 0.5f, Yaw(yaw));

            PaintCan(At(1.22f, 12.4f, 0f), 0.17f, blueMetal, 15f);
            PaintCan(At(1.25f, 12.62f, 0f), 0.15f, whiteMetal, -20f);
            PaintCan(At(-1.2f, 3.65f, 0f), 0.16f, rust, 40f);
            // A loose plank leaning on the wall next to the boarded-up door.
            Part(At(1.32f, 9.25f, 0.6f), new Vector3(0.03f, 1.2f, 0.14f), weatheredPlanks, 1f, Quaternion.RotationZ(MathUtil.DegreesToRadians(-10f)));
            Group("Floor Clutter", At(0f, layout.Length * 0.5f, 0f));
        }

        // =====================================================================
        // The table at the end.

        /// <summary>
        /// A worn wooden table centered <see cref="TableFromEnd"/> from the end wall, with a few things on it away from
        /// the battery, which stands near the front edge facing the player.
        /// </summary>
        public void Table(ContentManager content, out Vector3 batteryPosition, out Quaternion batteryRotation)
        {
            var d = layout.Length - TableFromEnd;
            var size = new Vector3(1.2f, 0.78f, 0.65f);
            const float topThickness = 0.045f;
            var top = size.Y;
            var front = d - size.Z * 0.5f;

            Part(At(0f, d, top - topThickness * 0.5f), new Vector3(size.X, topThickness, size.Z), tableWood, 1f);
            const float leg = 0.07f;
            var legHeight = top - topThickness;
            foreach (var lx in new[] { -1f, 1f })
            foreach (var lz in new[] { -1f, 1f })
                Part(At(lx * (size.X * 0.5f - 0.06f), d + lz * (size.Z * 0.5f - 0.06f), legHeight * 0.5f), new Vector3(leg, legHeight, leg), tableWood, 0.5f);
            // Apron under the top and a low shelf between the legs.
            var apronY = legHeight - 0.05f;
            foreach (var side in new[] { -1f, 1f })
            {
                Part(At(0f, d + side * (size.Z * 0.5f - 0.07f), apronY), new Vector3(size.X - 0.2f, 0.09f, 0.025f), tableWood, 0.5f);
                Part(At(side * (size.X * 0.5f - 0.07f), d, apronY), new Vector3(0.025f, 0.09f, size.Z - 0.2f), tableWood, 0.5f);
            }
            Part(At(0f, d, 0.16f), new Vector3(size.X - 0.13f, 0.025f, size.Z - 0.13f), tableWood, 0.7f);
            var table = Group("Table", At(0f, d, 0f));
            LevelBuilder.AddBoxCollider(table, size, new Vector3(0f, size.Y * 0.5f, 0f));

            // On the top, all behind or beside the battery so nothing hides it from the front; more under it.
            LyingBooks(At(-0.38f, d + 0.12f, top), 3, 14f);
            Tin(At(0.22f, front + 0.16f, top), 0.075f, 0.1f, rust, 10f);
            Tin(At(0.3f, front + 0.12f, top), 0.07f, 0.12f, whiteMetal, -25f);
            Part(At(-0.2f, front + 0.2f, top + SheetSize.Y * 0.5f), SheetSize, paper, 0.5f, Yaw(-18f));
            Part(At(-0.25f, front + 0.24f, top + SheetSize.Y * 1.5f), SheetSize, paper, 0.5f, Yaw(9f));
            Part(At(0.02f, d + 0.2f, top + 0.024f), new Vector3(0.5f, 0.048f, 0.048f), paper, 0.5f, Yaw(-6f));
            LyingBooks(At(-0.3f, d - 0.05f, 0.1725f), 3, 0f);
            Group("Table Clutter", At(0f, d, top));
            Model("Cardboard Box", cardboard, At(0.38f, d + 0.12f, top), Yaw(23f), 0.45f, collider: false);
            Model("Cardboard Box", cardboard, At(0.22f, d + 0.02f, 0.1725f), Yaw(97f), 0.85f, collider: false);

            // The battery model lies along X: stand it on end, then shift it so its bottom center is on the table.
            batteryRotation = Quaternion.RotationZ(MathUtil.PiOverTwo);
            var bounds = content.Load<Model>("Models/Props/Battery").BoundingBox;
            batteryPosition = At(0f, front + 0.11f, top) - BottomCenter(bounds, batteryRotation, 1f);
        }

        // =====================================================================
        // Furniture.

        /// <summary>The downloaded bookshelf against the wall, its six shelves filled.</summary>
        private void Bookshelf(float s, float d)
        {
            Model("Bookshelf", bookshelf, Wall(s, 0.291f, d, 0f), Facing(s, 0f));
            // Shelf boards (top, then the bottom of the next one up) measured on the model; inner width 1.2 m.
            float[] tops = { 0.11f, 0.39f, 0.67f, 0.96f, 1.28f, 1.66f };
            float[] next = { 0.35f, 0.63f, 0.92f, 1.23f, 1.62f, 2.02f };
            for (var i = 0; i < tops.Length; i++)
                FillShelf(s, d - 0.58f, d + 0.58f, tops[i], next[i] - tops[i], Back - 0.03f, 0.5f, 0.92f, bulky: i == 0);
            // A flat box on top, towards the front.
            Model("Cardboard Box", cardboard, Wall(s, 0.33f, d + 0.25f, 2.063f), Yaw(90f + 4f * s), 0.55f, collider: false);
        }

        /// <summary>
        /// A rusty metal shelving rack built from boxes: angle posts, thin shelf plates with a front lip and X braces on
        /// its ends. Solid as a whole; its shelves are then filled.
        /// </summary>
        private void MetalRack(string name, float s, float d0, float d1, float depth, float[] shelves, Material post, Material plate)
        {
            var height = shelves[^1] + 0.02f;
            var length = d1 - d0;
            var middle = (d0 + d1) * 0.5f;
            const float p = 0.035f;
            foreach (var x in new[] { Back - p * 0.5f, Back - depth + p * 0.5f })
            foreach (var d in new[] { d0 + p * 0.5f, d1 - p * 0.5f })
                Part(At(s * x, d, height * 0.5f), new Vector3(p, height, p), post, 0.5f);

            foreach (var y in shelves)
            {
                Part(At(s * (Back - depth * 0.5f), middle, y - 0.01f), new Vector3(depth - 0.01f, 0.02f, length - 0.01f), plate, 0.7f);
                Part(At(s * (Back - depth + 0.012f), middle, y - 0.035f), new Vector3(0.02f, 0.04f, length - 0.07f), post, 0.5f);
            }

            // X braces on both ends, between the lowest and the highest shelf.
            var braceHeight = shelves[^1] - shelves[0];
            var span = depth - p;
            var angle = MathF.Atan2(span, braceHeight);
            var braceLength = MathF.Sqrt(span * span + braceHeight * braceHeight);
            foreach (var d in new[] { d0 + p * 0.5f, d1 - p * 0.5f })
            foreach (var sign in new[] { -1f, 1f })
                Part(At(s * (Back - depth * 0.5f), d, (shelves[0] + shelves[^1]) * 0.5f), new Vector3(0.02f, braceLength, 0.006f), post, 0.5f,
                    Quaternion.RotationZ(sign * angle));

            var rack = Group(name, At(s * (Back - depth * 0.5f), middle, 0f));
            LevelBuilder.AddBoxCollider(rack, new Vector3(depth, height, length), new Vector3(0f, height * 0.5f, 0f));
            FillRack(s, d0 + p, d1 - p, depth, shelves);
        }

        /// <summary>
        /// A homemade wooden shelf: square posts, each shelf two planks with a gap, and a diagonal plank across the back.
        /// Solid as a whole; its shelves are then filled.
        /// </summary>
        private void WoodRack(string name, float s, float d0, float d1, float depth, float[] shelves, Material post, Material planks)
        {
            var height = shelves[^1] + 0.03f;
            var length = d1 - d0;
            var middle = (d0 + d1) * 0.5f;
            const float p = 0.05f;
            foreach (var x in new[] { Back - p * 0.5f, Back - depth + p * 0.5f })
            foreach (var d in new[] { d0 + p * 0.5f, d1 - p * 0.5f })
                Part(At(s * x, d, height * 0.5f), new Vector3(p, height, p), post, 0.6f);

            var plank = depth * 0.5f - 0.006f;
            foreach (var y in shelves)
            foreach (var x in new[] { Back - plank * 0.5f, Back - depth + plank * 0.5f })
                Part(At(s * x, middle, y - 0.0125f), new Vector3(plank, 0.025f, length + 0.04f), planks, 1f);

            var diagonalHeight = shelves[^1] - shelves[0];
            var diagonal = MathF.Sqrt(length * length + diagonalHeight * diagonalHeight);
            Part(At(s * (Back - 0.01f), middle, (shelves[0] + shelves[^1]) * 0.5f), new Vector3(0.018f, diagonal, 0.08f), post, 0.6f,
                Quaternion.RotationX(s * MathF.Atan2(length, diagonalHeight)));

            var rack = Group(name, At(s * (Back - depth * 0.5f), middle, 0f));
            LevelBuilder.AddBoxCollider(rack, new Vector3(depth, height, length), new Vector3(0f, height * 0.5f, 0f));
            FillRack(s, d0 + p, d1 - p, depth, shelves);
        }

        /// <summary>
        /// Fills a rack's shelves: mostly boxes at the bottom and on top (kept low, under the shell's pipes), anything in
        /// between.
        /// </summary>
        private void FillRack(float s, float d0, float d1, float depth, float[] shelves)
        {
            for (var i = 0; i < shelves.Length; i++)
            {
                var top = i == shelves.Length - 1;
                FillShelf(s, d0, d1, shelves[i], top ? 0.28f : shelves[i + 1] - shelves[i] - 0.03f, Back - 0.01f, depth - 0.02f,
                    top ? 0.4f : i == 0 ? 0.85f : 0.8f, bulky: i == 0 || top);
            }
        }

        /// <summary>Cardboard boxes stacked against the wall, each a bit smaller and turned differently.</summary>
        private void CardboardStack(float s, float d, float[] scales)
        {
            var y = 0f;
            foreach (var scale in scales)
            {
                var yaw = Range(-9f, 9f) + (random.Next(3) == 0 ? 90f : 0f);
                var radians = MathUtil.DegreesToRadians(yaw);
                var halfAcross = (MathF.Abs(MathF.Cos(radians)) * CardboardSize.X + MathF.Abs(MathF.Sin(radians)) * CardboardSize.Z) * 0.5f * scale;
                Model("Cardboard Box", cardboard, Wall(s, halfAcross + 0.01f, d + Range(-0.04f, 0.04f), y), Yaw(yaw), scale);
                y += CardboardSize.Y * scale;
            }
        }

        /// <summary>A wooden crate lengthwise along the wall.</summary>
        private void Crate(float s, float d, float y, float yaw) =>
            Model("Wooden Crate", crate, Wall(s, CrateSize.X * 0.5f + 0.015f, d, y), Yaw(yaw));

        /// <summary>A cardboard box that fell on its side, turned by <paramref name="yaw"/>, centered at (x, d) on the floor.</summary>
        private void Toppled(float s, float d, float x, float yaw)
        {
            const float scale = 0.9f;
            var rotation = Quaternion.RotationZ(MathUtil.PiOverTwo) * Yaw(yaw);
            Model("Toppled Box", cardboard, At(s * x, d, 0f) - BottomCenter(cardboard.BoundingBox, rotation, scale), rotation, scale);
        }

        // =====================================================================
        // Shelf contents.

        /// <summary>
        /// Fills one shelf from <paramref name="d0"/> to <paramref name="d1"/> with random small things standing at
        /// height <paramref name="y"/>, pushed back towards the wall: books, binders, boxes, paint cans, tins, paper
        /// piles and rolls. <paramref name="density"/> is the chance of no extra gap after each group; bottom shelves
        /// (<paramref name="bulky"/>) mostly hold boxes. The shelf's small things become one entity.
        /// </summary>
        private void FillShelf(float s, float d0, float d1, float y, float clearance, float back, float depth, float density, bool bulky)
        {
            var d = d0 + Range(0.01f, 0.08f);
            for (var tries = 0; tries < 24 && d < d1 - 0.05f; tries++)
            {
                var roll = random.NextDouble();
                var kind = bulky
                    ? roll < 0.6 ? Item.Cardboard : roll < 0.8 ? Item.Cans : roll < 0.9 ? Item.Rolls : Item.Papers
                    : roll < 0.3 ? Item.Books : roll < 0.47 ? Item.Cardboard : roll < 0.57 ? Item.Binders : roll < 0.67 ? Item.Cans
                    : roll < 0.77 ? Item.Tins : roll < 0.85 ? Item.Papers : roll < 0.92 ? Item.Rolls : Item.LyingBooks;
                var used = Place(kind, s, d, d1 - d, y, clearance, back, depth);
                if (used <= 0f) continue;
                d += used + Range(0.01f, 0.05f);
                if (random.NextDouble() > density) d += Range(0.1f, 0.3f);
            }
            Group("Shelf Clutter", At(s * back, (d0 + d1) * 0.5f, y));
        }

        private enum Item { Books, Binders, Cardboard, Cans, Tins, Papers, Rolls, LyingBooks }

        /// <summary>Places one group of <paramref name="kind"/>; returns the length it uses along the shelf, 0 if it doesn't fit.</summary>
        private float Place(Item kind, float s, float d, float room, float y, float clearance, float back, float depth)
        {
            switch (kind)
            {
                case Item.Books: // a row of books standing
                {
                    var bookDepth = MathF.Min(Range(0.15f, 0.21f), depth - 0.02f);
                    var count = random.Next(3, 9);
                    var used = 0f;
                    for (var i = 0; i < count; i++)
                    {
                        var thickness = Range(0.022f, 0.05f);
                        var height = MathF.Min(Range(0.17f, 0.27f), clearance - 0.02f);
                        if (height < 0.12f || used + thickness > room) break;
                        Part(Shelf(s, back, bookDepth, d + used + thickness * 0.5f, y + height * 0.5f), new Vector3(bookDepth, height, thickness), Pick(books), 0.6f);
                        used += thickness + 0.002f;
                    }
                    return used;
                }
                case Item.Binders:
                {
                    if (clearance < 0.32f || depth < 0.28f) return 0f;
                    var count = random.Next(2, 5);
                    var used = 0f;
                    var material = Pick(binders);
                    for (var i = 0; i < count && used + 0.065f <= room; i++)
                    {
                        Part(Shelf(s, back, 0.27f, d + used + 0.0325f, y + 0.15f), new Vector3(0.27f, 0.3f, 0.06f), random.Next(3) == 0 ? Pick(books) : material, 0.6f);
                        used += 0.065f;
                    }
                    return used;
                }
                case Item.Cardboard: // a cardboard box, its long side across the shelf
                {
                    var scale = MathF.Min(Range(0.5f, 0.85f), MathF.Min((clearance - 0.02f) / CardboardSize.Y, (depth - 0.02f) / CardboardSize.Z));
                    var width = CardboardSize.X * scale + 0.03f;
                    if (scale < 0.35f || width > room) return 0f;
                    Model("Cardboard Box", cardboard, Shelf(s, back, CardboardSize.Z * scale, d + width * 0.5f, y), Yaw(90f + Range(-6f, 6f)), scale, collider: false);
                    return width;
                }
                case Item.Cans: // paint cans
                {
                    var used = 0f;
                    var count = random.Next(1, 4);
                    for (var i = 0; i < count; i++)
                    {
                        var size = MathF.Min(Range(0.13f, 0.17f), (clearance - 0.02f) / 1.15f);
                        if (size < 0.09f || used + size + 0.01f > room) break;
                        PaintCan(Shelf(s, back, size, d + used + size * 0.5f, y), size, Pick(cans), Range(0f, 90f));
                        used += size + 0.01f;
                    }
                    return used;
                }
                case Item.Tins: // small tins in two rows
                {
                    var used = 0f;
                    var count = random.Next(2, 5);
                    var size = Range(0.065f, 0.085f);
                    var height = MathF.Min(Range(0.09f, 0.13f), clearance - 0.02f);
                    for (var i = 0; i < count && used + size + 0.01f <= room; i++)
                    {
                        var row = i % 2 == 0 ? 0f : size + 0.02f;
                        Tin(Shelf(s, back - row, size, d + used + size * 0.5f, y), size, height, Pick(tins), Range(0f, 90f));
                        if (i % 2 == 1 || i == count - 1) used += size + 0.015f;
                    }
                    return used;
                }
                case Item.Papers: // a pile of papers with a loose sheet on top
                {
                    if (room < 0.32f || depth < 0.23f) return 0f;
                    var height = Range(0.02f, 0.08f);
                    Part(Shelf(s, back, 0.22f, d + 0.16f, y + height * 0.5f), new Vector3(0.22f, height, 0.3f), paper, 0.4f, Yaw(Range(-4f, 4f)));
                    Part(Shelf(s, back, 0.22f, d + 0.16f, y + height + SheetSize.Y * 0.5f), SheetSize, paper, 0.5f, Yaw(Range(-25f, 25f)));
                    return 0.32f;
                }
                case Item.Rolls: // rolled plans lying along the shelf, two side by side and one on them
                {
                    var length = MathF.Min(Range(0.4f, 0.6f), room);
                    if (length < 0.35f || clearance < 0.12f) return 0f;
                    const float r = 0.045f;
                    Part(Shelf(s, back, r, d + length * 0.5f, y + r * 0.5f), new Vector3(r, r, length), paper, 0.5f, Yaw(Range(-3f, 3f)));
                    Part(Shelf(s, back - r - 0.005f, r, d + length * 0.5f + 0.02f, y + r * 0.5f), new Vector3(r, r, length - 0.04f), paper, 0.5f, Yaw(Range(-4f, 4f)));
                    Part(Shelf(s, back - r * 0.5f, r, d + length * 0.5f - 0.01f, y + r * 1.4f), new Vector3(r, r, length - 0.03f), paper, 0.5f, Yaw(Range(-5f, 5f)));
                    return length;
                }
                default: // a few books lying flat
                {
                    if (room < 0.26f || depth < 0.22f) return 0f;
                    LyingBooks(Shelf(s, back, 0.2f, d + 0.13f, y), random.Next(2, 5), Range(-12f, 12f));
                    return 0.26f;
                }
            }
        }

        /// <summary>A pile of books lying flat, each a different size and turned a little.</summary>
        private void LyingBooks(Vector3 bottom, int count, float yaw)
        {
            var y = 0f;
            for (var i = 0; i < count; i++)
            {
                var thickness = Range(0.025f, 0.05f);
                Part(bottom + new Vector3(0f, y + thickness * 0.5f, 0f), new Vector3(Range(0.14f, 0.19f), thickness, Range(0.19f, 0.25f)),
                    Pick(books), 0.6f, Yaw(yaw + Range(-10f, 10f)));
                y += thickness;
            }
        }

        /// <summary>A paint can (<paramref name="size"/> wide) with a darker lid, standing at <paramref name="bottom"/>.</summary>
        private void PaintCan(Vector3 bottom, float size, Material material, float yaw)
        {
            var height = size * 1.15f;
            var rotation = Yaw(yaw);
            Part(bottom + new Vector3(0f, height * 0.5f, 0f), new Vector3(size, height, size), material, 0.5f, rotation);
            Part(bottom + new Vector3(0f, height + 0.006f, 0f), new Vector3(size * 0.94f, 0.012f, size * 0.94f), rust, 0.3f, rotation);
        }

        private void Tin(Vector3 bottom, float size, float height, Material material, float yaw) =>
            Part(bottom + new Vector3(0f, height * 0.5f, 0f), new Vector3(size, height, size), material, 0.4f, Yaw(yaw));

        // =====================================================================
        // Helpers.

        /// <summary>World position of (x, d, y) in the hallway's frame.</summary>
        private Vector3 At(float x, float d, float y) => layout.Origin + new Vector3(x, y, -d);

        /// <summary>Position of something against the wall on side <paramref name="s"/>, its center <paramref name="half"/> from the furniture line.</summary>
        private Vector3 Wall(float s, float half, float d, float y) => At(s * (Back - half), d, y);

        /// <summary>Bottom center of an item <paramref name="depth"/> deep pushed back to <paramref name="back"/> on a shelf.</summary>
        private Vector3 Shelf(float s, float back, float depth, float d, float y) => At(s * (back - depth * 0.5f - Range(0f, 0.025f)), d, y);

        /// <summary>Turns a model whose front looks along +Z to face the middle of the hallway from side <paramref name="s"/>.</summary>
        private static Quaternion Facing(float s, float jitter) => Yaw(-90f * s + jitter);

        private static Quaternion Yaw(float degrees) => Quaternion.RotationY(MathUtil.DegreesToRadians(degrees));

        /// <summary>Bottom center of <paramref name="bounds"/> once rotated and scaled, relative to the model's origin.</summary>
        private static Vector3 BottomCenter(BoundingBox bounds, Quaternion rotation, float scale)
        {
            var rotated = BoundingBox.FromPoints(Array.ConvertAll(bounds.GetCorners(), c => Vector3.Transform(c * scale, rotation)));
            return new Vector3(rotated.Center.X, rotated.Minimum.Y, rotated.Center.Z);
        }

        private float Range(float min, float max) => min + (float)random.NextDouble() * (max - min);

        private T Pick<T>(T[] items) => items[random.Next(items.Length)];

        /// <summary>A content model; solid unless <paramref name="collider"/> is false.</summary>
        private void Model(string name, Model model, Vector3 position, Quaternion rotation, float scale = 1f, bool collider = true) =>
            root.AddChild(LevelBuilder.Prop(name, model, position, rotation, scale, collider));

        /// <summary>
        /// Adds a box (world <paramref name="center"/>, texture repeating every <paramref name="tile"/> meters) to the
        /// next <see cref="Group"/>. Unrotated boxes keep a world-aligned texture, like <see cref="LevelBuilder.Box"/>.
        /// </summary>
        private void Part(Vector3 center, Vector3 size, Material material, float tile, Quaternion? rotation = null)
        {
            var mesh = LevelBuilder.BoxModel(device, size, material, tile, rotation.HasValue ? Vector3.Zero : center).Meshes[0];
            parts.Add((mesh, material, center, rotation ?? Quaternion.Identity));
        }

        /// <summary>
        /// Turns the boxes added by <see cref="Part"/> since the last group into one entity at <paramref name="origin"/>,
        /// without collider: one mesh per box, each placed by its own model node. A shelf full of books then costs one
        /// entity instead of dozens.
        /// </summary>
        private Entity Group(string name, Vector3 origin)
        {
            if (parts.Count == 0) return null;
            var model = new Model();
            var nodes = new ModelNodeDefinition[parts.Count + 1];
            nodes[0] = new ModelNodeDefinition { Name = name, ParentIndex = -1, Transform = { Scale = Vector3.One }, Flags = ModelNodeFlags.Default };
            var bounds = BoundingBox.Empty;
            for (var i = 0; i < parts.Count; i++)
            {
                var (mesh, material, center, rotation) = parts[i];
                var materialIndex = model.Materials.FindIndex(m => m.Material == material);
                if (materialIndex < 0)
                {
                    materialIndex = model.Materials.Count;
                    model.Materials.Add(new MaterialInstance(material));
                }
                mesh.MaterialIndex = materialIndex;
                mesh.NodeIndex = i + 1;
                model.Meshes.Add(mesh);

                var offset = center - origin;
                nodes[i + 1] = new ModelNodeDefinition
                {
                    Name = name,
                    ParentIndex = 0,
                    Transform = { Position = offset, Rotation = rotation, Scale = Vector3.One },
                    Flags = ModelNodeFlags.Default,
                };
                var placed = BoundingBox.FromPoints(Array.ConvertAll(mesh.BoundingBox.GetCorners(), c => Vector3.Transform(c, rotation) + offset));
                bounds = BoundingBox.Merge(bounds, placed);
            }
            parts.Clear();

            model.Skeleton = new Skeleton { Nodes = nodes };
            model.BoundingBox = bounds;
            model.BoundingSphere = BoundingSphere.FromBox(bounds);
            var entity = new Entity(name) { Transform = { Position = origin } };
            entity.Add(new ModelComponent(model));
            root.AddChild(entity);
            return entity;
        }
    }
}
