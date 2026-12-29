using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Rendering.Materials;
using Stride.Shaders;
using Buffer = Stride.Graphics.Buffer;
using Half2 = Stride.Core.Mathematics.Half2;
using Half4 = Stride.Core.Mathematics.Half4;

namespace TooLate;

/// <summary>
/// Turns a figure to dust that the wind carries off: put it on the entity with the figure's (skinned)
/// <see cref="ModelComponent"/> and call <see cref="Begin"/>. The surface crumbles away grain by grain, on the windward
/// side and in patches first; every grain leaves where the surface loses it, with the surface's color, drifts with the
/// wind along and off the floor, thins out and is gone. The shadow goes with it. <see cref="Restore"/> makes the figure
/// whole again.
/// </summary>
/// <remarks>
/// <para>
/// When the script starts it gives the entity its own copy of the model and its materials (sharing all vertices and
/// textures; other entities with the model are not touched) with two small shader layers added that let grains drop out,
/// and builds the dust: <see cref="GrainCount"/> points spread over the surface, drawn by a child entity with the
/// figure's own materials (made matte), so Stride lights and shadows them like everything else and they never glow.
/// </para>
/// <para>
/// Everything about a grain follows from the time in the shaders (DustErosion.sdsl says when a spot comes off,
/// DustGrainVertex.sdsl where the grain is), so nothing is simulated or allocated per frame. The figure may keep moving
/// while it dissolves: its pose is stored <see cref="PoseCount"/> times over the duration, and each grain starts from the
/// pose of its own moment and stays behind.
/// </para>
/// <para>
/// No hitch at the start: the buffers are built in <see cref="Start"/> (or before, with <see cref="Prewarm"/>), and the
/// dust is drawn all the time with a single invisible grain, so its shaders compile together with the figure's own.
/// Show the figure once in the flashlight's beam behind the loading screen for that.
/// </para>
/// </remarks>
public class DustDissolve : SyncScript
{
    /// <summary>Longest a grain is in the air (the longest "life" in DustGrainVertex.sdsl).</summary>
    private const float LongestFlight = 2.8f;
    /// <summary>Poses stored over the duration, for grains that come off a moving figure.</summary>
    private const int PoseCount = 24;
    /// <summary>The step the last grains come off in; one more pose follows it.</summary>
    private const int LastStep = PoseCount - 2;
    /// <summary>Points of the surface looked at to find the windward side and the floor.</summary>
    private const int ProbeCount = 256;
    /// <summary>How far (meters) around the figure the dust can get; only decides when it is out of view.</summary>
    private const float Reach = 6f;
    /// <summary>
    /// The entity stands on the floor when the figure's lowest point is this close (meters) to it; otherwise that point is
    /// taken for the floor.
    /// </summary>
    private const float FloorTolerance = 0.15f;

    /// <summary>Seconds from the first grain to the last; the last dust is gone about 2 seconds later.</summary>
    public float Duration { get; set; } = 2.5f;
    /// <summary>Grains of dust, spread evenly over the figure. Read when the script starts.</summary>
    public int GrainCount { get; set; } = 150000;
    /// <summary>Speed of the wind (m/s) when <see cref="Begin"/> gets just a direction (a vector of length 1).</summary>
    public float WindSpeed { get; set; } = 1f;

    /// <summary>True from <see cref="Begin"/> until the last dust is gone.</summary>
    [DataMemberIgnore]
    public bool IsRunning { get; private set; }
    /// <summary>True once the figure and its dust are gone, until <see cref="Restore"/> or the next <see cref="Begin"/>.</summary>
    [DataMemberIgnore]
    public bool IsDone { get; private set; }

    /// <summary>One mesh of the figure with its dust.</summary>
    private sealed class Part
    {
        public int MeshIndex;
        public int BoneCount;
        public int FirstFloat4;  // of its bones in a stored pose
        public ParameterCollection[] Parameters; // of the figure's and the dust's material
        public Mesh DustMesh;
        public Buffer Grains;
        public int GrainVertices;
        public Probe[] Probes;
    }

    /// <summary>A grain's place on the resting figure, kept to find out how the posed figure lies in the wind.</summary>
    private struct Probe
    {
        public Vector3 Position;
        public Int4 Bones;
        public Vector4 Weights;
    }

