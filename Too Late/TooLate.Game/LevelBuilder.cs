using System;
using System.Runtime.InteropServices;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Graphics;
using Stride.Physics;
using Stride.Rendering;
using Buffer = Stride.Graphics.Buffer;

namespace TooLate;

/// <summary>
/// Helpers for levels built in code (the "How to play" hallway): boxes whose texture keeps its real-world size on every
/// face whatever the box size, model props and static box colliders.
/// </summary>
internal static class LevelBuilder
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

    // Box faces: outward normal, then the texture's right (U) and up axes as seen from outside (right x up = normal).
    private static readonly (Vector3 Normal, Vector3 Right, Vector3 Up)[] Faces =
    {
        (Vector3.UnitX, -Vector3.UnitZ, Vector3.UnitY),
        (-Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY),
        (Vector3.UnitY, Vector3.UnitX, -Vector3.UnitZ),
        (-Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ),
        (Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY),
        (-Vector3.UnitZ, -Vector3.UnitX, Vector3.UnitY),
    };

    // Face corners as seen from outside: bottom right, bottom left, top left, top right (clockwise = front facing).
    private static readonly Vector2[] Corners = { new(1f, -1f), new(-1f, -1f), new(-1f, 1f), new(1f, 1f) };

    /// <summary>
    /// A box mesh centered on its origin. Its texture repeats every <paramref name="tile"/> meters on all faces;
    /// <paramref name="uvOrigin"/> is added to the vertex positions for the texture coordinates only, so boxes placed
    /// side by side can continue each other's texture (pass their world center).
    /// </summary>
    public static Model BoxModel(GraphicsDevice device, Vector3 size, Material material, float tile = 1f, Vector3 uvOrigin = default)
    {
        var half = size * 0.5f;
        var vertices = new Vertex[24];
        var indices = new ushort[36];
        for (var f = 0; f < Faces.Length; f++)
        {
            var (normal, right, up) = Faces[f];
            var depth = Math.Abs(Vector3.Dot(half, normal));
            var width = Math.Abs(Vector3.Dot(half, right));
            var height = Math.Abs(Vector3.Dot(half, up));
            for (var c = 0; c < 4; c++)
            {
                var position = normal * depth + right * (Corners[c].X * width) + up * (Corners[c].Y * height);
                var textured = position + uvOrigin;
                vertices[f * 4 + c] = new Vertex
                {
                    Position = position,
                    Normal = normal,
                    Tangent = new Vector4(right, 1f),
                    TexCoord = new Vector2(Vector3.Dot(textured, right) / tile, -Vector3.Dot(textured, up) / tile),
                };
            }
            var v = (ushort)(f * 4);
            indices[f * 6 + 0] = v;
            indices[f * 6 + 1] = (ushort)(v + 1);
            indices[f * 6 + 2] = (ushort)(v + 2);
            indices[f * 6 + 3] = v;
            indices[f * 6 + 4] = (ushort)(v + 2);
            indices[f * 6 + 5] = (ushort)(v + 3);
        }

        var mesh = new Mesh
        {
            Draw = new MeshDraw
            {
                PrimitiveType = PrimitiveType.TriangleList,
                DrawCount = indices.Length,
                VertexBuffers = new[]
                {
                    new VertexBufferBinding(Buffer.Vertex.New(device, vertices, GraphicsResourceUsage.Immutable), Vertex.Layout, vertices.Length),
                },
                IndexBuffer = new IndexBufferBinding(Buffer.Index.New(device, indices), false, indices.Length),
            },
            BoundingBox = new BoundingBox(-half, half),
            BoundingSphere = new BoundingSphere(Vector3.Zero, half.Length()),
            MaterialIndex = 0,
        };
        var model = new Model { BoundingBox = mesh.BoundingBox, BoundingSphere = mesh.BoundingSphere };
        model.Meshes.Add(mesh);
        model.Materials.Add(new MaterialInstance(material));
        return model;
    }

    /// <summary>
    /// An entity with a <see cref="BoxModel"/> at <paramref name="center"/> (texture aligned to world space), solid
    /// unless <paramref name="collider"/> is false.
    /// </summary>
    public static Entity Box(GraphicsDevice device, string name, Vector3 center, Vector3 size, Material material,
        float tile = 1f, bool collider = true, Quaternion? rotation = null)
    {
        var entity = new Entity(name) { Transform = { Position = center, Rotation = rotation ?? Quaternion.Identity } };
        entity.Add(new ModelComponent(BoxModel(device, size, material, tile, rotation.HasValue ? Vector3.Zero : center)));
        if (collider) AddBoxCollider(entity, size, Vector3.Zero);
        return entity;
    }

    /// <summary>
    /// An entity showing <paramref name="model"/> (from the content), solid with a box around the model's bounds unless
    /// <paramref name="collider"/> is false. <paramref name="position"/> is the model's origin.
    /// </summary>
    public static Entity Prop(string name, Model model, Vector3 position, Quaternion rotation, float scale = 1f, bool collider = true)
    {
        var entity = new Entity(name)
        {
            Transform = { Position = position, Rotation = rotation, Scale = new Vector3(scale) },
        };
        entity.Add(new ModelComponent(model));
        if (collider)
        {
            // Collider shapes are given in the entity's unscaled space; the physics applies the entity's scale.
            var bounds = model.BoundingBox;
            AddBoxCollider(entity, bounds.Maximum - bounds.Minimum, bounds.Center);
        }
        return entity;
    }

    /// <summary>Adds a solid (static) box of <paramref name="size"/> at <paramref name="offset"/> in the entity's space.</summary>
    public static StaticColliderComponent AddBoxCollider(Entity entity, Vector3 size, Vector3 offset)
    {
        var collider = entity.Get<StaticColliderComponent>();
        if (collider == null)
        {
            collider = new StaticColliderComponent();
            entity.Add(collider);
        }
        collider.ColliderShapes.Add(new BoxColliderShapeDesc { Size = size, LocalOffset = offset });
        return collider;
    }
}
