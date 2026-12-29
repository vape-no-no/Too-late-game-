using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Core.Serialization;
using Stride.Engine;
using Stride.Graphics;
using Stride.Graphics.Semantics;
using Stride.Rendering;
using Stride.Rendering.Colors;
using Stride.Rendering.Lights;
using Stride.Rendering.Materials;
using Stride.Rendering.Materials.ComputeColors;
using Stride.Rendering.Sprites;
using Buffer = Stride.Graphics.Buffer;

namespace TooLate;

/// <summary>
/// "Show me the battery" after a death. Put this on the Camera entity next to <see cref="GameManager"/>, which calls
/// <see cref="Begin"/> and <see cref="End"/>. The battery begins to glow in the dark, cold moonlight rises over the whole
/// room, seen from above with its ceiling taken off, and then the camera sweeps down in one move and comes to rest on
/// the battery, where it keeps drifting very slowly. Where the camera ends up is found new every time (<see cref="RevealPlanner"/>),
/// so battery spots and furniture can be moved freely in Stride. <see cref="End"/> puts everything back as it was.
/// </summary>
public class BatteryReveal : SyncScript
{
    /// <summary>Seconds the whole room is shown before the camera sets off (the light rises during the first of them).</summary>
    public float OverviewTime { get; set; } = 2.7f;
    /// <summary>Seconds the sweep from the overview to the battery takes.</summary>
    public float SweepTime { get; set; } = 5f;
    /// <summary>Which way the camera looks over the room, in degrees: 0 looks toward -Z, positive turns left.</summary>
    public float OverviewYaw { get; set; }
    /// <summary>Distance (meters) from the battery the camera likes to rest at; where that is no good view it goes closer or stays farther away.</summary>
    public float RestDistance { get; set; } = 0.88f;

    /// <summary>Brightness of the moonlight on the floor (it falls in from one side and casts shadows).</summary>
    public float MoonIntensity { get; set; } = 3f;
    public Color3 MoonColor { get; set; } = new Color3(0.56f, 0.7f, 1f);
    /// <summary>Which way the moonlight falls (degrees like <see cref="OverviewYaw"/>) and how steeply (90 = straight down).</summary>
    public float MoonYaw { get; set; } = -38f;
    public float MoonHeight { get; set; } = 63f;
    /// <summary>Brightness of the cold light that fills the moon's shadows.</summary>
    public float FillIntensity { get; set; } = 0.45f;
    public Color3 FillColor { get; set; } = new Color3(0.42f, 0.55f, 0.9f);
    /// <summary>How much of the moonlight and the fill is left at the battery, so its own glow carries the picture there.</summary>
    public float RestLight { get; set; } = 1f;

    public Color3 GlowColor { get; set; } = new Color3(1f, 0.66f, 0.33f);
    /// <summary>Brightness of the battery's light right around it, and of the softer light it throws on everything near it.</summary>
    public float GlowIntensity { get; set; } = 0.03f;
    public float WashIntensity { get; set; } = 0.2f;
    /// <summary>How brightly the battery itself glows.</summary>
    public float BatteryGlow { get; set; } = 6f;
    /// <summary>Brightness of the soft halo around the battery; it also shows through whatever is in front.</summary>
    public float HaloIntensity { get; set; } = 1f;
    /// <summary>Over the room the halo and the light around the battery are this many times brighter, so the eye finds it.</summary>
    public float OverviewGlow { get; set; } = 2f;
    /// <summary>Seconds from one pulse of the glow to the next.</summary>
    public float PulseTime { get; set; } = 3.2f;

    /// <summary>Vertical field of view (degrees) over the room and at the battery.</summary>
    private const float OverviewFov = 46f;
    private const float RestFov = 40f;
    /// <summary>The room fills this much of the picture's width and height.</summary>
    private const float FillWidth = 0.93f;
    private const float FillHeight = 0.9f;
    /// <summary>The camera looks down at least this steeply (degrees) over the room; steeper if it would stand behind a wall otherwise.</summary>
    private const float FlattestPitch = 58f;
    private const float SteepestPitch = 84f;
    /// <summary>Seconds the moonlight takes to rise, after a moment in which only the battery glows.</summary>
    private const float LightDelay = 0.25f;
    private const float LightRise = 1.1f;
    /// <summary>The camera never stands still: it turns this fast (degrees/s) and comes this much closer (share/s) over the room.</summary>
    private const float OverviewTurn = 0.9f;
    private const float OverviewApproach = 0.008f;
    /// <summary>At the battery it sways by this many degrees, once in <see cref="SwayTime"/> seconds.</summary>
    private const float RestSway = 3f;
    private const float SwayTime = 17f;
    /// <summary>Near plane as a share of the distance to what the camera looks at, and its limits (meters).</summary>
    private const float NearShare = 0.035f;
    private const float NearMin = 0.02f;
    private const float NearMax = 0.5f;
    /// <summary>Longest step of time in one frame, so a slow frame doesn't make the camera jump.</summary>
    private const float MaxStep = 1f / 20f;

    /// <summary>Floors and ceilings are at most this thick (meters) and at least this big (m²); a ceiling is this high above the lowest floor.</summary>
    private const float SlabThickness = 0.5f;
    private const float SlabArea = 10f;
    private const float CeilingHeight = 2.4f;
    /// <summary>What ends this close under a ceiling and is not longer than this hangs from it or trims it.</summary>
    private const float HangGap = 0.1f;
    private const float HangLength = 1.2f;
    /// <summary>What the battery touches or lies on stays, even if it hangs from the ceiling.</summary>
    private const float HolderGap = 0.05f;
    /// <summary>What stands farther than this (meters) from every floor is outside the room.</summary>
    private const float OutsideGap = 0.5f;

    /// <summary>The moon stands this many room sizes away, so its light falls in nearly parallel.</summary>
    private const float MoonDistance = 2.2f;
    /// <summary>Shadow map texels the moon's shadow lookups are moved by, against stripes on what it grazes.</summary>
    private const float MoonShadowBias = 2.5f;
    /// <summary>Near plane of Stride's spot light shadow projection (LightSpotShadowMapRenderer).</summary>
    private const float SpotShadowNearPlane = 0.01f;

    /// <summary>The light right around the battery sits this far (meters) from it, above it on the camera's side; how far both lights reach.</summary>
    private const float GlowDistance = 0.06f;
    private const float GlowRadius = 0.8f;
    private const float WashRadius = 2.2f;
    /// <summary>Radius of the halo: a little more than the battery, plus a share of the distance so it is still seen from above.</summary>
    private const float HaloRadius = 0.1f;
    private const float HaloGrowth = 0.044f;
    private const int HaloTexels = 128;
    /// <summary>The glow never falls below this share between two pulses.</summary>
    private const float PulseFloor = 0.68f;
    /// <summary>Frames the overview is drawn behind a loading screen (<see cref="ShowForLoading"/>) once its shaders are compiled.</summary>
    private const int LoadingFrames = 3;