    private ModelComponent component;
    private Model originalModel;
    private readonly Dictionary<int, Material> originalOverrides = new();
    private Entity dustEntity;
    private readonly List<Part> parts = new();
    private Buffer<Vector4> poses;
    private Buffer rigidWeights;
    private Vector4[] pose;
    private int lastStep;
    private float time;
    private int runs;

    public DustDissolve()
    {
        // After the scripts that move and pose the figure.
        Priority = 40;
    }

    public override void Start() => Prewarm();

    /// <summary>
    /// Builds the figure's own materials and the dust, if that has not happened yet (it does when the script starts).
    /// Takes about 0.15 s, so call it behind a loading screen. The shaders compile the first time the
    /// figure is in view, in every light it will be seen in.
    /// </summary>
    public void Prewarm()
    {
        if (component != null) return;
        component = Entity.Get<ModelComponent>();
        if (component?.Model == null)
        {
            Log.Error($"DustDissolve on \"{Entity.Name}\": needs a ModelComponent with a model.");
            component = null;
            return;
        }
        Build();
    }

    public override void Cancel()
    {
        if (component == null) return;
        dustEntity.Transform.Parent = null; // the script is off the entity by now
        component.Model = originalModel;
        component.Materials.Clear();
        foreach (var (index, material) in originalOverrides) component.Materials[index] = material;
        foreach (var part in parts) part.Grains.Dispose();
        parts.Clear();
        originalOverrides.Clear();
        poses.Dispose();
        rigidWeights.Dispose();
        IsRunning = IsDone = false;
        component = null;
    }

    /// <summary>
    /// Starts to turn the figure to dust, as it is posed right now. <paramref name="wind"/> is the direction in the world
    /// the dust blows; a length other than 1 scales <see cref="WindSpeed"/>. <paramref name="floor"/> is the height of the
    /// floor the grains sink to, for a figure in the air; left out, the figure lies or stands on it.
    /// </summary>
    public void Begin(Vector3 wind, float? floor = null)
    {
        Prewarm();
        if (component == null) return;

        var strength = wind.Length();
        if (strength < 1e-4f) (wind, strength) = (Vector3.UnitX, 1f);
        wind /= strength;

        // The bones as they are this frame, also when the figure was only just put here.
        Entity.Transform.UpdateWorldMatrix();
        time = 0f;
        lastStep = -1;
        ReadPose();
        StorePoses();

        // How the figure lies in the wind.
        float near = float.MaxValue, far = float.MinValue, lowest = float.MaxValue;
        foreach (var part in parts)
        {
            foreach (ref var probe in part.Probes.AsSpan())
            {
                var p = Posed(part, probe);
                var along = Vector3.Dot(p, wind);
                near = Math.Min(near, along);
                far = Math.Max(far, along);
                lowest = Math.Min(lowest, p.Y);
            }
        }
        var ground = floor ?? Entity.Transform.WorldMatrix.TranslationVector.Y;
        if (floor == null && Math.Abs(ground - lowest) > FloorTolerance) ground = lowest;

        runs++;
        foreach (var part in parts)
        {
            // Another pattern every time.
            var pattern = PatternMatrix(part) * Matrix.Translation(runs * 7.13f % 50f, runs * 3.71f % 50f, runs * 5.37f % 50f);
            Set(part, DustErosionKeys.DustDuration, Duration);
            Set(part, DustErosionKeys.DustWind, new Vector4(wind, WindSpeed * strength));
            Set(part, DustErosionKeys.DustFront, new Vector4(near, 1f / Math.Max(far - near, 0.05f), ground, 0f));
            Set(part, DustErosionKeys.DustPattern, pattern);
            Set(part, DustErosionKeys.DustPoseStep, Duration / LastStep);
            part.DustMesh.Draw.DrawCount = part.GrainVertices;
        }
        SetTime(0f);
        IsRunning = true;
        IsDone = false;
    }

    /// <summary>The figure is whole and solid again at once, without any dust left.</summary>
    public void Restore()
    {
        IsRunning = IsDone = false;
        if (component == null) return;
        SetTime(-1f);
        foreach (var part in parts) part.DustMesh.Draw.DrawCount = 3;
    }

    public override void Update()
    {
        if (!IsRunning || GameAudio.Paused) return;
        time += (float)Game.UpdateTime.Elapsed.TotalSeconds;
        if (time > Duration + LongestFlight)
        {
            IsRunning = false;
            IsDone = true;
            foreach (var part in parts) part.DustMesh.Draw.DrawCount = 3;
        }
        else if (lastStep < LastStep)
        {
            ReadPose();
            StorePoses();
        }
        SetTime(time);
    }

