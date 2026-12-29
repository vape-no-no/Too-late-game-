using System;
using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Graphics;
using Stride.Physics;
using Stride.Rendering;
using Stride.Rendering.Lights;
using Buffer = Stride.Graphics.Buffer;

namespace TooLate;

/// <summary>
/// The player's own breath in freezing air. Put this on the Camera entity: while <see cref="Active"/> is true a soft puff
/// of condensation leaves the mouth every few seconds. It comes into view at the bottom centre, thin like air blown through
/// the lips, widens as it goes forward, curls, slows, rises a little and dissolves. As long as he breathes out it hangs on
/// the mouth and follows the head; what has left the mouth belongs to the world, stays behind when the player turns or
/// walks, and spreads along a wall instead of going through it.
/// </summary>
/// <remarks>
/// A puff is a chain of <see cref="BlobsPerPuff"/> bits of air that the mouth lets go one after the other, moved here every
/// frame. <see cref="ColdBreathRenderFeature"/> draws the tube through them as a small volume of fog lit by the lights
/// around it (the flashlight above all), so without light there is next to nothing to see. Everything stands still
/// while <see cref="GameAudio.Paused"/>.
/// </remarks>
public class ColdBreath : SyncScript
{
    internal const int BlobsPerPuff = 14;
    /// <summary>Puffs in the air at once: more than the shortest interval and the longest lifetime can overlap.</summary>
    private const int MaxPuffs = 4;
    /// <summary>The mouth relative to the eyes (view space).</summary>
    private static readonly Vector3 Mouth = new(0f, -0.07f, -0.08f);
    /// <summary>
    /// With a wide field of view the mouth itself would be in the picture and the breath would begin in mid-air, so it
    /// starts this much (tangent of the angle) below the bottom edge.
    /// </summary>
    private const float BelowView = 1.12f;
    /// <summary>How far below the view direction the breath is blown (degrees), and how much each blob strays from it.</summary>
    private const float DownAngle = 14f;
    private const float Spread = 0.06f;
    /// <summary>How far the direction a blob strays in turns from one blob to the next (radians): the breath curls like a screw.</summary>
    private const float CurlTurn = 1.7f;
    /// <summary>Seconds one exhale lasts: the last blob leaves the mouth this long after the first.</summary>
    private const float ExhaleTime = 0.75f;
    /// <summary>How quickly the still air of the room stops the breath (1/s), and how it lifts it (m/s²): it is warmer.</summary>
    private const float Drag = 2.6f;
    /// <summary>The same for the speed of a walking player that his breath takes along: the air around him moves with him a little.</summary>
    private const float CarriedDrag = 1.3f;
    private const float Lift = 0.14f;
    /// <summary>
    /// Radius (meters) of the breath between the lips, and how much it grows per meter flown (more and more, so it opens
    /// up in the view too), and per second. Much thinner at the lips it looks like the smoke of a cigarette.
    /// </summary>
    private const float StartRadius = 0.011f;
    private const float GrowthPerMeter = 0.15f;
    private const float MoreGrowthPerMeter = 0.035f;
    private const float GrowthPerSecond = 0.035f;
    /// <summary>The air is still warm and clear between the lips; at this radius (meters) the fog is thickest, then it thins out as it widens.</summary>
    private const float NormalRadius = 0.07f;
    /// <summary>Share of the fog, and of the wisps in it, that is there between the lips already.</summary>
    private const float LipFog = 0.2f;
    private const float LipWisps = 0.55f;
    /// <summary>Size (meters) of the noise in a young breath, and how it slides (repeats per second) so the wisps curl.</summary>
    private const float NoiseLength = 0.147f;
    /// <summary>How much the noise grows per meter the front of the breath widens.</summary>
    private const float NoiseGrowth = 1.26f;
    private static readonly Vector3 NoiseSlide = new(0.05f, -0.12f, 0.08f);
    /// <summary>Camera moves faster than this (m/s) are respawns, not walking.</summary>
    private const float MaxCarriedSpeed = 8f;
    /// <summary>How far ahead (meters) a blob looks for a wall when it leaves the mouth.</summary>
    private const float WallReach = 2f;
    /// <summary>Everything but the player's own capsule stops the breath.</summary>
    private const CollisionFilterGroupFlags Walls = CollisionFilterGroupFlags.AllFilter & ~CollisionFilterGroupFlags.CharacterFilter;
    /// <summary>Seconds of <see cref="Active"/> after which the breathing is at its fastest.</summary>
    private const float FearTime = 10f;
    /// <summary>Frames the invisible prewarm breath is drawn (the graphics driver finishes a shader on its first draws).</summary>
    private const int PrewarmFrames = 3;