    private PlayerController player;
    private Flashlight flashlight;
    private CameraComponent camera;
    private Entity moonEntity;
    private LightComponent moon;
    private LightSpot moonSpot;
    private float moonStrength; // makes up for the distance
    private LightComponent fill;
    private LightComponent glow;
    private LightComponent wash;
    private Entity haloEntity;
    private SpriteComponent halo;
    private Texture haloTexture;
    /// <summary>The battery's materials with a glow of their own, by slot; made for <see cref="glowModel"/>.</summary>
    private readonly List<Material> glowMaterials = new();
    private Model glowModel;

    // While it runs
    private Entity battery;
    private ModelComponent batteryModel;
    private readonly List<LightComponent> batteryLights = new();
    private Vector3 batteryCenter;
    private readonly List<ActivableEntityComponent> switchedOff = new();
    private readonly List<RevealPiece> pieces = new();
    private readonly List<BoundingBox> floors = new();
    private readonly List<BoundingBox> ceilings = new();
    private readonly HashSet<IReadOnlyList<ModelComponent>> loadedPlaces = new();
    /// <summary>The planner reads the models' triangles from their files; these few buffers have none, see <see cref="KeepBuffers"/>.</summary>
    private readonly Dictionary<Buffer, byte[]> keptBuffers = new();
    private readonly HashSet<Model> knownModels = new();
    private RevealPath path;
    /// <summary>Where the softer light stands from the battery, and its share of <see cref="WashIntensity"/>.</summary>
    private Vector3 washOffset;
    private float washShare;
    private Task<RevealPlan> planning;
    private CancellationTokenSource stopPlanning;
    private bool planned;
    private bool loading;
    private int loadingFrames;
    private IReadOnlyList<ModelComponent> loadingPlace;
    private float clock;
    private float sweepStart;
    private float oldNearPlane;

    /// <summary>The shot is on the screen.</summary>
    [DataMemberIgnore]
    internal bool IsRunning { get; private set; }
    /// <summary>The camera rests on the battery.</summary>
    [DataMemberIgnore]
    internal bool HasArrived => IsRunning && planned && clock >= sweepStart + SweepTime;

    public BatteryReveal()
    {
        // After GameManager (20), so its camera wins, and before ColdBreath (26), which looks at the camera.
        Priority = 24;
    }

    public override void Start()
    {
        player = Entity.Get<PlayerController>();
        flashlight = Entity.Get<Flashlight>();
        camera = Entity.Get<CameraComponent>();

        moonSpot = new LightSpot();
        moonSpot.Shadow.Enabled = true;
        moonSpot.Shadow.Size = LightShadowMapSize.XLarge;
        moonSpot.Shadow.Filter = new LightShadowMapFilterTypePcf { FilterSize = LightShadowMapFilterTypePcfSize.Filter7x7 };
        moon = new LightComponent { Type = moonSpot, Enabled = false };
        moonEntity = new Entity("Battery Reveal Moon") { moon };
        fill = new LightComponent { Type = new LightAmbient(), Enabled = false };
        glow = new LightComponent { Type = new LightPoint { Radius = GlowRadius }, Enabled = false };
        wash = new LightComponent { Type = new LightPoint { Radius = WashRadius }, Enabled = false };

        haloTexture = BuildHalo();
        halo = new SpriteComponent
        {
            SpriteProvider = new SpriteFromTexture { Texture = haloTexture, PixelsPerUnit = HaloTexels },
            SpriteType = SpriteType.Billboard,
            BlendMode = SpriteBlend.AdditiveBlend,
            IgnoreDepth = true,
            Enabled = false,
        };
        haloEntity = new Entity("Battery Reveal Halo") { halo };

        var entities = Entity.Scene.Entities;
        entities.Add(moonEntity);
        entities.Add(new Entity("Battery Reveal Fill") { fill });
        entities.Add(new Entity("Battery Reveal Glow") { glow });
        entities.Add(new Entity("Battery Reveal Wash") { wash });
        entities.Add(haloEntity);
    }

    public override void Cancel()
    {
        stopPlanning?.Cancel();
        haloTexture?.Dispose();
    }

    /// <summary>
    /// The shot begins. Call it while nothing else is in the way (the end screen is hidden) and call <see cref="End"/>
    /// before anything about the round, the player or the place changes. <paramref name="batteryCenter"/> is the middle
    /// of <paramref name="battery"/> in the world; <paramref name="placeModels"/> and <paramref name="placeLights"/> are
    /// everything drawn in the room.
    /// </summary>
    internal void Begin(Entity battery, Vector3 batteryCenter, IReadOnlyList<ModelComponent> placeModels, IReadOnlyList<LightComponent> placeLights)
    {
        End();
        loading = false;
        SetUp(battery, batteryCenter, placeModels, placeLights);

        stopPlanning = new CancellationTokenSource();
        var request = new RevealRequest(pieces.ToArray(), Services, new Dictionary<Buffer, byte[]>(keptBuffers), BatteryShape(), path, RestDistance, stopPlanning.Token);
        planning = Task.Run(() => RevealPlanner.Plan(request), stopPlanning.Token);
    }

    /// <summary>
    /// Shows the overview for a few frames behind a loading screen, the first time in each place, so the shaders for its
    /// lights are ready and the shot starts without a hitch. It ends by itself. Same arguments as <see cref="Begin"/>.
    /// </summary>
    internal void ShowForLoading(Entity battery, Vector3 batteryCenter, IReadOnlyList<ModelComponent> placeModels, IReadOnlyList<LightComponent> placeLights)
    {
        End();
        if (loadedPlaces.Contains(placeModels)) return;
        loadingPlace = placeModels;
        loading = true;
        loadingFrames = 0;
        SetUp(battery, batteryCenter, placeModels, placeLights);
    }

    /// <summary>Everything is as it was before <see cref="Begin"/>. Does nothing when the shot isn't running.</summary>
    internal void End()
    {
        if (!IsRunning) return;
        IsRunning = false;
        stopPlanning?.Cancel();
        stopPlanning = null;
        planning = null;

        foreach (var component in switchedOff) component.Enabled = true;
        switchedOff.Clear();
        pieces.Clear();
        batteryLights.Clear();
        batteryModel.Materials.Clear();
        battery = null;
        batteryModel = null;

        moon.Enabled = fill.Enabled = glow.Enabled = wash.Enabled = halo.Enabled = false;
        player.ArmsHidden = false;
        flashlight.Hidden = false;
        camera.VerticalFieldOfView = player.FieldOfView;
        camera.NearClipPlane = oldNearPlane;
        // The player's own view again already this frame.
        Entity.Transform.Position = player.EyePosition;
        Entity.Transform.Rotation = player.ViewRotation;
    }