    // ---------------------------------------------------------------------
    private void SetTime(float value)
    {
        foreach (var part in parts) Set(part, DustErosionKeys.DustTime, value);
    }

    private static void Set<T>(Part part, ValueParameterKey<T> key, T value) where T : struct
    {
        foreach (var parameters in part.Parameters) parameters.Set(key, ref value);
    }

    /// <summary>The figure's bones right now, into <see cref="pose"/> (transposed 3x4 matrices).</summary>
    private void ReadPose()
    {
        foreach (var part in parts)
        {
            var bones = component.MeshInfos[part.MeshIndex].BlendMatrices;
            for (var i = 0; i < part.BoneCount; i++)
            {
                ref var m = ref bones != null ? ref bones[i] : ref component.Skeleton.NodeTransformations[originalModel.Meshes[part.MeshIndex].NodeIndex].WorldMatrix;
                var at = part.FirstFloat4 + i * 3;
                pose[at] = new Vector4(m.M11, m.M21, m.M31, m.M41);
                pose[at + 1] = new Vector4(m.M12, m.M22, m.M32, m.M42);
                pose[at + 2] = new Vector4(m.M13, m.M23, m.M33, m.M43);
            }
        }
    }

    /// <summary>
    /// Stores the current pose after the last full step (grains that come off in between blend the two), and in the steps
    /// passed since the last frame.
    /// </summary>
    private void StorePoses()
    {
        var step = Math.Min((int)(time / (Duration / LastStep)), LastStep);
        for (var i = lastStep + 1; i <= step + 1; i++)
            poses.SetData(Game.GraphicsContext.CommandList, (ReadOnlySpan<Vector4>)pose, i * pose.Length * Marshal.SizeOf<Vector4>());
        lastStep = step;
    }

    /// <summary>Where a point of the surface is in the current <see cref="pose"/>.</summary>
    private Vector3 Posed(Part part, in Probe probe)
    {
        var p = new Vector4(probe.Position, 1f);
        var result = Vector3.Zero;
        for (var i = 0; i < 4; i++)
        {
            var at = part.FirstFloat4 + probe.Bones[i] * 3;
            result += probe.Weights[i] * new Vector3(Vector4.Dot(pose[at], p), Vector4.Dot(pose[at + 1], p), Vector4.Dot(pose[at + 2], p));
        }
        return result;
    }

    /// <summary>
    /// From a mesh's vertices to the space of the crumbling pattern: meters, fixed to the figure. A skinned mesh keeps its
    /// own space (the bones move the surface, not the pattern on it), a rigid one takes its place in the figure.
    /// </summary>
    private Matrix PatternMatrix(Part part)
    {
        var world = Entity.Transform.WorldMatrix;
        if (component.MeshInfos[part.MeshIndex].BlendMatrices is { } bones) return Matrix.Scaling(ScaleOf(bones[0]));
        var node = component.Skeleton.NodeTransformations[originalModel.Meshes[part.MeshIndex].NodeIndex].WorldMatrix;
        return node * Matrix.Invert(world) * Matrix.Scaling(ScaleOf(world));
    }

    private static float ScaleOf(in Matrix m) => MathF.Cbrt(Math.Abs(m.Determinant()));