    /// <summary>Seconds from one exhale to the next when the cold sets in.</summary>
    public float Interval { get; set; } = 3.2f;
    /// <summary>Seconds from one exhale to the next after ten seconds of it: fear makes him breathe faster.</summary>
    public float FearInterval { get; set; } = 2.75f;
    /// <summary>Size of a puff, 1 = normal.</summary>
    public float PuffSize { get; set; } = 1f;
    /// <summary>How thick the fog is, 1 = normal, 0 = invisible.</summary>
    public float Opacity { get; set; } = 1f;
    /// <summary>Speed (m/s) the breath leaves the mouth with.</summary>
    public float Speed { get; set; } = 1.7f;
    /// <summary>Seconds from the start of an exhale until its puff is gone.</summary>
    public float Lifetime { get; set; } = 2.2f;
    /// <summary>Seconds the puffs in the air take to vanish once <see cref="Active"/> is false: the cold leaves the room.</summary>
    public float ClearTime { get; set; } = 0.5f;

    /// <summary>The room is freezing cold: the player's breath shows. Turned off, the puffs in the air thin out within <see cref="ClearTime"/>.</summary>
    [DataMemberIgnore]
    public bool Active { get; set; }

    private struct Blob
    {
        public bool Out;            // it has left the mouth
        public float Leaves;        // seconds into the exhale
        public Vector3 Position;
        public Vector3 Velocity;    // of its own, blown and rising
        public Vector3 Carried;     // the player's speed when it left the mouth
        public Vector3 Curl;        // sideways direction it swirls in
        public float Flown;         // meters, without the way it was carried
        public Vector3 WallNormal;  // zero: no wall ahead
        public Vector3 WallPoint;
    }

    private sealed class Puff
    {
        public readonly Blob[] Blobs = new Blob[BlobsPerPuff];
        public float Age = float.MaxValue;
        public float Strength;
        public float Cold;          // 1 in the freezing room, falls to 0 once the cold leaves
        public Vector3 NoiseOrigin; // moves with the average of the blobs
        public Vector3 Lips;        // where the mouth is while he breathes out
    }

    private readonly Puff[] puffs = new Puff[MaxPuffs];
    private int nextPuff;
    private readonly Random random = new();
    private bool wasActive;
    private float activeTime;
    private float untilNext;
    private Vector3? lastEye;
    private CameraComponent cameraComponent;
    private Vector3 mouth;
    private int prewarmFrames;

    private RenderColdBreath renderBreath;
    private VisibilityGroup visibilityGroup;

    public ColdBreath()
    {
        // After GameManager (20), so Active and this frame's pause and camera are in before the breath moves.
        Priority = 26;
    }

    public override void Start()
    {
        for (var i = 0; i < puffs.Length; i++) puffs[i] = new Puff();
        cameraComponent = Entity.Get<CameraComponent>();
        renderBreath = new RenderColdBreath(MaxPuffs) { Enabled = false };
        Prewarm();
    }

    public override void Cancel()
    {
        visibilityGroup?.RenderObjects.Remove(renderBreath);
        visibilityGroup = null;
        renderBreath = null;
    }

    /// <summary>
    /// Makes sure the first puff doesn't cost a hitch: loads the shader (compiling it the first time ever) and draws an
    /// invisible breath for a few frames. It runs by itself when the script starts; call it again behind any loading screen.
    /// </summary>
    public void Prewarm() => prewarmFrames = PrewarmFrames;

    public override void Update()
    {
        if (visibilityGroup == null && !Attach()) return;
        Entity.Transform.UpdateWorldMatrix();
        ref var camera = ref Entity.Transform.WorldMatrix;
        if (GameAudio.Paused) lastEye = null;
        else Breathe(camera, (float)Game.UpdateTime.Elapsed.TotalSeconds);
        FillRenderObject(camera.TranslationVector);
    }

    /// <summary>One step of time: starts the puffs and moves the ones in the air.</summary>
    private void Breathe(in Matrix camera, float dt)
    {
        var eye = camera.TranslationVector;
        var carried = lastEye is { } last && dt > 0f ? (eye - last) / dt : Vector3.Zero;
        if (carried.LengthSquared() > MaxCarriedSpeed * MaxCarriedSpeed) carried = Vector3.Zero;
        lastEye = eye;
        var edge = MathF.Tan(MathUtil.DegreesToRadians((cameraComponent?.VerticalFieldOfView ?? 70f) * 0.5f));
        mouth = new Vector3(Mouth.X, Mouth.Y, Math.Max(Mouth.Z, Mouth.Y / (edge * BelowView)));

        if (Active)
        {
            if (!wasActive) activeTime = untilNext = 0f;
            activeTime += dt;
            untilNext -= dt;
            if (untilNext <= 0f)
            {
                BeginPuff();
                var fear = MathUtil.Clamp(activeTime / FearTime, 0f, 1f);
                untilNext = MathUtil.Lerp(Interval, FearInterval, fear) * RandomRange(0.95f, 1.05f);
            }
        }
        wasActive = Active;

        for (var i = 0; i < puffs.Length; i++)
            if (puffs[i].Age < Lifetime) MovePuff(puffs[i], camera, carried, dt);
    }