    private void SetUp(Entity battery, Vector3 batteryCenter, IReadOnlyList<ModelComponent> placeModels, IReadOnlyList<LightComponent> placeLights)
    {
        IsRunning = true;
        this.battery = battery;
        this.batteryCenter = batteryCenter;
        clock = 0f;
        sweepStart = 0f;
        planned = false;
        oldNearPlane = camera.NearClipPlane;
        player.ArmsHidden = true;
        flashlight.Hidden = true;

        batteryModel = battery.Get<ModelComponent>();
        if (glowModel != batteryModel.Model) BuildGlowMaterials(batteryModel.Model);
        for (var i = 0; i < glowMaterials.Count; i++) batteryModel.Materials[i] = glowMaterials[i];
        foreach (var child in battery.Transform.Children)
            if (child.Entity.Get<LightComponent>() is { } light) batteryLights.Add(light);

        foreach (var light in placeLights) SwitchOff(light);
        CollectPieces(placeModels);
        var room = OpenRoom();
        PlaceMoon(room);
        path = Overview(room);
        haloEntity.Transform.Position = batteryCenter;
        // The moon too, still black: switching it on later changes every shader in the room, which would cost a frame.
        moon.Enabled = fill.Enabled = glow.Enabled = wash.Enabled = halo.Enabled = true;
    }

    private void SwitchOff(ActivableEntityComponent component)
    {
        if (!component.Enabled) return;
        component.Enabled = false;
        switchedOff.Add(component);
    }

    // =====================================================================
    // The room
    // =====================================================================

    private void CollectPieces(IReadOnlyList<ModelComponent> placeModels)
    {
        pieces.Clear();
        foreach (var component in placeModels)
        {
            if (!component.Enabled || component.Model == null) continue;
            component.Entity.Transform.UpdateWorldMatrix();
            var world = component.Entity.Transform.WorldMatrix;
            pieces.Add(new RevealPiece(component, component.Model, world, WorldBox(component.Model.BoundingBox, world)));
            if (knownModels.Add(component.Model)) KeepBuffers(component.Model);
        }
    }

    /// <summary>
    /// Models Stride makes itself (the first room's floor and walls) have no files for their triangles; those can only be
    /// read back from the graphics card, and only here on the game's own thread.
    /// </summary>
    private void KeepBuffers(Model model)
    {
        foreach (var mesh in model.Meshes)
        {
            var vertices = mesh.Draw.VertexBuffers[0];
            if (AttachedReferenceManager.GetUrl(vertices.Buffer) == null && !keptBuffers.ContainsKey(vertices.Buffer))
            {
                vertices.AsReadable(Services, out var helper, out _);
                keptBuffers.Add(vertices.Buffer, helper.DataOuter);
            }
            var indices = mesh.Draw.IndexBuffer;
            if (AttachedReferenceManager.GetUrl(indices.Buffer) == null && !keptBuffers.ContainsKey(indices.Buffer))
            {
                indices.AsReadable(Services, out var helper, out _);
                keptBuffers.Add(indices.Buffer, helper.DataOuter);
            }
        }
    }

    private static BoundingBox WorldBox(BoundingBox box, in Matrix world)
    {
        var center = Vector3.TransformCoordinate(box.Center, world);
        var half = box.Extent;
        var extent = new Vector3(
            MathF.Abs(world.M11) * half.X + MathF.Abs(world.M21) * half.Y + MathF.Abs(world.M31) * half.Z,
            MathF.Abs(world.M12) * half.X + MathF.Abs(world.M22) * half.Y + MathF.Abs(world.M32) * half.Z,
            MathF.Abs(world.M13) * half.X + MathF.Abs(world.M23) * half.Y + MathF.Abs(world.M33) * half.Z);
        return new BoundingBox(center - extent, center + extent);
    }

    /// <summary>
    /// Hides the ceilings, what hangs from them and what stands outside, so the room can be looked into from above. Those
    /// pieces leave <see cref="pieces"/>; returns the box around the rest.
    /// </summary>
    private BoundingBox OpenRoom()
    {
        var ground = float.MaxValue;
        foreach (var piece in pieces) ground = Math.Min(ground, piece.Bounds.Maximum.Y); // the top of the lowest thing, the floor itself
        floors.Clear();
        ceilings.Clear();
        foreach (var piece in pieces)
        {
            var size = piece.Bounds.Maximum - piece.Bounds.Minimum;
            if (size.Y < SlabThickness && size.X * size.Z > SlabArea) (piece.Bounds.Minimum.Y > ground + CeilingHeight ? ceilings : floors).Add(piece.Bounds);
        }

        var room = BoundingBox.Empty;
        for (var i = pieces.Count - 1; i >= 0; i--)
        {
            var piece = pieces[i];
            if (HangsFromCeiling(piece.Bounds) || !IsOverAny(floors, piece.Bounds, OutsideGap))
            {
                SwitchOff(piece.Component);
                pieces.RemoveAt(i);
            }
            else room = BoundingBox.Merge(room, piece.Bounds);
        }
        return room;
    }

    private bool HangsFromCeiling(in BoundingBox box)
    {
        foreach (var ceiling in ceilings)
        {
            var under = ceiling.Minimum.Y;
            if (box.Maximum.Y < under - HangGap || box.Minimum.Y < under - HangLength) continue;
            if (!Overlaps(ceiling, box, 0f)) continue;
            var nearest = Vector3.Clamp(batteryCenter, box.Minimum, box.Maximum);
            return Vector3.Distance(nearest, batteryCenter) > HolderGap;
        }
        return false;
    }

    private static bool IsOverAny(List<BoundingBox> slabs, in BoundingBox box, float gap)
    {
        foreach (var slab in slabs)
            if (Overlaps(slab, box, gap)) return true;
        return false;
    }

    /// <summary>Seen from above the boxes overlap, or are at most <paramref name="gap"/> apart.</summary>
    private static bool Overlaps(in BoundingBox a, in BoundingBox b, float gap) =>
        a.Minimum.X - gap <= b.Maximum.X && b.Minimum.X - gap <= a.Maximum.X && a.Minimum.Z - gap <= b.Maximum.Z && b.Minimum.Z - gap <= a.Maximum.Z;

    /// <summary>The moon far outside, its cone just around the room.</summary>
    private void PlaceMoon(in BoundingBox room)
    {
        var radius = room.Extent.Length();
        var distance = radius * MoonDistance;
        var rotation = Quaternion.RotationYawPitchRoll(MathUtil.DegreesToRadians(MoonYaw), -MathUtil.DegreesToRadians(MoonHeight), 0f);
        moonEntity.Transform.Position = room.Center - Vector3.Transform(-Vector3.UnitZ, rotation) * distance;
        moonEntity.Transform.Rotation = rotation;

        var angle = 2f * MathF.Asin(radius / distance);
        moonSpot.AngleOuter = MathUtil.RadiansToDegrees(angle);
        moonSpot.AngleInner = moonSpot.AngleOuter * 0.98f;
        moonSpot.Range = distance * 4f;
        // Stride subtracts the bias from the projected depth before the perspective divide, see Flashlight.ApplyQuality.
        var texel = 2f * MathF.Tan(angle * 0.5f) / 2048f;
        var fraction = MoonShadowBias * texel;
        moonSpot.Shadow.BiasParameters.DepthBias = SpotShadowNearPlane * fraction / (1f - fraction);
        moonStrength = distance * distance;
    }