    // ---------------------------------------------------------------- build
    private void Build()
    {
        originalModel = component.Model;
        // The bones, for the size of the figure; Stride does not update them while the model is switched off.
        Entity.Transform.UpdateWorldMatrix();
        component.Skeleton.NodeTransformations[0].LocalMatrix = Entity.Transform.WorldMatrix;
        component.Skeleton.UpdateMatrices();

        // The entity's own model: the same meshes and vertices, but every mesh with a material of its own.
        var model = new Model { Skeleton = originalModel.Skeleton, BoundingBox = originalModel.BoundingBox, BoundingSphere = originalModel.BoundingSphere };
        var dustModel = new Model { BoundingBox = BoundingBox.Empty }; // nothing to bump into (PlayerController's death proxies)
        rigidWeights = Buffer.Vertex.New(GraphicsDevice, new[] { new RigidWeight { Weights = new Color(255, 0, 0, 0) } });

        var surfaces = new Surface[originalModel.Meshes.Count];
        var area = 0f;
        for (var i = 0; i < surfaces.Length; i++)
        {
            var mesh = originalModel.Meshes[i];
            surfaces[i] = new Surface(mesh, Services);
            var scale = mesh.Skinning != null ? ScaleOf(BindToWorld(mesh)) : ScaleOf(component.Skeleton.NodeTransformations[mesh.NodeIndex].WorldMatrix);
            surfaces[i].WorldArea = (float)surfaces[i].Area * scale * scale;
            area += surfaces[i].WorldArea;
        }

        var random = new Random(1);
        var float4s = 0;
        for (var i = 0; i < surfaces.Length; i++)
        {
            var mesh = originalModel.Meshes[i];
            var source = component.GetMaterial(mesh.MaterialIndex);
            var instance = originalModel.Materials[mesh.MaterialIndex];
            var body = BodyMaterial(source);
            var grains = DustMaterial(source);
            var part = new Part
            {
                MeshIndex = i,
                BoneCount = mesh.Skinning?.Bones.Length ?? 1,
                FirstFloat4 = float4s,
                Parameters = body.Passes.Concat(grains.Passes).Select(pass => pass.Parameters).ToArray(),
            };
            float4s += part.BoneCount * 3;

            model.Meshes.Add(new Mesh(mesh) { MaterialIndex = i, Draw = WithDustNames(mesh.Draw) });
            model.Materials.Add(new MaterialInstance(body) { IsShadowCaster = instance.IsShadowCaster });

            BuildGrains(part, surfaces[i], Math.Max(1, (int)(GrainCount * surfaces[i].WorldArea / area)), random);
            dustModel.Meshes.Add(part.DustMesh);
            dustModel.Materials.Add(new MaterialInstance(grains) { IsShadowCaster = instance.IsShadowCaster });
            part.DustMesh.MaterialIndex = i;
            parts.Add(part);
        }

        pose = new Vector4[float4s];
        poses = Buffer.Typed.New<Vector4>(GraphicsDevice, new Vector4[float4s * PoseCount], PixelFormat.R32G32B32A32_Float, unorderedAccess: false);
        foreach (var part in parts)
        {
            foreach (var parameters in part.Parameters) parameters.Set(DustErosionKeys.DustPoses, poses);
            Set(part, DustErosionKeys.DustPoseLayout, new Int2(float4s, part.FirstFloat4));
            Set(part, DustErosionKeys.DustDuration, Duration);
            Set(part, DustErosionKeys.DustPoseStep, 1f);
            Set(part, DustErosionKeys.DustWind, Vector4.UnitX);
            Set(part, DustErosionKeys.DustFront, Vector4.Zero);
            Set(part, DustErosionKeys.DustPattern, Matrix.Identity);
        }

        foreach (var (index, material) in component.Materials) originalOverrides[index] = material;
        component.Materials.Clear();
        component.Model = model;

        dustEntity = new Entity("Dust") { new ModelComponent(dustModel) { RenderGroup = component.RenderGroup, IsShadowCaster = component.IsShadowCaster } };
        Entity.AddChild(dustEntity);
        // Once for nothing, so the first real start has no code left to compile.
        Begin(Vector3.UnitX);
        Restore();
    }

    /// <summary>From a skinned mesh's vertices to the world by its first bone: how big the mesh is there.</summary>
    private Matrix BindToWorld(Mesh mesh)
    {
        var bone = mesh.Skinning.Bones[0];
        return bone.LinkToMeshMatrix * component.Skeleton.NodeTransformations[bone.NodeIndex].WorldMatrix;
    }

    /// <summary>The figure's material with the layers that let its grains drop out.</summary>
    private static Material BodyMaterial(Material source)
    {
        var material = new Material();
        foreach (var pass in source.Passes)
        {
            var copy = CopyPass(pass);
            var layers = Layers(pass.Parameters.Get(MaterialKeys.PixelStageSurfaceShaders));
            layers.Insert(ShadingLayer(layers), new ShaderClassSource("DustBodySurface"));
            copy.Parameters.Set(MaterialKeys.PixelStageSurfaceShaders, Stack(layers));
            // The shadow and depth passes have to drop the grains too.
            copy.Parameters.Set(MaterialKeys.UsePixelShaderWithDepthPass, true);
            var vertexLayers = Layers(pass.Parameters.Get(MaterialKeys.VertexStageSurfaceShaders));
            vertexLayers.Insert(0, new ShaderClassSource("DustBodyVertex"));
            SetVertexLayers(copy, vertexLayers);
            material.Passes.Add(copy);
        }
        return material;
    }