    /// <summary>Hands the breath to the renderer of the scene the camera is in; false until the scene has been drawn once.</summary>
    private bool Attach()
    {
        var renderSystem = SceneSystem.GraphicsCompositor?.RenderSystem;
        if (renderSystem == null) return false;
        foreach (var group in SceneSystem.SceneInstance.VisibilityGroups)
        {
            if (group.RenderSystem != renderSystem) continue;
            ColdBreathRenderFeature.AddTo(renderSystem, Flashlight.FindForwardRenderer(SceneSystem.GraphicsCompositor.Game)?.TransparentRenderStage);
            visibilityGroup = group;
            renderBreath.VisibilityGroup = group;
            group.RenderObjects.Add(renderBreath);
            return true;
        }
        return false;
    }

    private void BeginPuff()
    {
        var puff = puffs[nextPuff];
        nextPuff = (nextPuff + 1) % puffs.Length;
        puff.Age = 0f;
        puff.Strength = RandomRange(0.88f, 1.05f);
        puff.Cold = 1f;
        var turn = RandomRange(0f, MathUtil.TwoPi);
        for (var i = 0; i < puff.Blobs.Length; i++)
        {
            var share = i / (float)(puff.Blobs.Length - 1);
            var angle = turn + i * CurlTurn;
            puff.Blobs[i] = new Blob { Leaves = ExhaleTime * share, Curl = new Vector3(MathF.Cos(angle), MathF.Sin(angle), 0f) };
        }
    }

    private void MovePuff(Puff puff, in Matrix camera, Vector3 carried, float dt)
    {
        puff.Age += dt;
        puff.Lips = Vector3.TransformCoordinate(mouth, camera);
        // A puff that has begun to clear goes on clearing, even if the cold comes back.
        if (!Active || puff.Cold < 1f) puff.Cold = ClearTime > 0f ? Math.Max(puff.Cold - dt / ClearTime, 0f) : 0f;
        var moved = Vector3.Zero;
        var count = 0;
        for (var i = 0; i < puff.Blobs.Length; i++)
        {
            ref var blob = ref puff.Blobs[i];
            var step = dt;
            if (!blob.Out)
            {
                // The later ones are still in the mouth too; without the cold they don't show any more.
                if (puff.Age < blob.Leaves || puff.Cold < 1f) break;
                Release(ref blob, puff.Lips, camera, carried);
                step = puff.Age - blob.Leaves;
            }

            blob.Velocity *= MathF.Exp(-Drag * step);
            blob.Carried *= MathF.Exp(-CarriedDrag * step);
            blob.Velocity.Y += Lift * step;
            // The swirl fades with the speed; it rolls the breath up at the front.
            var speed = blob.Velocity.Length();
            var move = (blob.Velocity + blob.Carried + blob.Curl * (speed * Spread)) * step;
            blob.Position += move;
            blob.Flown += speed * step;
            if (blob.WallNormal != Vector3.Zero) KeepOffWall(ref blob, puff.Age);
            moved += move;
            count++;
        }
        puff.NoiseOrigin = count == 1 ? puff.Blobs[0].Position : puff.NoiseOrigin + moved / count;
    }

    /// <summary>A blob leaves the mouth, wherever the mouth is and faces now.</summary>
    private void Release(ref Blob blob, Vector3 lips, in Matrix camera, Vector3 carried)
    {
        blob.Out = true;
        blob.Position = lips;
        var angle = MathUtil.DegreesToRadians(DownAngle);
        var direction = Vector3.TransformNormal(new Vector3(0f, -MathF.Sin(angle), -MathF.Cos(angle)), camera);
        blob.Curl = Vector3.TransformNormal(blob.Curl, camera);
        // An exhale starts with a push and runs out of air.
        var push = MathUtil.Lerp(1.1f, 0.5f, blob.Leaves / ExhaleTime) * RandomRange(0.92f, 1.08f);
        blob.Velocity = direction * (Speed * push);
        blob.Carried = carried;

        var hit = this.GetSimulation()?.Raycast(blob.Position, blob.Position + direction * WallReach, CollisionFilterGroups.DefaultFilter, Walls) ?? default;
        if (!hit.Succeeded) return;
        blob.WallNormal = hit.Normal;
        blob.WallPoint = hit.Point;
    }

    /// <summary>The breath piles up in front of a wall and spreads along it.</summary>
    private void KeepOffWall(ref Blob blob, float age)
    {
        var gap = Vector3.Dot(blob.Position - blob.WallPoint, blob.WallNormal);
        var room = 0.45f * Radius(blob, age);
        if (gap >= room) return;
        blob.Position += blob.WallNormal * (room - gap);
        blob.Carried -= blob.WallNormal * Math.Min(Vector3.Dot(blob.Carried, blob.WallNormal), 0f);
        var into = -Vector3.Dot(blob.Velocity, blob.WallNormal);
        if (into <= 0f) return;
        var aside = blob.Curl - blob.WallNormal * Vector3.Dot(blob.Curl, blob.WallNormal);
        blob.Velocity += blob.WallNormal * into + aside * (0.25f * into);
    }