    // =====================================================================
    // The camera
    // =====================================================================

    /// <summary>The overview: as close as the whole room fits into the picture, as slanted as no wall gets in the way.</summary>
    private RevealPath Overview(in BoundingBox room)
    {
        var backBuffer = GraphicsDevice.Presenter.BackBuffer;
        var tanY = MathF.Tan(MathUtil.DegreesToRadians(OverviewFov) * 0.5f);
        var fitX = tanY * backBuffer.Width / backBuffer.Height * FillWidth;
        var fitY = tanY * FillHeight;
        var yaw = MathUtil.DegreesToRadians(OverviewYaw);
        for (var degrees = FlattestPitch; ; degrees += 1f)
        {
            var pitch = -MathUtil.DegreesToRadians(degrees);
            var rotation = Quaternion.RotationYawPitchRoll(yaw, pitch, 0f);
            var right = Vector3.Transform(Vector3.UnitX, rotation);
            var up = Vector3.Transform(Vector3.UnitY, rotation);
            var forward = Vector3.Transform(-Vector3.UnitZ, rotation);

            // The four sides of the view pushed out against everything in the room.
            float toRight = float.MinValue, toLeft = float.MinValue, toTop = float.MinValue, toBottom = float.MinValue;
            foreach (var piece in pieces)
                for (var corner = 0; corner < 8; corner++)
                {
                    var box = piece.Bounds;
                    var point = new Vector3((corner & 1) == 0 ? box.Minimum.X : box.Maximum.X, (corner & 2) == 0 ? box.Minimum.Y : box.Maximum.Y, (corner & 4) == 0 ? box.Minimum.Z : box.Maximum.Z);
                    var x = Vector3.Dot(point, right);
                    var y = Vector3.Dot(point, up);
                    var z = Vector3.Dot(point, forward);
                    toRight = Math.Max(toRight, x - fitX * z);
                    toLeft = Math.Max(toLeft, -x - fitX * z);
                    toTop = Math.Max(toTop, y - fitY * z);
                    toBottom = Math.Max(toBottom, -y - fitY * z);
                }
            var depth = -Math.Max((toRight + toLeft) / (2f * fitX), (toTop + toBottom) / (2f * fitY));
            var eye = right * ((toRight - toLeft) * 0.5f) + up * ((toTop - toBottom) * 0.5f) + forward * depth;

            var inside = eye.X > room.Minimum.X && eye.X < room.Maximum.X && eye.Z > room.Minimum.Z && eye.Z < room.Maximum.Z;
            if (!inside && degrees < SteepestPitch) continue;

            var distance = (eye.Y - batteryCenter.Y) / -forward.Y;
            return new RevealPath
            {
                Battery = batteryCenter,
                Offset = eye + forward * distance - batteryCenter,
                From = new RevealView(yaw, pitch, distance),
                To = new RevealView(yaw, pitch, distance), // until the plan is ready it stays up here
                Tilt = Vector2.UnitY,
                Turn = Vector2.UnitY,
            };
        }
    }

    public override void Update()
    {
        if (!IsRunning) return;
        if (loading)
        {
            if (Services.GetService<LoadingScreen>() is { CompilingShaders: true }) loadingFrames = 0;
            else if (++loadingFrames > LoadingFrames)
            {
                loadedPlaces.Add(loadingPlace);
                End();
                return;
            }
        }
        clock += Math.Min((float)Game.UpdateTime.Elapsed.TotalSeconds, MaxStep);

        if (!loading && !planned && planning.IsCompleted)
        {
            if (planning.IsFaulted) Log.Error($"BatteryReveal: no view found, showing the battery from above: {planning.Exception.InnerException}");
            var plan = planning.IsFaulted ? RevealPlanner.FromAbove(path, RestDistance) : planning.Result;
            path.To = plan.View;
            path.Tilt = plan.Tilt;
            path.Turn = plan.Turn;
            washOffset = plan.WashOffset;
            washShare = plan.WashShare;
            sweepStart = Math.Max(clock, OverviewTime);
            planned = true;
            planning = null; // with all the triangles
            Log.Info($"BatteryReveal: {plan.Visible:P0} of the battery in sight from {plan.View.Distance:0.00} m, found in {plan.Seconds:0.00} s among {plan.Triangles} triangles.");
        }

        var sweep = planned && SweepTime > 0f ? MathUtil.Clamp((clock - sweepStart) / SweepTime, 0f, 1f) : 0f;
        var share = RevealPath.Way(sweep);
        var now = path;
        now.From.Yaw += MathUtil.DegreesToRadians(OverviewTurn) * (clock - 0.5f * OverviewTime);
        now.From.Distance *= MathF.Exp(-OverviewApproach * clock);
        var resting = (clock - sweepStart - SweepTime) * MathUtil.TwoPi / SwayTime;
        now.To.Yaw += MathUtil.DegreesToRadians(RestSway) * MathF.Sin(resting);
        now.To.Pitch += MathUtil.DegreesToRadians(RestSway * 0.3f) * MathF.Sin(resting * 0.73f);
        now.At(sweep, out var position, out var rotation, out var distance);

        Entity.Transform.Position = position;
        Entity.Transform.Rotation = rotation;
        camera.VerticalFieldOfView = MathUtil.Lerp(OverviewFov, RestFov, share);
        camera.NearClipPlane = MathUtil.Clamp(distance * NearShare, NearMin, NearMax);
        Light(share, position, distance);
    }

    private void Light(float share, Vector3 eye, float distance)
    {
        var rise = loading ? 1f : MathUtil.SmootherStep(MathUtil.Clamp((clock - LightDelay) / LightRise, 0f, 1f));
        var left = rise * MathUtil.Lerp(1f, RestLight, share);
        SetLight(moon, MoonColor, MoonIntensity * moonStrength * left);
        SetLight(fill, FillColor, FillIntensity * left);

        var pulse = MathUtil.Lerp(PulseFloor, 1f, 0.5f - 0.5f * MathF.Cos(clock * MathUtil.TwoPi / PulseTime));
        var strength = pulse * MathUtil.Lerp(OverviewGlow, 1f, share);
        SetLight(glow, GlowColor, GlowIntensity * strength);
        SetLight(wash, GlowColor, WashIntensity * strength * MathUtil.Lerp(1f, washShare, share));
        // Not inside the battery: it would light nothing it lies on.
        var side = Vector3.Normalize(Vector3.Normalize(eye - batteryCenter) + Vector3.UnitY);
        glow.Entity.Transform.Position = batteryCenter + side * GlowDistance;
        wash.Entity.Transform.Position = batteryCenter + Vector3.Lerp(new Vector3(0f, RevealPlanner.WashDistance, 0f), washOffset, share);
        foreach (var material in glowMaterials) material.Passes[0].Parameters.Set(MaterialKeys.EmissiveIntensity, BatteryGlow * pulse);
        foreach (var light in batteryLights) light.Enabled = false; // GameManager's glint and Easy glow

        halo.Color = new Color4(GlowColor, 1f);
        halo.Intensity = HaloIntensity * strength;
        haloEntity.Transform.Scale = new Vector3(2f * (HaloRadius + HaloGrowth * distance));
    }