    /// <summary>
    /// The dust of a material: its own layers for the color (textures, vertex colors, blends), then a matte disc lit from
    /// all sides alike instead of its shading.
    /// </summary>
    private static Material DustMaterial(Material source)
    {
        var pass = source.Passes[0];
        var dust = CopyPass(pass);
        var layers = Layers(pass.Parameters.Get(MaterialKeys.PixelStageSurfaceShaders));
        layers.RemoveRange(ShadingLayer(layers), layers.Count - ShadingLayer(layers));
        layers.Add(new ShaderClassSource("DustGrainSurface"));
        var shading = new ShaderMixinSource();
        shading.Mixins.Add(new ShaderClassSource("MaterialSurfaceLightingAndShading"));
        shading.AddCompositionToArray("surfaces", new ShaderClassSource("DustGrainShading"));
        layers.Add(shading);
        dust.Parameters.Set(MaterialKeys.PixelStageSurfaceShaders, Stack(layers));
        SetVertexLayers(dust, new List<ShaderSource> { new ShaderClassSource("DustGrainVertex") });

        var cutout = pass.HasTransparency || pass.Parameters.Get(MaterialKeys.UsePixelShaderWithDepthPass);
        dust.Parameters.Set(DustGrainSurfaceKeys.DustCutout, cutout ? 1f : 0f);
        dust.Parameters.Set(MaterialKeys.HasNormalMap, false);
        dust.Parameters.Set(MaterialKeys.TessellationShader, null);
        dust.Parameters.Set(MaterialKeys.DomainStageSurfaceShaders, null);
        dust.Parameters.Set(MaterialKeys.UsePixelShaderWithDepthPass, true);
        dust.Parameters.Set(MaterialKeys.UseDitheredShadows, true);
        dust.TessellationMethod = StrideTessellationMethod.None;
        dust.HasTransparency = true;
        dust.BlendState = BlendStates.AlphaBlend;
        dust.CullMode = CullMode.None;
        dust.IsLightDependent = true;

        var material = new Material();
        material.Passes.Add(dust);
        return material;
    }

    private static MaterialPass CopyPass(MaterialPass pass) => new(new ParameterCollection(pass.Parameters))
    {
        CullMode = pass.CullMode,
        DepthFunction = pass.DepthFunction,
        BlendState = pass.BlendState,
        TessellationMethod = pass.TessellationMethod,
        HasTransparency = pass.HasTransparency,
        AlphaToCoverage = pass.AlphaToCoverage,
        IsLightDependent = pass.IsLightDependent,
        PassIndex = pass.PassIndex,
    };

    private static void SetVertexLayers(MaterialPass pass, List<ShaderSource> layers)
    {
        pass.Parameters.Set(MaterialKeys.VertexStageSurfaceShaders, Stack(layers));
        if (pass.Parameters.Get(MaterialKeys.VertexStageStreamInitializer) != null) return;
        var initializer = new ShaderMixinSource();
        initializer.Mixins.Add(new ShaderClassSource("MaterialStream"));
        pass.Parameters.Set(MaterialKeys.VertexStageStreamInitializer, initializer);
    }

    /// <summary>A material's shader layers, as Stride's material generator stacks them (several in a MaterialSurfaceArray, one on its own).</summary>
    private static List<ShaderSource> Layers(ShaderSource source)
    {
        if (source == null) return new List<ShaderSource>();
        return ClassName(source) == "MaterialSurfaceArray"
            ? new List<ShaderSource>(((ShaderArraySource)((ShaderMixinSource)source).Compositions["layers"]).Values)
            : new List<ShaderSource> { source };
    }

    private static ShaderSource Stack(List<ShaderSource> layers)
    {
        var stack = new ShaderMixinSource();
        stack.Mixins.Add(new ShaderClassSource("MaterialSurfaceArray"));
        foreach (var layer in layers) stack.AddCompositionToArray("layers", layer);
        return stack;
    }