    private float Radius(in Blob blob, float age)
        => (StartRadius + (GrowthPerMeter + MoreGrowthPerMeter * blob.Flown) * blob.Flown + GrowthPerSecond * (age - blob.Leaves)) * PuffSize;

    /// <summary>This frame's blobs and the box around each puff, oldest puff first (it is the farthest away).</summary>
    private void FillRenderObject(Vector3 eye)
    {
        renderBreath.VolumeCount = 0;
        var minimum = new Vector3(float.MaxValue);
        var maximum = new Vector3(float.MinValue);
        for (var i = 0; i < puffs.Length; i++)
        {
            var puff = puffs[(nextPuff + i) % puffs.Length];
            if (puff.Age >= Lifetime || puff.Cold <= 0f || !puff.Blobs[0].Out) continue;

            ref var volume = ref renderBreath.Volumes[renderBreath.VolumeCount++];
            // It dissolves into wisps toward the end.
            var life = puff.Age / Lifetime;
            var front = Radius(puff.Blobs[0], puff.Age) / PuffSize;
            volume.Density = Opacity * puff.Strength * (1f - MathUtil.Clamp((life - 0.35f) / 0.65f, 0f, 1f)) * MathUtil.SmoothStep(puff.Cold);
            volume.NoiseOrigin = puff.NoiseOrigin;
            volume.NoiseScale = 1f / ((NoiseLength + NoiseGrowth * front) * PuffSize);
            volume.NoiseDrift = new Vector3(puff.Strength * 37f) + NoiseSlide * puff.Age;
            volume.Minimum = new Vector3(float.MaxValue);
            volume.Maximum = new Vector3(float.MinValue);
            volume.PointCount = 0;
            var erosion = MathUtil.Lerp(1.1f, 1.8f, life) + 0.5f * (1f - puff.Cold);
            foreach (ref readonly var blob in puff.Blobs.AsSpan())
            {
                if (!blob.Out) break;
                AddPoint(ref volume, blob.Position, Radius(blob, puff.Age), erosion, eye);
            }
            // While he breathes out the last bit of air still hangs on the lips.
            if (puff.Age < ExhaleTime && puff.Cold >= 1f) AddPoint(ref volume, puff.Lips, StartRadius * PuffSize, erosion, eye);
            minimum = Vector3.Min(minimum, volume.Minimum);
            maximum = Vector3.Max(maximum, volume.Maximum);
        }

        if (prewarmFrames > 0)
        {
            prewarmFrames--;
            if (renderBreath.VolumeCount == 0) (minimum, maximum) = renderBreath.FillInvisible(eye);
        }
        renderBreath.Enabled = renderBreath.VolumeCount > 0;
        if (renderBreath.Enabled) renderBreath.BoundingBox = new BoundingBoxExt(minimum, maximum);
    }

    private void AddPoint(ref BreathVolume volume, Vector3 position, float radius, float erosion, Vector3 eye)
    {
        var size = radius / PuffSize;
        var formed = Math.Min(size / NormalRadius, 1f);
        // Walking through an older puff, the fog right around the head would white out the view.
        var room = MathUtil.SmoothStep(MathUtil.Clamp(Vector3.Distance(position, eye) / radius - 0.8f, 0f, 1f));
        volume.Points[volume.PointCount] = new Vector4(position, radius);
        volume.PointFog[volume.PointCount++] = new Vector4(
            MathUtil.Lerp(LipFog, 1f, formed) * NormalRadius / Math.Max(size, NormalRadius) * room,
            MathUtil.Lerp(LipWisps, 1f, formed) * erosion, 0f, 0f);
        volume.Minimum = Vector3.Min(volume.Minimum, position - new Vector3(radius));
        volume.Maximum = Vector3.Max(volume.Maximum, position + new Vector3(radius));
    }

    private float RandomRange(float min, float max) => min + (float)random.NextDouble() * (max - min);
}

/// <summary>One puff as the renderer draws it, in world space: a tube through a chain of points, the front first.</summary>
internal struct BreathVolume
{
    /// <summary>Points in the longest chain, the blobs and the lips (the size of Points in the shader).</summary>
    public const int MaxPoints = ColdBreath.BlobsPerPuff + 1;

    public Vector4[] Points;   // position, radius
    public Vector4[] PointFog; // thickness, how deep the noise eats into it
    public int PointCount;
    public float Density;
    public Vector3 NoiseOrigin;
    public float NoiseScale;
    public Vector3 NoiseDrift;
    public Vector3 Minimum;
    public Vector3 Maximum;
}

/// <summary>All the breath in the air, drawn by <see cref="ColdBreathRenderFeature"/>.</summary>
internal sealed class RenderColdBreath : RenderObject
{
    public readonly BreathVolume[] Volumes;
    public int VolumeCount;
    /// <summary>The group it is drawn with; it knows the lights of the scene.</summary>
    public VisibilityGroup VisibilityGroup;