    private static void SetLight(LightComponent light, Color3 color, float intensity)
    {
        ((ColorRgbProvider)((ColorLightBase)light.Type).Color).Value = color;
        light.Intensity = intensity;
    }

    // =====================================================================
    // The battery
    // =====================================================================

    /// <summary>The battery as a cylinder along the longest side of its model.</summary>
    private RevealBattery BatteryShape()
    {
        battery.Transform.UpdateWorldMatrix();
        var world = battery.Transform.WorldMatrix;
        var half = batteryModel.Model.BoundingBox.Extent;
        var axis = half.X >= half.Y && half.X >= half.Z ? Vector3.UnitX : half.Y >= half.Z ? Vector3.UnitY : Vector3.UnitZ;
        var length = Vector3.Dot(half, axis);
        var radius = (half.X + half.Y + half.Z - length) * 0.5f;
        return new RevealBattery(batteryCenter, Vector3.Normalize(Vector3.TransformNormal(axis, world)), length, radius);
    }

    /// <summary>
    /// The battery's own look, lit from the inside: its print and metal shine in the glow's color, and the dark parts
    /// a little too. The materials take their brightness from <see cref="MaterialKeys.EmissiveIntensity"/>.
    /// </summary>
    private void BuildGlowMaterials(Model model)
    {
        glowModel = model;
        glowMaterials.Clear();
        foreach (var instance in model.Materials)
        {
            var source = instance.Material.Passes[0].Parameters;
            var map = source.Get(MaterialKeys.DiffuseMap);
            IComputeColor Look() => map != null ? new ComputeTextureColor(map) : new ComputeColor(source.Get(MaterialKeys.DiffuseValue));
            var shine = new ComputeBinaryColor(
                new ComputeBinaryColor(Look(), new ComputeColor(new Color4(0.28f, 0.26f, 0.23f, 1f)), BinaryOperator.Add),
                new ComputeColor(new Color4(1f, 0.72f, 0.4f, 1f)), BinaryOperator.Multiply);
            glowMaterials.Add(Material.New(GraphicsDevice, new MaterialDescriptor
            {
                Attributes =
                {
                    MicroSurface = new MaterialGlossinessMapFeature(new ComputeFloat(0.5f)),
                    Diffuse = new MaterialDiffuseMapFeature(Look()),
                    DiffuseModel = new MaterialDiffuseLambertModelFeature(),
                    Specular = new MaterialMetalnessMapFeature(new ComputeFloat(0f)),
                    SpecularModel = new MaterialSpecularMicrofacetModelFeature(),
                    Emissive = new MaterialEmissiveMapFeature(shine) { Intensity = new ComputeFloat(1f) },
                },
            }, Content));
        }
    }

    /// <summary>A round spot of light that fades out to nothing at the rim.</summary>
    private Texture BuildHalo()
    {
        var texels = new Half4[HaloTexels * HaloTexels];
        for (var y = 0; y < HaloTexels; y++)
        for (var x = 0; x < HaloTexels; x++)
        {
            var away = new Vector2(x + 0.5f, y + 0.5f) * 2f / HaloTexels - Vector2.One;
            var squared = Math.Min(away.LengthSquared(), 1f);
            var rim = 1f - squared;
            var value = (0.35f * MathF.Exp(-3f * squared) + 0.65f * MathF.Exp(-14f * squared)) * rim * rim;
            texels[y * HaloTexels + x] = new Half4(value, value, value, 1f);
        }
        return Texture.New2D(GraphicsDevice, HaloTexels, HaloTexels, PixelFormat.R16G16B16A16_Float, texels);
    }
}

/// <summary>A model in the room, as the planner needs it.</summary>
internal readonly record struct RevealPiece(ModelComponent Component, Model Model, Matrix World, BoundingBox Bounds);

/// <summary>The battery: middle, direction of its axis, half its length and its radius (meters, world).</summary>
internal readonly record struct RevealBattery(Vector3 Center, Vector3 Axis, float HalfLength, float Radius);

/// <summary>A view of a point: turn and tilt (radians, negative looks down) and the distance to it.</summary>
internal struct RevealView(float yaw, float pitch, float distance)
{
    public float Yaw = yaw;
    public float Pitch = pitch;
    public float Distance = distance;

    /// <summary>Which way the camera looks.</summary>
    public readonly Vector3 Forward => new(-MathF.Sin(Yaw) * MathF.Cos(Pitch), MathF.Sin(Pitch), -MathF.Cos(Yaw) * MathF.Cos(Pitch));
}

/// <summary>
/// The sweep. The camera always looks at a point that slides from the middle of the room to the battery while it turns and
/// comes closer by the same share in the same time, so the picture moves evenly from the whole room to a hand's width.
/// </summary>
internal struct RevealPath
{
    /// <summary>The looked-at point is on the battery after this share of the sweep.</summary>
    private const float Centered = 0.86f;

    public Vector3 Battery;
    /// <summary>From the battery to the point looked at in the overview.</summary>
    public Vector3 Offset;
    /// <summary>The overview, and where the camera comes to rest: at most half a turn away.</summary>
    public RevealView From, To;
    /// <summary>The part of the time (shares, X to Y) the camera tilts in, and the part it turns in.</summary>
    public Vector2 Tilt, Turn;

    /// <summary>How far the camera has come after a share of the time: it sets off and arrives gently.</summary>
    public static float Way(float time) => MathUtil.SmootherStep(time);

    /// <summary>The camera after <paramref name="time"/> (0 to 1) of the sweep.</summary>
    public readonly void At(float time, out Vector3 position, out Quaternion rotation, out float distance)
    {
        var yaw = MathUtil.Lerp(From.Yaw, To.Yaw, Within(Turn, time));
        var pitch = MathUtil.Lerp(From.Pitch, To.Pitch, Within(Tilt, time));
        var share = Way(time);
        distance = From.Distance * MathF.Pow(To.Distance / From.Distance, share);
        // The battery slides to the middle of the picture: the point's way in meters shrinks with the distance too.
        var away = (1f - MathUtil.SmootherStep(Math.Min(share / Centered, 1f))) * distance / From.Distance;
        position = Battery + Offset * away - new RevealView(yaw, pitch, distance).Forward * distance;
        rotation = Quaternion.RotationYawPitchRoll(yaw, pitch, 0f);
    }

    private static float Within(Vector2 part, float time) => MathUtil.SmootherStep(MathUtil.Clamp((time - part.X) / (part.Y - part.X), 0f, 1f));
}

/// <summary>Where the camera comes to rest and how it gets there.</summary>
internal readonly record struct RevealPlan(RevealView View, Vector2 Tilt, Vector2 Turn, float Visible, float PathHits, Vector3 WashOffset, float WashShare, int Triangles, float Seconds);

