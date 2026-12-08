using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Graphics;
using Stride.Physics;
using Stride.Rendering;
using Stride.Rendering.Materials;
using Stride.Rendering.Materials.ComputeColors;
using Stride.Rendering.ProceduralModels;

namespace TooLate;

/// <summary>
/// Builds a big rectangular room at runtime. Every piece has a visible box and a static collider.
/// </summary>
public class RoomBuilder : StartupScript
{
    /// <summary>Room size in meters: X = width, Y = wall height, Z = depth.</summary>
    public Vector3 RoomSize { get; set; } = new Vector3(30f, 3f, 20f);

    /// <summary>World position of the room's floor center.</summary>
    public Vector3 Center { get; set; } = new Vector3(100f, 0f, 0f);

    public float WallThickness { get; set; } = 0.3f;

    public bool BuildCeiling { get; set; } = false;

    public override void Start()
    {
        var material = Material.New(GraphicsDevice, new MaterialDescriptor
        {
            Attributes =
            {
                Diffuse = new MaterialDiffuseMapFeature(new ComputeColor(new Color4(0.55f, 0.55f, 0.55f, 1f))),
                DiffuseModel = new MaterialDiffuseLambertModelFeature(),
            }
        });

        var w = RoomSize.X;
        var h = RoomSize.Y;
        var d = RoomSize.Z;
        var t = WallThickness;

        // Floor (top surface at y = 0)
        AddBox("Floor", new Vector3(w, t, d), new Vector3(0f, -t / 2f, 0f), material);

        // Walls: north/south run along X, east/west run along Z
        AddBox("Wall North", new Vector3(w + 2f * t, h, t), new Vector3(0f, h / 2f, -(d + t) / 2f), material);
        AddBox("Wall South", new Vector3(w + 2f * t, h, t), new Vector3(0f, h / 2f, (d + t) / 2f), material);
        AddBox("Wall West", new Vector3(t, h, d), new Vector3(-(w + t) / 2f, h / 2f, 0f), material);
        AddBox("Wall East", new Vector3(t, h, d), new Vector3((w + t) / 2f, h / 2f, 0f), material);

        if (BuildCeiling)
        {
            AddBox("Ceiling", new Vector3(w, t, d), new Vector3(0f, h + t / 2f, 0f), material);
        }
    }

    private void AddBox(string name, Vector3 size, Vector3 localPosition, Material material)
    {
        var entity = new Entity(name) { Transform = { Position = Center + localPosition } };

        // Visible mesh
        var model = new Model();
        new ProceduralModelDescriptor(new CubeProceduralModel
        {
            Size = size,
            MaterialInstance = new MaterialInstance(material),
        }).GenerateModel(Services, model);
        entity.Add(new ModelComponent(model));

        // Collision
        var collider = new StaticColliderComponent();
        collider.ColliderShapes.Add(new BoxColliderShapeDesc { Size = size });
        entity.Add(collider);

        Entity.Scene.Entities.Add(entity);
    }
}