    public RenderColdBreath(int capacity)
    {
        Volumes = new BreathVolume[capacity];
        for (var i = 0; i < capacity; i++)
        {
            Volumes[i].Points = new Vector4[BreathVolume.MaxPoints];
            Volumes[i].PointFog = new Vector4[BreathVolume.MaxPoints];
        }
    }

    /// <summary>A breath without any fog around the eyes, so the whole shader runs but nothing shows; returns its box.</summary>
    public (Vector3 Minimum, Vector3 Maximum) FillInvisible(Vector3 eye)
    {
        const float radius = 0.5f;
        ref var volume = ref Volumes[0];
        volume.Points[0] = volume.Points[1] = new Vector4(eye, radius);
        volume.PointCount = 2;
        volume.Density = 0f;
        volume.Minimum = eye - new Vector3(radius);
        volume.Maximum = eye + new Vector3(radius);
        VolumeCount = 1;
        return (volume.Minimum, volume.Maximum);
    }
}

/// <summary>
/// Draws the breath at the end of the transparent stage, so the light shafts, the tone mapping and the film grain lie over
/// it like over everything else: the fog at half size (shader ColdBreathVolume), then that over the picture (shader
/// ColdBreathComposite). It stays in the game's renderer once it is added, like Stride's own features, and does nothing
/// while there is no breath.
/// </summary>
internal sealed class ColdBreathRenderFeature : RootRenderFeature
{
    /// <summary>Lights a puff is lit by, the strongest ones where it is (LightPosition and the others in the shader have this size).</summary>
    private const int MaxLights = 4;
    /// <summary>Texels per side of the noise.</summary>
    private const int NoiseSize = 64;
    /// <summary>Meters between two samples along a view ray, and the distance below which they get closer the closer they are.</summary>
    private const float StepLength = 0.045f;
    private const float FineDistance = 0.2f;
    /// <summary>Light scattered per meter of the thickest fog.</summary>
    private const float Density = 4.75f;
    /// <summary>How much of the light it takes from the background; less than it scatters, or it looks like smoke.</summary>
    private const float Occlusion = 0.55f;
    /// <summary>Brightness of the fog in a light of intensity 1.</summary>
    private const float Brightness = 0.0095f;
    /// <summary>Share of a light that reaches the breath from the walls around it, outside the beam.</summary>
    private const float Bounce = 0.135f;
    /// <summary>A spot light's cone starts this far (meters) behind the light.</summary>
    private const float LensDepth = 0.06f;
    /// <summary>Droplets are white with a breath of blue.</summary>
    private static readonly Color3 Tint = new(0.86f, 0.95f, 1f);

    private DynamicEffectInstance effect;
    private DynamicEffectInstance composite;
    private MutablePipelineState pipeline;
    private MutablePipelineState compositePipeline;
    /// <summary>The breath alone, at half the size of the picture: it is soft, and the fog costs a quarter.</summary>
    private Texture small;
    private Buffer corners;
    private Buffer faces;
    private Texture noise;
    private Texture sceneDepth;

    // Reused every frame.
    private readonly Vector4[] points = new Vector4[BreathVolume.MaxPoints];
    private readonly Vector4[] pieces = new Vector4[BreathVolume.MaxPoints];
    private readonly RenderLight[] lights = new RenderLight[MaxLights];
    private readonly float[] lightShares = new float[MaxLights];
    private readonly Vector4[] lightPositions = new Vector4[MaxLights];
    private readonly Vector4[] lightDirections = new Vector4[MaxLights];
    private readonly Vector4[] lightColors = new Vector4[MaxLights];
    private readonly Vector4[] lightCones = new Vector4[MaxLights];

    public override Type SupportedRenderObjectType => typeof(RenderColdBreath);

    public ColdBreathRenderFeature()
    {
        SortKey = 224; // after the glass and the particles
    }

    /// <summary>Adds the feature to <paramref name="renderSystem"/> if it isn't there yet.</summary>
    public static void AddTo(RenderSystem renderSystem, RenderStage stage)
    {
        foreach (var existing in renderSystem.RenderFeatures)
            if (existing is ColdBreathRenderFeature) return;
        var feature = new ColdBreathRenderFeature();
        feature.RenderStageSelectors.Add(new SimpleGroupToRenderStageSelector { RenderStage = stage });
        renderSystem.RenderFeatures.Add(feature);
    }