    /// <summary>Index of the first layer that shades; the ones before it only set the surface's color, normal and so on.</summary>
    private static int ShadingLayer(List<ShaderSource> layers)
    {
        var index = layers.FindIndex(layer => ClassName(layer) is "MaterialSurfaceLightingAndShading" or "MaterialSurfaceShadingBlend");
        return index < 0 ? layers.Count : index;
    }

    private static string ClassName(ShaderSource source) => source switch
    {
        ShaderMixinSource { Mixins.Count: > 0 } mixin => mixin.Mixins[0].ClassName,
        ShaderClassCode code => code.ClassName,
        _ => null,
    };

    /// <summary>
    /// The mesh's draw call with its bone indices and weights bound a second time under the names the dust layers read
    /// (Stride's skinning keeps the first ones to itself). A mesh without bones gets one that moves all of it.
    /// </summary>
    private MeshDraw WithDustNames(MeshDraw draw)
    {
        var buffers = new List<VertexBufferBinding>(draw.VertexBuffers);
        VertexBufferBinding? named = null;
        foreach (var binding in draw.VertexBuffers)
        {
            if (!binding.Declaration.TryGetElement("BLENDINDICES", 0, out var bones) || !binding.Declaration.TryGetElement("BLENDWEIGHT", 0, out var weights)) continue;
            named = new VertexBufferBinding(binding.Buffer, new VertexDeclaration(
                new[]
                {
                    new VertexElement("DUSTBONES", 0, bones.VertexElement.Format, bones.Offset),
                    new VertexElement("DUSTWEIGHTS", 0, weights.VertexElement.Format, weights.Offset),
                }, 0, binding.Stride), binding.Count, binding.Stride, binding.Offset);
        }
        buffers.Add(named ?? new VertexBufferBinding(rigidWeights, RigidWeight.Layout, 1, 0));
        return new MeshDraw
        {
            PrimitiveType = draw.PrimitiveType,
            DrawCount = draw.DrawCount,
            StartLocation = draw.StartLocation,
            VertexBuffers = buffers.ToArray(),
            IndexBuffer = draw.IndexBuffer,
        };
    }

    /// <summary>Spreads the grains evenly over a mesh: three corners each, with the place on the surface they come off.</summary>
    private void BuildGrains(Part part, Surface surface, int count, Random random)
    {
        var elements = new List<VertexElement>
        {
            new("POSITION", 0, PixelFormat.R32G32B32_Float, 0),
            new("NORMAL", 0, PixelFormat.R32G32B32_Float, 12),
            new("DUSTBONES", 0, PixelFormat.R16G16B16A16_UInt, 24),
            new("DUSTWEIGHTS", 0, PixelFormat.R16G16B16A16_UNorm, 32),
            new("DUSTRANDOM", 0, PixelFormat.R16G16B16A16_UNorm, 40),
            new("DUSTCORNER", 0, PixelFormat.R32G32_Float, 48),
        };
        var stride = 56;
        foreach (var extra in surface.Extras)
        {
            elements.Add(new VertexElement(extra.Name, extra.Index, extra.Format, stride));
            stride += extra.Format.SizeInBytes;
        }

        var data = new byte[count * 3 * stride];
        part.Probes = new Probe[Math.Min(count, ProbeCount)];
        Span<Vector4> extras = stackalloc Vector4[surface.Extras.Count];
        for (var i = 0; i < count; i++)
        {
            // One grain in each of the equal pieces of the surface: random, but without gaps and heaps.
            surface.Sample((i + random.NextDouble()) / count, random, out var probe, out var normal, extras);
            if (i * part.Probes.Length / count is var slot && (i == 0 || slot != (i - 1) * part.Probes.Length / count)) part.Probes[slot] = probe;

            var first = data.AsSpan(i * 3 * stride, stride);
            MemoryMarshal.Write(first, in probe.Position);
            MemoryMarshal.Write(first[12..], in normal);
            for (var k = 0; k < 4; k++)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(first[(24 + k * 2)..], (ushort)probe.Bones[k]);
                BinaryPrimitives.WriteUInt16LittleEndian(first[(32 + k * 2)..], (ushort)MathF.Round(probe.Weights[k] * 65535f));
                BinaryPrimitives.WriteUInt16LittleEndian(first[(40 + k * 2)..], (ushort)random.Next(65536));
            }
            var at = 56;
            for (var k = 0; k < extras.Length; k++)
            {
                var size = surface.Extras[k].Format.SizeInBytes;
                MemoryMarshal.AsBytes(extras.Slice(k, 1))[..size].CopyTo(first[at..]);
                at += size;
            }
            for (var corner = 0; corner < 3; corner++)
            {
                var vertex = data.AsSpan((i * 3 + corner) * stride, stride);
                if (corner > 0) first.CopyTo(vertex);
                MemoryMarshal.Write(vertex[48..], in Corners[corner]);
            }
        }