/// <summary>Everything the planner needs, so it can work beside the game.</summary>
internal sealed record RevealRequest(RevealPiece[] Pieces, IServiceRegistry Services, Dictionary<Buffer, byte[]> Buffers, RevealBattery Battery, RevealPath Overview, float RestDistance, CancellationToken Stop);

/// <summary>
/// Finds the best view of the battery: tries positions all around it against the real triangles of everything near it
/// (<see cref="TriangleTree"/>), prefers a clear, slanted view from above that shows what the battery lies between, and
/// makes sure the way down from the overview leads through nothing. Runs beside the game while the overview is shown.
/// </summary>
internal static class RevealPlanner
{
    /// <summary>Triangles farther from the battery than this (meters) are left out.</summary>
    private const float Reach = 4f;
    private const int Turns = 40;
    private static readonly float[] Heights = { -35f, -18f, -6f, 3f, 9f, 16f, 24f, 33f, 43f, 54f, 66f, 78f };
    /// <summary>Distances tried, as shares of the preferred one.</summary>
    private static readonly float[] Distances = { 1f, 0.8f, 1.25f, 0.62f, 1.55f, 0.46f };
    /// <summary>Room (meters) the camera needs around it: wanted, and at the very least.</summary>
    private const float WantedRoom = 0.14f;
    private const float LeastRoom = 0.045f;
    /// <summary>The battery's soft light stands this far (meters) from it.</summary>
    public const float WashDistance = 0.3f;
    /// <summary>The sight points stand this far (meters) off the battery's skin.</summary>
    private const float SkinGap = 0.002f;
    private const int SightRings = 5;
    private const int SightSides = 8;
    /// <summary>The best views from every side that get the closer look: the picture, then the way there.</summary>
    private const int Pictures = 6;
    private const int Ways = 3;
    private const int WaySteps = 72;
    /// <summary>Most the way there can add to a view's score.</summary>
    private const float SightBonus = 0.7f;
    /// <summary>
    /// When the camera may tilt and turn on its way (see <see cref="RevealPath.Tilt"/>): the usual ones first; early, it comes in
    /// from the side under a table, late, it comes straight down into a gap.
    /// </summary>
    private static readonly Vector2[] Tilts = { new(0.25f, 1f), new(0.15f, 0.85f), new(0.4f, 1f), new(0.1f, 0.72f), new(0.5f, 1f), new(0.05f, 0.62f) };
    private static readonly Vector2[] TurnParts = { new(0.05f, 0.95f), new(0f, 0.8f), new(0f, 0.68f) };

    private record struct Candidate(RevealView View, float Visible, float Score);