    protected override void InitializeCore()
    {
        base.InitializeCore();
        var device = RenderSystem.GraphicsDevice;
        effect = new DynamicEffectInstance("ColdBreathVolume");
        effect.Initialize(Context.Services);
        composite = new DynamicEffectInstance("ColdBreathComposite");
        composite.Initialize(Context.Services);

        // The box around a puff. Only its far sides are drawn, so it also works with the camera inside.
        corners = Buffer.Vertex.New(device, new Vector4[]
        {
            new(-1, -1, -1, 1), new(1, -1, -1, 1), new(1, 1, -1, 1), new(-1, 1, -1, 1),
            new(-1, -1, 1, 1), new(1, -1, 1, 1), new(1, 1, 1, 1), new(-1, 1, 1, 1),
        });
        faces = Buffer.Index.New(device, new ushort[]
        {
            0, 1, 2, 0, 2, 3, 5, 4, 7, 5, 7, 6, 4, 0, 3, 4, 3, 7, 1, 5, 6, 1, 6, 2, 3, 2, 6, 3, 6, 7, 4, 5, 1, 4, 1, 0,
        });
        noise = Texture.New3D(device, NoiseSize, NoiseSize, NoiseSize, PixelFormat.R8G8B8A8_UNorm, BreathNoise.Build(NoiseSize));

        pipeline = NewPipeline(device);
        compositePipeline = NewPipeline(device);
    }

    private static MutablePipelineState NewPipeline(GraphicsDevice device)
    {
        var pipeline = new MutablePipelineState(device);
        pipeline.State.InputElements = new VertexDeclaration(VertexElement.Position<Vector4>()).CreateInputElements();
        pipeline.State.PrimitiveType = PrimitiveType.TriangleList;
        pipeline.State.BlendState = BlendStates.AlphaBlend; // premultiplied
        pipeline.State.RasterizerState = RasterizerStates.CullFront;
        pipeline.State.DepthStencilState = DepthStencilStates.None; // the shaders look at the scene's depth themselves
        return pipeline;
    }

    public override void Unload()
    {
        effect?.Dispose();
        composite?.Dispose();
        small?.Dispose();
        small = null;
        corners?.Dispose();
        faces?.Dispose();
        noise?.Dispose();
        base.Unload();
    }

    /// <summary>The renderer hands over the depth of the solid scene before the transparent stage.</summary>
    public override void BindPerViewShaderResource(string logicalGroupName, RenderView renderView, GraphicsResource resource)
    {
        if (logicalGroupName == "Depth") sceneDepth = (Texture)resource;
    }

    public override void Draw(RenderDrawContext context, RenderView renderView, RenderViewStage renderViewStage, int startIndex, int endIndex)
    {
        for (var i = startIndex; i < endIndex; i++)
            DrawBreath(context, renderView, (RenderColdBreath)GetRenderNode(renderViewStage.SortedRenderNodes[i].RenderNode).RenderObject);
    }

    private void DrawBreath(RenderDrawContext context, RenderView view, RenderColdBreath breath)
    {
        var commands = context.CommandList;
        // Everything relative to the camera: exact, however far from the origin the room is.
        Matrix.Invert(ref view.View, out var camera);
        var eye = camera.TranslationVector;
        var turn = view.View;
        turn.TranslationVector = Vector3.Zero;
        Matrix.Multiply(ref turn, ref view.Projection, out var viewProjection);

        var depthToDistance = new Vector2(view.Projection.M33, view.Projection.M43);
        var lastFull = new Vector2(sceneDepth.ViewWidth - 1, sceneDepth.ViewHeight - 1);
        var width = (sceneDepth.ViewWidth + 1) / 2;
        var height = (sceneDepth.ViewHeight + 1) / 2;
        if (small == null || small.Width != width || small.Height != height)
        {
            small?.Dispose();
            small = Texture.New2D(context.GraphicsDevice, width, height, PixelFormat.R16G16B16A16_Float, TextureFlags.ShaderResource | TextureFlags.RenderTarget);
        }

        commands.SetVertexBuffer(0, corners, 0, 16);
        commands.SetIndexBuffer(faces, 0, false);
        using (context.PushRenderTargetsAndRestore())
        {
            commands.SetRenderTargetAndViewport(null, small);
            commands.Clear(small, Color4.TransparentBlack);
            UsePipeline(context, effect, pipeline);
            DrawVolumes(context, breath, eye, ref viewProjection, camera.Forward, depthToDistance, lastFull);
        }

        UsePipeline(context, composite, compositePipeline);
        var parameters = composite.Parameters;
        parameters.Set(ColdBreathCompositeKeys.ViewProjection, ref viewProjection);
        parameters.Set(ColdBreathCompositeKeys.BoxCenter, breath.BoundingBox.Center - eye);
        parameters.Set(ColdBreathCompositeKeys.BoxExtent, breath.BoundingBox.Extent);
        parameters.Set(ColdBreathCompositeKeys.DepthToDistance, depthToDistance);
        parameters.Set(ColdBreathCompositeKeys.Farthest, Math.Max(Vector3.Dot(breath.BoundingBox.Center - eye, camera.Forward) + breath.BoundingBox.Extent.Length(), 0.1f));
        parameters.Set(ColdBreathCompositeKeys.LastSmall, new Vector2(width - 1, height - 1));
        parameters.Set(ColdBreathCompositeKeys.LastFull, lastFull);
        parameters.Set(ColdBreathCompositeKeys.Breath, small);
        parameters.Set(ColdBreathCompositeKeys.SceneDepth, sceneDepth);
        composite.Apply(context.GraphicsContext);
        commands.DrawIndexed(faces.ElementCount);
    }