        part.GrainVertices = count * 3;
        part.Grains = Buffer.Vertex.New(GraphicsDevice, data);
        var reach = new Vector3(Reach / ScaleOf(Entity.Transform.WorldMatrix));
        part.DustMesh = new Mesh
        {
            Draw = new MeshDraw
            {
                PrimitiveType = PrimitiveType.TriangleList,
                VertexBuffers = new[] { new VertexBufferBinding(part.Grains, new VertexDeclaration(elements.ToArray(), 0, stride), count * 3, stride) },
            },
            BoundingBox = new BoundingBox(-reach, reach),
            BoundingSphere = new BoundingSphere(Vector3.Zero, reach.Length()),
        };
    }

    /// <summary>The corners of a triangle around a disc of radius 1.</summary>
    private static readonly Vector2[] Corners = { new(0f, 2f), new(1.7320508f, -1f), new(-1.7320508f, -1f) };

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct RigidWeight
    {
        public uint Bones;
        public Color Weights;

        public static readonly VertexDeclaration Layout = new(
            new[]
            {
                new VertexElement("DUSTBONES", 0, PixelFormat.R8G8B8A8_UInt, 0),
                new VertexElement("DUSTWEIGHTS", 0, PixelFormat.R8G8B8A8_UNorm, 4),
            }, 0, 0);
    }

    /// <summary>A mesh's triangles, read back to pick evenly spread points on them.</summary>
    private sealed class Surface
    {
        /// <summary>A texture coordinate or color the material may read: the grains carry it along.</summary>
        public readonly record struct Extra(string Name, int Index)
        {
            public PixelFormat Format => Name == "TEXCOORD" ? PixelFormat.R32G32_Float : PixelFormat.R32G32B32A32_Float;
        }

        public readonly List<Extra> Extras = new();
        public readonly double Area;
        public float WorldArea;

        private readonly int[] indices;
        private readonly Vector4[] positions;
        private readonly Vector4[] normals;
        private readonly Vector4[] bones;
        private readonly Vector4[] weights;
        private readonly List<Vector4[]> extraValues = new();
        private readonly double[] areaUpTo;

        public Surface(Mesh mesh, IServiceRegistry services)
        {
            var draw = mesh.Draw;
            indices = new int[draw.DrawCount];
            if (draw.IndexBuffer != null)
            {
                draw.IndexBuffer.AsReadable(services, out var helper, out var count);
                var all = new int[count];
                helper.CopyTo(all);
                Array.Copy(all, draw.StartLocation, indices, 0, indices.Length);
            }
            else
            {
                for (var i = 0; i < indices.Length; i++) indices[i] = draw.StartLocation + i;
            }

            foreach (var binding in draw.VertexBuffers)
            {
                binding.AsReadable(services, out var helper, out _);
                foreach (var element in binding.Declaration.EnumerateWithOffsets())
                {
                    var (name, index) = (element.VertexElement.SemanticName, element.VertexElement.SemanticIndex);
                    switch (name)
                    {
                        case "POSITION" when index == 0: positions = Read(helper, element); break;
                        case "NORMAL" when index == 0: normals = Read(helper, element); break;
                        case "BLENDINDICES" when index == 0: bones = Read(helper, element); break;
                        case "BLENDWEIGHT" when index == 0: weights = Read(helper, element); break;
                        case "TEXCOORD" or "COLOR":
                            Extras.Add(new Extra(name, index));
                            extraValues.Add(Read(helper, element));
                            break;
                    }
                }
            }

            areaUpTo = new double[indices.Length / 3];
            for (var i = 0; i < areaUpTo.Length; i++)
            {
                var a = positions[indices[i * 3]].XYZ();
                Area += Vector3.Cross(positions[indices[i * 3 + 1]].XYZ() - a, positions[indices[i * 3 + 2]].XYZ() - a).Length() * 0.5;
                areaUpTo[i] = Area;
            }
        }

        /// <summary>A random point in the piece of the surface at <paramref name="share"/> (0 to 1) of its area.</summary>
        public void Sample(double share, Random random, out Probe probe, out Vector3 normal, Span<Vector4> extras)
        {
            var triangle = Array.BinarySearch(areaUpTo, share * Area);
            if (triangle < 0) triangle = Math.Min(~triangle, areaUpTo.Length - 1);
            int a = indices[triangle * 3], b = indices[triangle * 3 + 1], c = indices[triangle * 3 + 2];
            var root = MathF.Sqrt(random.NextSingle());
            var second = random.NextSingle();
            float u = 1f - root, v = root * (1f - second), w = root * second;

            Vector4 Blend(Vector4[] values) => values[a] * u + values[b] * v + values[c] * w;

            normal = normals != null ? Vector3.Normalize(Blend(normals).XYZ()) : Vector3.UnitY;
            for (var i = 0; i < extras.Length; i++) extras[i] = Blend(extraValues[i]);
            probe = new Probe { Position = Blend(positions).XYZ(), Weights = Vector4.UnitX };
            if (bones == null) return;

            // The strongest four of the bones that move the three corners.
            Span<(int Bone, float Weight)> merged = stackalloc (int, float)[12];
            var count = 0;
            foreach (var (vertex, part) in stackalloc[] { (a, u), (b, v), (c, w) })
            {
                for (var k = 0; k < 4; k++)
                {
                    var weight = weights[vertex][k] * part;
                    if (weight <= 0f) continue;
                    var bone = (int)bones[vertex][k];
                    var at = 0;
                    while (at < count && merged[at].Bone != bone) at++;
                    if (at == count) merged[count++] = (bone, 0f);
                    merged[at].Weight += weight;
                }
            }
            merged = merged[..count];
            merged.Sort(static (x, y) => y.Weight.CompareTo(x.Weight));
            var sum = 0f;
            for (var k = 0; k < Math.Min(count, 4); k++) sum += merged[k].Weight;
            var strongest = Int4.Zero;
            probe.Weights = Vector4.Zero;
            for (var k = 0; k < Math.Min(count, 4); k++)
            {
                strongest[k] = merged[k].Bone;
                probe.Weights[k] = merged[k].Weight / sum;
            }
            probe.Bones = strongest;
        }

        private static Vector4[] Read(VertexBufferHelper helper, VertexElementWithOffset element)
        {
            var data = helper.DataInner;
            var values = new Vector4[helper.Binding.Count];
            for (var i = 0; i < values.Length; i++)
            {
                var at = data[(i * helper.Binding.Stride + element.Offset)..];
                values[i] = element.VertexElement.Format switch
                {
                    PixelFormat.R32G32_Float => new Vector4(MemoryMarshal.Read<Vector2>(at), 0f, 0f),
                    PixelFormat.R32G32B32_Float => new Vector4(MemoryMarshal.Read<Vector3>(at), 0f),
                    PixelFormat.R32G32B32A32_Float => MemoryMarshal.Read<Vector4>(at),
                    PixelFormat.R16G16_Float => new Vector4((Vector2)MemoryMarshal.Read<Half2>(at), 0f, 0f),
                    PixelFormat.R16G16B16A16_Float => (Vector4)MemoryMarshal.Read<Half4>(at),
                    PixelFormat.R8G8B8A8_UNorm => new Vector4(at[0], at[1], at[2], at[3]) / 255f,
                    PixelFormat.R8G8B8A8_UNorm_SRgb => new Color4(at[0] / 255f, at[1] / 255f, at[2] / 255f, at[3] / 255f).ToLinear().ToVector4(),
                    PixelFormat.R8G8B8A8_UInt => new Vector4(at[0], at[1], at[2], at[3]),
                    PixelFormat.R16G16B16A16_UInt => new Vector4(U16(at, 0), U16(at, 1), U16(at, 2), U16(at, 3)),
                    PixelFormat.R16G16B16A16_UNorm => new Vector4(U16(at, 0), U16(at, 1), U16(at, 2), U16(at, 3)) / 65535f,
                    var format => throw new NotSupportedException($"DustDissolve: vertex format {format} of {element.VertexElement.SemanticName}."),
                };
            }
            return values;

            static float U16(Span<byte> at, int i) => BinaryPrimitives.ReadUInt16LittleEndian(at[(i * 2)..]);
        }
    }
}