    public static RevealPlan Plan(RevealRequest request)
    {
        StepBack();
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        var tree = Load(request);
        var sights = Sights(request.Battery);

        // Every side of the battery on its own, so there is always a way from another side when the best view can't be reached.
        var gate = new object();
        var best = FromAbove(request.Overview, request.RestDistance);
        var bestScore = float.MinValue;
        var half = new ParallelOptions { CancellationToken = request.Stop, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
        Parallel.For(0, Turns, half, turn =>
        {
            StepBack();
            var views = Row(request, tree, sights, turn);
            views.Sort(ByScore);
            if (views.Count > Pictures) views.RemoveRange(Pictures, views.Count - Pictures);
            for (var i = 0; i < views.Count; i++) views[i] = views[i] with { Score = views[i].Score + Picture(request, tree, views[i].View) };
            views.Sort(ByScore);
            for (var i = 0; i < Math.Min(Ways, views.Count); i++)
            {
                lock (gate)
                    if (views[i].Score + SightBonus <= bestScore) return;
                var (plan, score) = BestWay(request, tree, views[i]);
                lock (gate)
                    if (score > bestScore) (best, bestScore) = (plan, score);
            }
        });
        var (washOffset, washShare) = Wash(request, tree, best.View);
        return best with { WashOffset = washOffset, WashShare = washShare, Triangles = tree.Count, Seconds = Since(start) };
    }

    /// <summary>
    /// A place for the battery's soft light between the battery, the camera and straight above, as far from everything as it
    /// gets. Close to a wall it would burn a spot into it, so it is weaker there.
    /// </summary>
    private static (Vector3 Offset, float Share) Wash(RevealRequest request, TriangleTree tree, in RevealView view)
    {
        const int steps = 5;
        var offset = Vector3.Zero;
        var most = 0f;
        for (var i = 0; i <= steps; i++)
        {
            var side = Vector3.Normalize(Vector3.Lerp(-view.Forward, Vector3.UnitY, 0.75f * i / steps)) * WashDistance;
            var room = tree.Room(request.Battery.Center + side, WashDistance);
            if (room <= most) continue;
            most = room;
            offset = side;
        }
        var share = most / WashDistance;
        return (offset, share * share);
    }

    /// <summary>The game goes first on this thread's core (the thread pool sets it back when the work is done).</summary>
    private static void StepBack() => Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;

    private static int ByScore(Candidate a, Candidate b) => b.Score.CompareTo(a.Score);

    /// <summary>A plain view down on the battery, for when nothing better can be found; the halo shows through what is in front.</summary>
    public static RevealPlan FromAbove(in RevealPath overview, float distance) =>
        new(new RevealView(overview.From.Yaw, -0.9f, distance * 1.6f), Tilts[0], TurnParts[0], 0f, 0f, new Vector3(0f, WashDistance, 0f), 1f, 0, 0f);

    private static float Since(long start) => (float)System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalSeconds;

    /// <summary>The triangles around the battery, read from the models' files.</summary>
    private static TriangleTree Load(RevealRequest request)
    {
        var triangles = new List<Triangle>();
        var files = request.Buffers; // the ones read here are added: meshes share buffers, and reading one is slow
        var center = request.Battery.Center;
        var reach = new BoundingBox(center - new Vector3(Reach), center + new Vector3(Reach));
        foreach (var piece in request.Pieces)
        {
            request.Stop.ThrowIfCancellationRequested();
            var bounds = piece.Bounds;
            if (reach.Contains(in bounds) == ContainmentType.Disjoint) continue;
            foreach (var mesh in piece.Model.Meshes)
            {
                var draw = mesh.Draw;
                var vertexBinding = draw.VertexBuffers[0];
                VertexBufferHelper vertices;
                int count;
                if (files.TryGetValue(vertexBinding.Buffer, out var bytes)) vertices = new VertexBufferHelper(vertexBinding, bytes, out count);
                else vertexBinding.AsReadable(request.Services, out vertices, out count);
                files[vertexBinding.Buffer] = vertices.DataOuter;
                var local = new Vector3[count];
                vertices.Copy<PositionSemantic, Vector3>(local);

                IndexBufferHelper indices;
                if (files.TryGetValue(draw.IndexBuffer.Buffer, out bytes)) indices = new IndexBufferHelper(draw.IndexBuffer, bytes, out _);
                else draw.IndexBuffer.AsReadable(request.Services, out indices, out _);
                files[draw.IndexBuffer.Buffer] = indices.DataOuter;
                var wide = indices.Is32Bit(out var large, out var small);
                for (var i = draw.StartLocation; i + 2 < draw.StartLocation + draw.DrawCount; i += 3)
                {
                    var a = Vector3.TransformCoordinate(local[wide ? large[i] : small[i]], piece.World);
                    var b = Vector3.TransformCoordinate(local[wide ? large[i + 1] : small[i + 1]], piece.World);
                    var c = Vector3.TransformCoordinate(local[wide ? large[i + 2] : small[i + 2]], piece.World);
                    var low = Vector3.Min(a, Vector3.Min(b, c));
                    var high = Vector3.Max(a, Vector3.Max(b, c));
                    if (low.X > reach.Maximum.X || low.Y > reach.Maximum.Y || low.Z > reach.Maximum.Z ||
                        high.X < reach.Minimum.X || high.Y < reach.Minimum.Y || high.Z < reach.Minimum.Z) continue;
                    triangles.Add(new Triangle(a, b - a, c - a));
                }
            }
        }
        return new TriangleTree(triangles.ToArray());
    }

    /// <summary>Points all over the battery's skin and the way each one faces.</summary>
    private static (Vector3 Point, Vector3 Normal)[] Sights(RevealBattery battery)
    {
        var side = Vector3.Normalize(Vector3.Cross(battery.Axis, MathF.Abs(battery.Axis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
        var other = Vector3.Cross(battery.Axis, side);
        var sights = new (Vector3, Vector3)[SightRings * SightSides];
        for (var i = 0; i < sights.Length; i++)
        {
            var along = ((i / SightSides) / (SightRings - 1f) * 2f - 1f) * 0.92f;
            var angle = (i % SightSides + 0.5f) * MathUtil.TwoPi / SightSides;
            var normal = side * MathF.Cos(angle) + other * MathF.Sin(angle);
            sights[i] = (battery.Center + battery.Axis * (along * battery.HalfLength) + normal * (battery.Radius + SkinGap), normal);
        }
        return sights;
    }

    /// <summary>Every view from one side of the battery the camera has room for.</summary>
    private static List<Candidate> Row(RevealRequest request, TriangleTree tree, (Vector3 Point, Vector3 Normal)[] sights, int turn)
    {
        var found = new List<Candidate>();
        var turned = MathF.IEEERemainder(turn * MathUtil.TwoPi / Turns, MathUtil.TwoPi);
        var yaw = request.Overview.From.Yaw + turned;
        foreach (var height in Heights)
            foreach (var share in Distances)
            {
                var view = new RevealView(yaw, -MathUtil.DegreesToRadians(height), request.RestDistance * share);
                var forward = view.Forward;
                var eye = request.Battery.Center - forward * view.Distance;
                var room = tree.Room(eye, WantedRoom);
                if (room < LeastRoom) continue;

                float seen = 0f, all = 0f;
                foreach (var (point, normal) in sights)
                {
                    var facing = Vector3.Dot(normal, eye - point) / Vector3.Distance(eye, point);
                    if (facing <= 0f) continue;
                    all += facing;
                    if (!tree.Blocks(point, eye)) seen += facing;
                }
                var visible = all > 0f ? seen / all : 0f;

                // How much there is to see of it, then a view from slightly above that shows its whole length and hardly turns the picture.
                var along = Vector3.Dot(request.Battery.Axis, forward);
                var slant = (height - 32f) / 26f;
                var score = 4f * visible
                    + 0.7f * MathF.Sqrt(Math.Max(1f - along * along, 0f))
                    + 0.8f * MathF.Exp(-slant * slant)
                    - 0.6f * MathF.Abs(turned) / MathUtil.Pi
                    - 0.9f * MathF.Abs(MathF.Log(share))
                    + 0.4f * Math.Min(room / WantedRoom, 1f);
                found.Add(new Candidate(view, visible, score));
            }
        return found;
    }

    /// <summary>
    /// What the picture is worth: things close in front of the lens spoil it, and depth behind the battery shows where in the
    /// room it is.
    /// </summary>
    private static float Picture(RevealRequest request, TriangleTree tree, in RevealView view)
    {
        const int columns = 11, rows = 7;
        const float tanY = 0.364f, tanX = tanY * 16f / 9f; // half of BatteryReveal.RestFov
        var rotation = Quaternion.RotationYawPitchRoll(view.Yaw, view.Pitch, 0f);
        var eye = request.Battery.Center - view.Forward * view.Distance;
        var blocked = 0f;
        var deep = 0f;
        for (var y = 0; y < rows; y++)
        for (var x = 0; x < columns; x++)
        {
            var ray = Vector3.Normalize(Vector3.Transform(new Vector3(((x + 0.5f) / columns * 2f - 1f) * tanX, ((y + 0.5f) / rows * 2f - 1f) * tanY, -1f), rotation));
            var hit = tree.FirstHit(eye, ray, Reach);
            blocked += MathUtil.Clamp(2f - 2.4f * hit / view.Distance, 0f, 1f);
            if (hit > view.Distance * 1.5f) deep += 1f;
        }
        const float all = columns * rows;
        return -3f * blocked / all + 0.5f * Math.Min(deep / all / 0.35f, 1f);
    }

    /// <summary>The way down to a view that touches the least, with the battery in sight as long as possible.</summary>
    private static (RevealPlan, float) BestWay(RevealRequest request, TriangleTree tree, Candidate candidate)
    {
        var best = default(RevealPlan);
        var bestScore = float.MinValue;
        for (var tilt = 0; tilt < Tilts.Length; tilt++)
            for (var turn = 0; turn < TurnParts.Length; turn++)
            {
                var path = request.Overview with { To = candidate.View, Tilt = Tilts[tilt], Turn = TurnParts[turn] };
                float touched = 0f, inSight = 0f, near = 0f;
                path.At(0f, out var last, out _, out _);
                for (var i = 1; i <= WaySteps; i++)
                {
                    path.At(i / (float)WaySteps, out var eye, out _, out var distance);
                    if (distance < Reach * 1.2f)
                    {
                        near++;
                        if (tree.Blocks(last, eye)) touched += 3f;
                        else if (tree.Room(eye, WantedRoom) is var room && room < WantedRoom && i < WaySteps - 6) touched += 1f - room / WantedRoom;
                        if (!tree.Blocks(request.Battery.Center + Vector3.Normalize(eye - request.Battery.Center) * (request.Battery.HalfLength + SkinGap), eye)) inSight++;
                    }
                    last = eye;
                }
                var score = candidate.Score - 0.35f * touched + SightBonus * inSight / near - 0.05f * (tilt + turn);
                if (score <= bestScore) continue;
                bestScore = score;
                best = new RevealPlan(candidate.View, path.Tilt, path.Turn, candidate.Visible, touched, default, 0f, 0, 0f);
            }
        return (best, bestScore);
    }
}

/// <summary>A triangle: one corner and the two sides from it.</summary>
internal readonly record struct Triangle(Vector3 Corner, Vector3 First, Vector3 Second)
{
    public Vector3 Low => Vector3.Min(Corner, Vector3.Min(Corner + First, Corner + Second));
    public Vector3 High => Vector3.Max(Corner, Vector3.Max(Corner + First, Corner + Second));
    public Vector3 Middle => Corner + (First + Second) / 3f;
}

/// <summary>Triangles sorted into a tree of boxes, for quick questions about rays and distances. Both sides of a triangle count.</summary>
internal sealed class TriangleTree
{
    private const int LeafSize = 6;
    private const int StackSize = 128;

    private struct Node
    {
        public Vector3 Low, High;
        public int First; // first triangle of a leaf, or the first of its two children
        public int Count; // triangles in a leaf, 0 = not a leaf
    }

    private readonly Triangle[] triangles;
    private readonly Node[] nodes;

    public int Count => triangles.Length;

    public TriangleTree(Triangle[] triangles)
    {
        this.triangles = triangles;
        nodes = new Node[Math.Max(2 * triangles.Length, 1)];
        var middles = new Vector3[triangles.Length];
        for (var i = 0; i < triangles.Length; i++) middles[i] = triangles[i].Middle;

        var used = 1;
        var open = new Stack<(int Node, int First, int Count)>();
        open.Push((0, 0, triangles.Length));
        while (open.TryPop(out var item))
        {
            var (index, first, count) = item;
            ref var node = ref nodes[index];
            node.Low = new Vector3(float.MaxValue);
            node.High = new Vector3(float.MinValue);
            Vector3 low = node.Low, high = node.High;
            for (var i = first; i < first + count; i++)
            {
                node.Low = Vector3.Min(node.Low, triangles[i].Low);
                node.High = Vector3.Max(node.High, triangles[i].High);
                low = Vector3.Min(low, middles[i]);
                high = Vector3.Max(high, middles[i]);
            }
            var size = high - low;
            var axis = size.X >= size.Y && size.X >= size.Z ? 0 : size.Y >= size.Z ? 1 : 2;
            if (count <= LeafSize || size[axis] <= 0f)
            {
                node.First = first;
                node.Count = count;
                continue;
            }

            var half = (low[axis] + high[axis]) * 0.5f;
            var split = first;
            for (var i = first; i < first + count; i++)
            {
                if (middles[i][axis] >= half) continue;
                (triangles[i], triangles[split]) = (triangles[split], triangles[i]);
                (middles[i], middles[split]) = (middles[split], middles[i]);
                split++;
            }
            if (split == first) split++; // rounding put all of them on one side
            node.First = used;
            used += 2;
            open.Push((node.First, first, split - first));
            open.Push((node.First + 1, split, first + count - split));
        }
    }

    /// <summary>Something stands between two points.</summary>
    public bool Blocks(Vector3 from, Vector3 to) => Cast(from, to - from, 1f, any: true) < 1f;

    /// <summary>Distance to the first thing along a ray (its direction has length 1), or <paramref name="longest"/>.</summary>
    public float FirstHit(Vector3 from, Vector3 direction, float longest) => Cast(from, direction, longest, any: false);

    private float Cast(Vector3 from, Vector3 ray, float nearest, bool any)
    {
        var inverse = new Vector3(1f / ray.X, 1f / ray.Y, 1f / ray.Z);
        Span<int> open = stackalloc int[StackSize];
        var top = 0;
        open[top++] = 0;
        while (top > 0)
        {
            ref readonly var node = ref nodes[open[--top]];
            var a = (node.Low - from) * inverse;
            var b = (node.High - from) * inverse;
            var enter = Math.Max(Math.Max(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y)), Math.Min(a.Z, b.Z));
            var leave = Math.Min(Math.Min(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)), Math.Max(a.Z, b.Z));
            if (leave < Math.Max(enter, 0f) || enter > nearest) continue;
            if (node.Count == 0 && nodes.Length > 1)
            {
                open[top++] = node.First;
                open[top++] = node.First + 1;
                continue;
            }
            for (var i = node.First; i < node.First + node.Count; i++)
            {
                ref readonly var triangle = ref triangles[i];
                var cross = Vector3.Cross(ray, triangle.Second);
                var determinant = Vector3.Dot(triangle.First, cross);
                if (determinant == 0f) continue;
                var scale = 1f / determinant;
                var offset = from - triangle.Corner;
                var u = Vector3.Dot(offset, cross) * scale;
                if (u < 0f || u > 1f) continue;
                var q = Vector3.Cross(offset, triangle.First);
                var v = Vector3.Dot(ray, q) * scale;
                if (v < 0f || u + v > 1f) continue;
                var hit = Vector3.Dot(triangle.Second, q) * scale;
                if (hit <= 0f || hit >= nearest) continue;
                nearest = hit;
                if (any) return nearest;
            }
        }
        return nearest;
    }

    /// <summary>Distance from a point to the nearest triangle, at most <paramref name="wanted"/>.</summary>
    public float Room(Vector3 point, float wanted)
    {
        var nearest = wanted * wanted;
        Span<int> open = stackalloc int[StackSize];
        var top = 0;
        open[top++] = 0;
        while (top > 0)
        {
            ref readonly var node = ref nodes[open[--top]];
            if (Vector3.DistanceSquared(Vector3.Clamp(point, node.Low, node.High), point) >= nearest) continue;
            if (node.Count == 0 && nodes.Length > 1)
            {
                open[top++] = node.First;
                open[top++] = node.First + 1;
                continue;
            }
            for (var i = node.First; i < node.First + node.Count; i++)
            {
                var squared = Vector3.DistanceSquared(Nearest(triangles[i], point), point);
                if (squared < nearest) nearest = squared; // never true for the NaN of a triangle without an area
            }
        }
        return MathF.Sqrt(nearest);
    }

    /// <summary>The point of a triangle nearest to <paramref name="point"/> (Ericson, Real-Time Collision Detection 5.1.5).</summary>
    private static Vector3 Nearest(in Triangle triangle, Vector3 point)
    {
        var a = triangle.Corner;
        var ab = triangle.First;
        var ac = triangle.Second;
        var ap = point - a;
        var d1 = Vector3.Dot(ab, ap);
        var d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0f && d2 <= 0f) return a;
        var bp = ap - ab;
        var d3 = Vector3.Dot(ab, bp);
        var d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0f && d4 <= d3) return a + ab;
        var vc = d1 * d4 - d3 * d2;
        if (vc <= 0f && d1 >= 0f && d3 <= 0f) return a + ab * (d1 / (d1 - d3));
        var cp = ap - ac;
        var d5 = Vector3.Dot(ab, cp);
        var d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0f && d5 <= d6) return a + ac;
        var vb = d5 * d2 - d1 * d6;
        if (vb <= 0f && d2 >= 0f && d6 <= 0f) return a + ac * (d2 / (d2 - d6));
        var va = d3 * d6 - d5 * d4;
        if (va <= 0f && d4 - d3 >= 0f && d5 - d6 >= 0f) return a + ab + (ac - ab) * ((d4 - d3) / (d4 - d3 + (d5 - d6)));
        var scale = 1f / (va + vb + vc);
        return a + ab * (vb * scale) + ac * (vc * scale);
    }
}