    /// <summary>Loads the shader if it isn't yet, and sets it up for the current render target.</summary>
    private static void UsePipeline(RenderDrawContext context, DynamicEffectInstance shader, MutablePipelineState pipeline)
    {
        var newShader = shader.UpdateEffect(context.GraphicsDevice);
        var output = pipeline.State.Output;
        pipeline.State.Output.CaptureState(context.CommandList);
        if (newShader || !output.Equals(pipeline.State.Output))
        {
            pipeline.State.RootSignature = shader.RootSignature;
            pipeline.State.EffectBytecode = shader.Effect.Bytecode;
            pipeline.Update();
        }
        context.CommandList.SetPipelineState(pipeline.CurrentState);
    }

    private void DrawVolumes(RenderDrawContext context, RenderColdBreath breath, Vector3 eye, ref Matrix viewProjection, Vector3 forward, Vector2 depthToDistance, Vector2 lastFull)
    {
        var parameters = effect.Parameters;
        parameters.Set(ColdBreathVolumeKeys.ViewProjection, ref viewProjection);
        parameters.Set(ColdBreathVolumeKeys.ViewForward, forward);
        parameters.Set(ColdBreathVolumeKeys.DepthToDistance, depthToDistance);
        parameters.Set(ColdBreathVolumeKeys.LastFull, lastFull);
        parameters.Set(ColdBreathVolumeKeys.StepLength, StepLength);
        parameters.Set(ColdBreathVolumeKeys.FineDistance, FineDistance);
        parameters.Set(ColdBreathVolumeKeys.Occlusion, Occlusion);
        parameters.Set(ColdBreathVolumeKeys.Noise, noise);
        parameters.Set(ColdBreathVolumeKeys.SceneDepth, sceneDepth);

        for (var i = 0; i < breath.VolumeCount; i++)
        {
            ref var volume = ref breath.Volumes[i];
            var center = (volume.Minimum + volume.Maximum) * 0.5f;
            parameters.Set(ColdBreathVolumeKeys.BoxCenter, center - eye);
            parameters.Set(ColdBreathVolumeKeys.BoxExtent, (volume.Maximum - volume.Minimum) * 0.5f);
            for (var j = 0; j < volume.PointCount; j++) points[j] = volume.Points[j] - new Vector4(eye, 0f);
            for (var j = 0; j < volume.PointCount - 1; j++)
            {
                var piece = points[j + 1].XYZ() - points[j].XYZ();
                pieces[j] = new Vector4(piece, 1f / Math.Max(piece.LengthSquared(), 1e-8f));
            }
            parameters.Set(ColdBreathVolumeKeys.Points, points);
            parameters.Set(ColdBreathVolumeKeys.Pieces, pieces);
            parameters.Set(ColdBreathVolumeKeys.PointFog, volume.PointFog);
            parameters.Set(ColdBreathVolumeKeys.PointCount, volume.PointCount);
            parameters.Set(ColdBreathVolumeKeys.Density, Density * volume.Density);
            parameters.Set(ColdBreathVolumeKeys.NoiseOrigin, volume.NoiseOrigin - eye);
            parameters.Set(ColdBreathVolumeKeys.NoiseScale, volume.NoiseScale);
            parameters.Set(ColdBreathVolumeKeys.NoiseDrift, volume.NoiseDrift);
            SetLights(parameters, breath.VisibilityGroup.Tags.Get(ForwardLightingRenderFeature.CurrentLights), center, eye);
            effect.Apply(context.GraphicsContext);
            context.CommandList.DrawIndexed(faces.ElementCount);
        }
    }

    /// <summary>The lights that matter most at <paramref name="center"/>, without their shadows (a puff is close to the light it is seen in).</summary>
    private void SetLights(ParameterCollection parameters, RenderLightCollection all, Vector3 center, Vector3 eye)
    {
        var ambient = Vector3.Zero;
        var count = 0;
        for (var i = 0; i < all.Count; i++)
        {
            var light = all[i];
            var color = (Vector3)light.Color;
            if (light.Type is LightAmbient)
            {
                ambient += color;
                continue;
            }
            if (Reach(light.Type) is not { } range) continue;

            var squared = Vector3.DistanceSquared(light.Position, center);
            var fade = MathUtil.Clamp(1f - squared * squared / (range * range * range * range), 0f, 1f);
            var share = fade * fade / (squared + 1f) * Math.Max(color.X, Math.Max(color.Y, color.Z));
            if (share <= 0f) continue;
            ambient += color * (fade * fade / (squared + 1f) * Bounce);

            // Kept sorted, the strongest first.
            var place = count;
            while (place > 0 && lightShares[place - 1] < share) place--;
            if (place >= MaxLights) continue;
            if (count < MaxLights) count++;
            for (var j = count - 1; j > place; j--)
            {
                lights[j] = lights[j - 1];
                lightShares[j] = lightShares[j - 1];
            }
            lights[place] = light;
            lightShares[place] = share;
        }

        for (var i = 0; i < count; i++)
        {
            var light = lights[i];
            var range = Reach(light.Type).Value;
            lightPositions[i] = new Vector4(light.Position - eye, 1f / (range * range));
            lightDirections[i] = new Vector4(light.Direction, 0f);
            lightColors[i] = new Vector4((Vector3)(light.Color * Tint) * Brightness, 0f);
            if (light.Type is LightSpot spot)
            {
                var inner = MathF.Cos(MathUtil.DegreesToRadians(Math.Min(spot.AngleInner, spot.AngleOuter) * 0.5f));
                var outer = MathF.Cos(MathUtil.DegreesToRadians(Math.Max(spot.AngleInner, spot.AngleOuter) * 0.5f));
                var scale = 1f / Math.Max(inner - outer, 0.001f);
                lightCones[i] = new Vector4(scale, -outer * scale, 0f, 0f);
                // The beam leaves the lens as wide as the lens, not from a point.
                lightPositions[i] -= new Vector4(light.Direction * LensDepth, 0f);
            }
            else lightCones[i] = new Vector4(0f, 1f, 0f, 0f);
            lights[i] = null;
        }
        parameters.Set(ColdBreathVolumeKeys.AmbientLight, ambient * (Vector3)Tint * Brightness);
        parameters.Set(ColdBreathVolumeKeys.LightPosition, lightPositions);
        parameters.Set(ColdBreathVolumeKeys.LightDirection, lightDirections);
        parameters.Set(ColdBreathVolumeKeys.LightColor, lightColors);
        parameters.Set(ColdBreathVolumeKeys.LightCone, lightCones);
        parameters.Set(ColdBreathVolumeKeys.LightCount, count);
    }

    private static float? Reach(ILight type) => type switch
    {
        LightSpot spot => spot.Range,
        LightPoint point => point.Radius,
        _ => null,
    };
}

/// <summary>
/// The noise that turns the smooth tube into wisps: a cube that repeats seamlessly. Red, green and blue bend the wisps
/// (slow, smooth, independent of each other), alpha is the wisps themselves.
/// </summary>
internal static class BreathNoise
{
    public static Color[] Build(int size)
    {
        var texels = new Color[size * size * size];
        System.Threading.Tasks.Parallel.For(0, size, z =>
        {
            for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                var p = new Vector3(x + 0.5f, y + 0.5f, z + 0.5f) / size;
                texels[(z * size + y) * size + x] = new Color(
                    Level(Octaves(p, 4, 2, 11), 0.6f), Level(Octaves(p, 4, 2, 23), 0.6f), Level(Octaves(p, 4, 2, 37), 0.6f),
                    Level(Octaves(p, 4, 4, 53), 0.8f));
            }
        });
        return texels;
    }

    private static float Level(float value, float contrast) => MathUtil.Clamp(0.5f + value * contrast, 0f, 1f);

    private static float Octaves(Vector3 p, int cells, int count, int seed)
    {
        var sum = 0f;
        var strength = 1f;
        for (var i = 0; i < count; i++)
        {
            sum += strength * Gradient(p * cells, cells, seed + i);
            cells *= 2;
            strength *= 0.56f;
        }
        return sum;
    }

    /// <summary>Perlin's gradient noise, about -1 to 1, repeating every <paramref name="cells"/>.</summary>
    private static float Gradient(Vector3 p, int cells, int seed)
    {
        int x = (int)p.X, y = (int)p.Y, z = (int)p.Z;
        var f = new Vector3(p.X - x, p.Y - y, p.Z - z);
        float Corner(int i, int j, int k)
        {
            var h = (uint)((x + i) % cells * 73856093 ^ (y + j) % cells * 19349663 ^ (z + k) % cells * 83492791 ^ seed * 1640531513);
            h = (h ^ h >> 15) * 2246822519u;
            h = (h ^ h >> 13) * 3266489917u;
            h ^= h >> 16;
            var u = h & 15; // 16 directions like Perlin's own
            float a = f.X - i, b = f.Y - j, c = f.Z - k;
            var first = u < 8 ? a : b;
            var second = u < 4 ? b : u is 12 or 14 ? a : c;
            return ((u & 1) == 0 ? first : -first) + ((u & 2) == 0 ? second : -second);
        }
        float tx = Fade(f.X), ty = Fade(f.Y), tz = Fade(f.Z);
        return MathUtil.Lerp(
            MathUtil.Lerp(MathUtil.Lerp(Corner(0, 0, 0), Corner(1, 0, 0), tx), MathUtil.Lerp(Corner(0, 1, 0), Corner(1, 1, 0), tx), ty),
            MathUtil.Lerp(MathUtil.Lerp(Corner(0, 0, 1), Corner(1, 0, 1), tx), MathUtil.Lerp(Corner(0, 1, 1), Corner(1, 1, 1), tx), ty), tz);
    }

    private static float Fade(float t) => t * t * t * (t * (t * 6f - 15f) + 10f);
}
