using System;
using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Graphics;
using Stride.Physics;
using Stride.Rendering;
using Stride.Rendering.Colors;
using Stride.Rendering.Compositing;
using Stride.Rendering.Images;
using Stride.Rendering.Lights;
using Stride.Rendering.Materials;
using Stride.Rendering.Materials.ComputeColors;
using Stride.Rendering.ProceduralModels;

namespace TooLate;

/// <summary>
/// Handheld flashlight. Put this on the Camera entity next to <see cref="PlayerController"/>:
/// it sits in the player's right hand and points where the player looks.
/// The battery is the game timer: the light is always on while it has charge, dims and flickers
/// as it runs out and goes dark at zero.
/// </summary>
public class Flashlight : SyncScript
{
    // ---------------- Battery ----------------
    /// <summary>Seconds of light a full battery gives.</summary>
    public float BatteryDuration { get; set; } = 75f;
    /// <summary>How much dimmer the light is right before the battery dies (0 = no dimming, 1 = fades to black).</summary>
    public float LowBatteryDimming { get; set; } = 0.4f;
    /// <summary>The light starts to flicker when this many seconds of battery are left.</summary>
    public float FlickerTime { get; set; } = 20f;

    // ---------------- Light ----------------
    /// <summary>Light cookie (projective texture) giving the beam its hotspot, spill and lens imperfections.</summary>
    public Texture Cookie { get; set; }
    /// <summary>Brightness of the beam at full charge.</summary>
    public float Intensity { get; set; } = 240f;
    /// <summary>Warm-white color of a fresh battery.</summary>
    public Color3 LightColor { get; set; } = new Color3(1f, 0.92f, 0.81f);
    /// <summary>Color the light shifts towards as the battery empties.</summary>
    public Color3 LowBatteryColor { get; set; } = new Color3(1f, 0.68f, 0.42f);
    /// <summary>Full cone angle (degrees) of the full-brightness part of the beam.</summary>
    public float AngleInner { get; set; } = 24f;
    /// <summary>Full cone angle (degrees) where the beam ends.</summary>
    public float AngleOuter { get; set; } = 50f;
    /// <summary>Distance (meters) where the light has faded out.</summary>
    public float Range { get; set; } = 14f;
    /// <summary>Flashlight shadow map size at Max quality (the lower quality levels use smaller maps).</summary>
    public LightShadowMapSize ShadowMapSize { get; set; } = LightShadowMapSize.XLarge;
    /// <summary>Shadow edge softening at Max quality.</summary>
    public LightShadowMapFilterTypePcfSize ShadowFilterSize { get; set; } = LightShadowMapFilterTypePcfSize.Filter7x7;
    /// <summary>
    /// Shadow depth bias in shadow map texels; every quality level gets the same number of its own (bigger or smaller)
    /// texels. Too low: stripes or speckles ("shadow acne") on surfaces the beam grazes. Too high: shadows start away
    /// from where things touch the floor or a wall, so the things look like they float.
    /// </summary>
    public float ShadowBias { get; set; } = 4f;
    /// <summary>
    /// How far (shadow map texels, at <see cref="ShadowNormalBiasDistance"/>) shadow lookups move off surfaces the beam
    /// grazes; fights shadow acne there without pushing contact shadows away like a bigger <see cref="ShadowBias"/>.
    /// </summary>
    public float ShadowNormalBias { get; set; } = 3f;
    /// <summary>Brightness of the faint bounce light that lights the hand and the flashlight body.</summary>
    public float HandFillIntensity { get; set; } = 0.03f;
    /// <summary>Glow of the lens while the light is on.</summary>
    public float LensGlow { get; set; } = 4f;

    // ---------------- Dead battery ----------------
    /// <summary>
    /// After the light dies the eyes slowly adjust: a very dim, cold, short-range light in front of the player
    /// makes shapes within a couple of meters faintly readable. Brightness when fully adjusted.
    /// </summary>
    public float DarkVisionIntensity { get; set; } = 0.22f;
    /// <summary>Reach (meters) of the dark-adjusted vision.</summary>
    public float DarkVisionRange { get; set; } = 3.5f;
    /// <summary>Seconds of complete darkness before the eyes start to adjust, and seconds the adjustment takes.</summary>
    public float DarkVisionDelay { get; set; } = 0.75f;
    public float DarkVisionFadeIn { get; set; } = 4f;
    public Color3 DarkVisionColor { get; set; } = new Color3(0.55f, 0.65f, 1f);

    // ---------------- Dropped (death) ----------------
    /// <summary>
    /// When the player dies the hand lets go (<see cref="PlayerController.HandReleased"/>) and the flashlight tumbles
    /// to the floor. The knock makes the dead battery sputter: brightness of that flicker, as a fraction of <see cref="Intensity"/>.
    /// </summary>
    public float DroppedIntensity { get; set; } = 0.45f;
    /// <summary>Seconds the dropped flashlight sputters before it fades out for good (over <see cref="DroppedFadeTime"/>).</summary>
    public float DroppedLightTime { get; set; } = 4f;
    public float DroppedFadeTime { get; set; } = 1.5f;
    /// <summary>Speed (m/s) the dropped flashlight is tossed forward with, on top of the hand's motion, so it lands in front of the face.</summary>
    public float DropToss { get; set; } = 0.7f;

    // ---------------- On the floor (main menu) ----------------
    /// <summary>Brightness (fraction of <see cref="Intensity"/>) of the flashlight lying on the floor behind the main menu.</summary>
    public float FloorIntensity { get; set; } = 0.55f;
    /// <summary>How hard it flickers lying on the floor, 0 (steady) to 1 (about to die).</summary>
    public float FloorFlicker { get; set; } = 0.85f;
    /// <summary>Brightness of the light spilling around the lens onto the flashlight and the floor next to it.</summary>
    public float FloorFillIntensity { get; set; } = 0.35f;

    // ---------------- Light shafts ----------------
    /// <summary>Volumetric light shafts: a faint hint of dust in the beam.</summary>
    public bool LightShafts { get; set; } = true;
    /// <summary>
    /// Dust density in the beam. Higher values fog up everything in front of the light (0.0006 was a heavy fog);
    /// 0.0003 keeps a faint haze that still reads as a beam in a dusty room.
    /// </summary>
    public float LightShaftDensity { get; set; } = 0.0003f;
    public int LightShaftSamples { get; set; } = 24;
    /// <summary>
    /// The dust starts this far (meters) in front of the lens. Right at the lens the in-scattered light is so
    /// strong that it would fog up the view, so that part of the beam is left clear.
    /// </summary>
    public float LightShaftStart { get; set; } = 1.2f;
    /// <summary>The dust ends this far (meters) in front of the lens.</summary>
    public float LightShaftEnd { get; set; } = 12f;

    // ---------------- Placement ----------------
    /// <summary>
    /// Flashlight position relative to the right hand anchor, in anchor space. The anchor sits on the barrel axis
    /// where it rests in the hand, with -Z along the barrel (PlayerController aims it at the point
    /// <see cref="AimDistance"/> ahead of the eyes), so -Z slides the light forward along the hand.
    /// </summary>
    public Vector3 HandOffset { get; set; } = new Vector3(0f, 0f, -0.014f);
    /// <summary>Flashlight grip position relative to the eyes when there are no arms (view space).</summary>
    public Vector3 FallbackOffset { get; set; } = new Vector3(0.2f, -0.22f, -0.4f);
    /// <summary>The beam converges on the view direction this far (meters) in front of the eyes.</summary>
    public float AimDistance { get; set; } = 4f;

    // ---------------- State (contract) ----------------
    /// <summary>Seconds of light left (0 to <see cref="BatteryDuration"/>).</summary>
    [DataMemberIgnore]
    public float BatteryRemaining { get; set; } // Mod menu: sets it; make the setter private again when removing
    /// <summary>Battery charge from 1 (full) to 0 (empty).</summary>
    [DataMemberIgnore]
    public float BatteryFraction => BatteryDuration > 0f ? BatteryRemaining / BatteryDuration : 0f;
    [DataMemberIgnore]
    public bool IsDepleted => BatteryRemaining <= 0f;
    /// <summary>When false the battery does not run down (e.g. after the game is won).</summary>
    [DataMemberIgnore]
    public bool Draining { get; set; } = true;
    /// <summary>
    /// Flicker of a light that is not running down (the "How to play" hallway): 0 = steady, up to 1 = like the last
    /// seconds of the battery. Only while the battery has more than <see cref="FlickerTime"/> left.
    /// </summary>
    [DataMemberIgnore]
    public float ExtraFlicker { get; set; }
    /// <summary>
    /// How much of the dark-adjusted vision is left after the light died, 1 (all) to 0 (nothing): GameManager lowers
    /// it as the time in the dark runs out, so it gets harder and harder to see.
    /// </summary>
    [DataMemberIgnore]
    public float VisionScale { get; set; } = 1f;
    /// <summary>True while it lies on the floor for the main menu (<see cref="LayOnFloor"/>).</summary>
    [DataMemberIgnore]
    public bool IsOnFloor => onFloor;
    /// <summary>The flashlight is not drawn and gives no light, wherever it lies (<see cref="BatteryReveal"/>).</summary>
    internal bool Hidden
    {
        set
        {
            hidden = value;
            foreach (var part in flashlight.Transform.Children)
                if (part.Entity.Get<ModelComponent>() is { } model) model.Enabled = !value;
            UpdateLight(0f);
        }
    }
    /// <summary>Root entity of the flashlight's model (PlayerController leaves it out of its death proxies).</summary>
    internal Entity ModelRoot => flashlight;
    /// <summary>Where the beam comes from this frame (world position), for the <see cref="Apparition"/>.</summary>
    internal Vector3 BeamOrigin => flashlight.Transform.Position + Vector3.Transform(new Vector3(0f, 0f, LensZ), flashlight.Transform.Rotation);
    /// <summary>Where the beam points this frame (world direction).</summary>
    internal Vector3 BeamDirection => Vector3.Transform(-Vector3.UnitZ, flashlight.Transform.Rotation);
    /// <summary>Brightness of the beam right now, flicker included: 1 = <see cref="Intensity"/>, 0 = dark.</summary>
    internal float BeamBrightness => light.Enabled ? light.Intensity / Intensity : 0f;

    /// <summary>
    /// Graphics quality (Settings menu): flashlight shadow resolution and softness, light shafts and ambient occlusion.
    /// Takes effect immediately; set before the script starts it is applied on start. Unset, the saved
    /// <see cref="GameOptions.Quality"/> is used.
    /// </summary>
    [DataMemberIgnore]
    public QualityLevel Quality
    {
        get => quality ?? QualityLevel.Max;
        set
        {
            quality = value;
            if (light != null) ApplyQuality();
        }
    }

    /// <summary>Near plane of Stride's spot light shadow projection (LightSpotShadowMapRenderer).</summary>
    private const float SpotShadowNearPlane = 0.01f;
    /// <summary>Size of Stride's shadow map atlas (ShadowMapRenderer: 4 x 1024): the unit of its normal offset.</summary>
    private const float ShadowAtlasSize = 4096f;
    /// <summary>Distance (meters) at which <see cref="ShadowNormalBias"/> is measured in texels.</summary>
    private const float ShadowNormalBiasDistance = 2f;

    private const float LensZ = -0.112f; // front of the lens in flashlight space (-Z is forward)
    private const float TailZ = 0.081f;  // back of the tail cap
    /// <summary>Gap kept between the flashlight and walls/furniture when the hand lets go.</summary>
    private const float DropMargin = 0.03f;
    /// <summary>Radius of the kinematic sphere that keeps the dropped flashlight away from the falling head (the camera).</summary>
    private const float HeadRadius = 0.12f;
    /// <summary>Radius of the flashlight's head: the dropped flashlight is swept as a capsule this wide (<see cref="OutOfGeometry"/>).</summary>
    private const float DropProbeRadius = 0.023f;
    /// <summary>Physics groups of the dropped flashlight and of the head sphere: they collide with each other and the flashlight with the room, never with the player's capsule.</summary>
    private const CollisionFilterGroups DroppedGroup = CollisionFilterGroups.CustomFilter2;
    private const CollisionFilterGroups HeadGroup = CollisionFilterGroups.CustomFilter1;
    private const CollisionFilterGroupFlags Room = CollisionFilterGroupFlags.AllFilter
        & ~(CollisionFilterGroupFlags.CharacterFilter | CollisionFilterGroupFlags.CustomFilter1 | CollisionFilterGroupFlags.CustomFilter2);

    private PlayerController player;
    private Entity flashlight;
    private LightComponent light;
    private LightComponent handFill;
    private LightComponent darkVision;
    private float darkTime;
    private LightShaftComponent lightShaft;
    private ColorRgbProvider lightColor;
    private Material lensMaterial;
    private LightSpot spot;
    private QualityLevel? quality;
    private bool lightShaftsAllowed = true;

    private readonly Random random = new Random();
    private float time;
    private float burstTimer;
    private float burstStepTimer;
    private float burstLevel = 1f;
    // This frame's flicker for GameAudio: how far a burst has dropped the light, and how unsteady the light is.
    private float flickerCrackle;
    private float flickerUnsteadiness;

    // Dropped (death)
    private bool dropped;
    private float dropTime;
    private RigidbodyComponent dropBody;
    private Entity head;
    private CapsuleColliderShape dropProbe;
    private Vector3 lastHeldPosition;
    private Vector3 heldVelocity;

    // On the floor (main menu)
    private bool onFloor;
    private Vector3 floorPosition;
    private Quaternion floorRotation;

    private bool hidden;

    public Flashlight()
    {
        // Run after PlayerController has placed the camera and the arms for this frame.
        Priority = 10;
    }

    public override void Start()
    {
        BatteryRemaining = BatteryDuration;
        player = Entity.Get<PlayerController>();
        if (player == null)
        {
            Log.Error("Flashlight: needs a PlayerController on the same entity.");
            return;
        }

        flashlight = BuildFlashlightModel();

        // Spot light just in front of the lens, shining down the flashlight's -Z axis.
        lightColor = new ColorRgbProvider(LightColor);
        spot = new LightSpot
        {
            Color = lightColor,
            AngleInner = AngleInner,
            AngleOuter = AngleOuter,
            Range = Range,
            ProjectiveTexture = Cookie,
            // The cookie is projected from this plane; receivers closer to the light than this (default 1 m)
            // sample the cookie wrongly, which showed as a dark band with a bright patch on the floor near the player.
            ProjectionPlaneDistance = 0.05f,
        };
        spot.Shadow.Enabled = true;
        // Shadow map size, filter and bias come from the quality level (ApplyQuality).
        if (Cookie == null) Log.Warning("Flashlight: no Cookie texture set, the beam has no pattern.");

        light = new LightComponent { Type = spot, Intensity = Intensity };
        var lightEntity = new Entity("Flashlight Beam") { Transform = { Position = new Vector3(0f, 0f, LensZ - 0.01f) } };
        lightEntity.Add(light);

        if (LightShafts)
        {
            lightShaft = new LightShaftComponent { DensityFactor = LightShaftDensity, SampleCount = LightShaftSamples };
            lightEntity.Add(lightShaft);

            // The light shafts are only ray-marched inside this box, which moves with the beam and covers
            // the cone from LightShaftStart to LightShaftEnd.
            var cube = new Model();
            new ProceduralModelDescriptor(new CubeProceduralModel { Size = Vector3.One }).GenerateModel(Services, cube);
            var start = Math.Max(LightShaftStart, 0.05f);
            var end = Math.Max(LightShaftEnd, start + 0.1f);
            var width = 2.1f * end * (float)Math.Tan(MathUtil.DegreesToRadians(AngleOuter * 0.5f));
            var lightShaftVolume = new Entity("Flashlight Light Shaft Volume")
            {
                Transform = { Position = new Vector3(0f, 0f, -(start + end) * 0.5f), Scale = new Vector3(width, width, end - start) },
            };
            lightShaftVolume.Add(new LightShaftBoundingVolumeComponent { Model = cube, LightShaft = lightShaft });
            lightEntity.AddChild(lightShaftVolume);
        }
        flashlight.AddChild(lightEntity);

        // Faint short-range bounce light so the hand and the flashlight are not pitch black. It sits above the body,
        // behind the lens, so it stays out of a wall the flashlight is pressed against.
        handFill = new LightComponent
        {
            Type = new LightPoint { Color = new ColorRgbProvider(LightColor), Radius = 0.5f },
            Intensity = HandFillIntensity,
        };
        var fillEntity = new Entity("Flashlight Hand Fill") { Transform = { Position = new Vector3(0f, 0.1f, -0.06f) } };
        fillEntity.Add(handFill);
        flashlight.AddChild(fillEntity);

        Entity.Scene.Entities.Add(flashlight);

        darkVision = new LightComponent
        {
            Type = new LightPoint { Color = new ColorRgbProvider(DarkVisionColor), Radius = DarkVisionRange },
            Intensity = 0f,
            Enabled = false,
        };
        Entity.Scene.Entities.Add(new Entity("Dark Vision") { darkVision });

        quality ??= GameOptions.Load().Quality;
        ApplyQuality();

        PlaceFlashlight();
        UpdateLight(0f);
    }

    public override void Update()
    {
        if (flashlight == null) return;

        var dt = (float)Game.UpdateTime.Elapsed.TotalSeconds;
        if (Draining && BatteryRemaining > 0f)
            BatteryRemaining = MathUtil.Clamp(BatteryRemaining - dt, 0f, BatteryDuration);

        if (!onFloor)
        {
            if (player.HandReleased && !dropped) Drop();
            else if (!player.HandReleased && dropped) PickUp();
        }

        if (dropped)
        {
            dropTime += dt;
            head.Transform.Position = player.EyePosition;
            GameAudio.FlashlightMotion(dropBody.LinearVelocity, dropBody.AngularVelocity, dropTime <= dt, dt);
        }
        else if (!onFloor)
        {
            PlaceFlashlight();
            // The hand's speed, handed on to the flashlight when it is dropped.
            var position = flashlight.Transform.Position;
            if (dt > 0f) heldVelocity = (position - lastHeldPosition) / dt;
            lastHeldPosition = position;
        }
        UpdateLight(dt);
    }

    /// <summary>Fills the battery and turns the light back on (back in the hand if it was dropped and the player is up again).</summary>
    public void Recharge()
    {
        BatteryRemaining = BatteryDuration;
        burstTimer = 0f;
        burstLevel = 1f;
        darkTime = 0f;
        if (dropped && !player.HandReleased) PickUp();
    }

    /// <summary>
    /// Main-menu backdrop: the flashlight lies still on the floor at this pose (the lens along -Z of
    /// <paramref name="rotation"/>), on and flickering hard, instead of being held. <see cref="TakeFromFloor"/> puts it
    /// back in the hand.
    /// </summary>
    public void LayOnFloor(Vector3 position, Quaternion rotation)
    {
        if (flashlight == null) return; // not started yet; asked again next frame
        if (dropped) ReleaseDropBody();
        onFloor = true;
        burstTimer = 0f;
        flashlight.Transform.Position = floorPosition = position;
        flashlight.Transform.Rotation = floorRotation = rotation;
    }

    /// <summary>Back in the hand after <see cref="LayOnFloor"/>.</summary>
    public void TakeFromFloor()
    {
        if (!onFloor) return;
        onFloor = false;
        BackInHand();
    }

    /// <summary>
    /// The hand lets go as the player dies: the flashlight becomes a physics body that keeps the hand's motion, tumbles
    /// to the floor and rolls. It collides with the room, the furniture, the small props (PlayerController's death
    /// proxies) and a sphere around the falling head (so it never ends up in the view), but not with the player's capsule.
    /// </summary>
    private void Drop()
    {
        dropped = true;
        dropTime = 0f;
        burstTimer = 0f;

        var rotation = flashlight.Transform.Rotation;
        flashlight.Transform.Position = OutOfGeometry(flashlight.Transform.Position, rotation);

        // The slim body and the wider head, both rounded so it can never come to rest standing on an end: it lies on
        // its side and rolls in an arc like a real flashlight.
        dropBody = new RigidbodyComponent
        {
            Mass = 0.25f,
            Friction = 0.7f,
            RollingFriction = 0.001f,
            Restitution = 0.25f,
            LinearDamping = 0.05f,
            AngularDamping = 0.3f,
            CcdMotionThreshold = 0.01f,
            CcdSweptSphereRadius = 0.012f,
            CollisionGroup = DroppedGroup,
            CanCollideWith = Room | CollisionFilterGroupFlags.CustomFilter1,
        };
        dropBody.ColliderShapes.Add(new CapsuleColliderShapeDesc
        {
            Radius = 0.016f, Length = 0.109f, Orientation = ShapeOrientation.UpZ, LocalOffset = new Vector3(0f, 0f, 0.0105f),
        });
        dropBody.ColliderShapes.Add(new CapsuleColliderShapeDesc
        {
            Radius = 0.023f, Length = 0.005f, Orientation = ShapeOrientation.UpZ, LocalOffset = new Vector3(0f, 0f, -0.09f),
        });
        flashlight.Add(dropBody);

        var forward = Vector3.Transform(-Vector3.UnitZ, player.ViewRotation);
        forward.Y = 0f;
        if (forward.LengthSquared() > 1e-4f) forward.Normalize();
        dropBody.LinearVelocity = heldVelocity + forward * DropToss + new Vector3(0f, 0.3f, 0f);
        // Only a little spin: it lands lying on its side, still pointing roughly where the player looked, so its
        // flickering light stays in front of the falling player.
        dropBody.AngularVelocity = new Vector3(RandomRange(-1.5f, 1.5f), RandomRange(-1.5f, 1.5f), RandomRange(-1.5f, 1.5f));

        var headBody = new RigidbodyComponent
        {
            IsKinematic = true,
            CollisionGroup = HeadGroup,
            CanCollideWith = CollisionFilterGroupFlags.CustomFilter2,
        };
        headBody.ColliderShapes.Add(new SphereColliderShapeDesc { Radius = HeadRadius });
        head = new Entity("Fallen Head") { Transform = { Position = player.EyePosition } };
        head.Add(headBody);
        Entity.Scene.Entities.Add(head);
    }

    /// <summary>Back in the hand (the player is up again).</summary>
    private void PickUp()
    {
        ReleaseDropBody();
        BackInHand();
    }

    /// <summary>Removes the physics body and the head sphere of the dropped flashlight.</summary>
    private void ReleaseDropBody()
    {
        dropped = false;
        flashlight.Components.Remove(dropBody);
        dropBody = null;
        head.Scene = null;
        head = null;
    }

    private void BackInHand()
    {
        burstTimer = 0f;
        burstLevel = 1f;
        PlaceFlashlight();
        lastHeldPosition = flashlight.Transform.Position;
        heldVelocity = Vector3.Zero;
    }

    /// <summary>
    /// Pulls the flashlight back towards the eyes when its held pose pokes into a wall, furniture or a prop (the hand
    /// reaches past the player's capsule), so the physics body never starts inside anything: the whole flashlight (a
    /// capsule as wide as its head, turned like it) is swept from the eyes, which PlayerController keeps clear, to the hand.
    /// </summary>
    private Vector3 OutOfGeometry(Vector3 position, Quaternion rotation)
    {
        var simulation = this.GetSimulation();
        if (simulation == null) return position;

        dropProbe ??= new CapsuleColliderShape(false, DropProbeRadius, TailZ - LensZ - 2f * DropProbeRadius, ShapeOrientation.UpZ);
        var middle = Vector3.Transform(new Vector3(0f, 0f, 0.5f * (LensZ + TailZ)), rotation);
        var from = player.EyePosition;
        var to = position + middle;
        var path = to - from;
        var length = path.Length();
        if (length < 1e-4f) return position;
        var turn = Matrix.RotationQuaternion(rotation);
        var hit = simulation.ShapeSweep(dropProbe, turn * Matrix.Translation(from), turn * Matrix.Translation(to + path / length * DropMargin),
            CollisionFilterGroups.DefaultFilter, Room);
        if (!hit.Succeeded) return position;
        return from + path / length * Math.Max(hit.HitFraction * (length + DropMargin) - DropMargin, 0f) - middle;
    }

    private float RandomRange(float min, float max) => min + (float)random.NextDouble() * (max - min);

    /// <summary>
    /// Puts the flashlight in the right hand: position and orientation come from the hand anchor, whose -Z axis
    /// PlayerController keeps aimed at the point the player looks at (tilted where the flashlight presses against
    /// something), so the barrel rests in the hand. Scripts run before the transform and animation processors, so the
    /// anchor's WorldMatrix is from the last frame; using it would make the flashlight trail behind the hand. Instead
    /// PlayerController's pose of the anchor relative to the arms for this frame is put on the arms' transform for
    /// this frame, which PlayerController has already set.
    /// </summary>
    private void PlaceFlashlight()
    {
        var anchor = player.RightHandAnchor;
        var arms = anchor?.GetParent();
        if (arms != null && TryGetAnchorPose(arms, out var anchorPose))
        {
            anchorPose.Decompose(out _, out Quaternion rotation, out var position);
            flashlight.Transform.Position = position + Vector3.Transform(HandOffset, rotation);
            flashlight.Transform.Rotation = rotation;
            return;
        }

        // No arms: hold it in front of the eyes, aimed at the point the player looks at.
        var view = player.ViewRotation;
        var eye = player.EyePosition;
        var grip = eye + Vector3.Transform(FallbackOffset, view);
        var forward = Vector3.Transform(-Vector3.UnitZ, view);
        var up = Vector3.Transform(Vector3.UnitY, view);
        var aimPoint = eye + forward * Math.Max(AimDistance, 0.5f);
        flashlight.Transform.Position = grip;
        flashlight.Transform.Rotation = LookRotation(Vector3.Normalize(aimPoint - grip), up);
    }

    private bool TryGetAnchorPose(Entity arms, out Matrix pose)
    {
        pose = default;
        if (!player.TryGetRightHandAnchorPose(out var anchorInArms)) return false; // not posed yet

        // The arms entity is a root entity, so its local matrix is its world matrix for this frame.
        arms.Transform.UpdateLocalMatrix();
        pose = anchorInArms * arms.Transform.LocalMatrix;
        return true;
    }

    /// <summary>Rotation whose -Z axis points along <paramref name="forward"/>.</summary>
    private static Quaternion LookRotation(Vector3 forward, Vector3 up)
    {
        var back = -forward;
        var right = Vector3.Normalize(Vector3.Cross(up, back));
        var newUp = Vector3.Cross(back, right);
        var m = Matrix.Identity;
        m.Right = right;
        m.Up = newUp;
        m.Backward = back;
        return Quaternion.RotationMatrix(m);
    }

    private void UpdateLight(float dt)
    {
        time += dt;
        flickerCrackle = flickerUnsteadiness = 0f;
        float level;
        if (hidden) level = 0f;
        else if (dropped) level = DroppedLevel(dt);
        else if (onFloor) level = FloorIntensity * Flicker(FloorFlicker, dt);
        else level = IsDepleted ? 0f : BatteryLevel(dt);
        var inHand = !dropped && !onFloor;
        GameAudio.FlashlightUpdate(flashlight.Transform.Position, flickerCrackle, flickerUnsteadiness);

        light.Enabled = level > 0.001f;
        light.Intensity = Intensity * level;
        handFill.Enabled = light.Enabled && (inHand || onFloor);
        handFill.Intensity = (onFloor ? FloorFillIntensity : HandFillIntensity) * level;
        // No dust shafts out of the hand: their volume then cuts through the floor and walls, which renders black squares.
        if (lightShaft != null) lightShaft.Enabled = light.Enabled && lightShaftsAllowed && inHand;

        // The light warms up (yellows) as the battery empties; out of the hand it is a dying light.
        var drained = inHand ? 1f - BatteryFraction : 1f;
        lightColor.Value = Color3.Lerp(LightColor, LowBatteryColor, MathUtil.Clamp(drained * drained, 0f, 1f));

        lensMaterial?.Passes[0].Parameters.Set(MaterialKeys.EmissiveIntensity, LensGlow * level);

        // Dead battery: the eyes adjust to the dark over a few seconds, then lose it again as VisionScale drops.
        darkTime = IsDepleted ? darkTime + dt : 0f;
        var adjust = DarkVisionFadeIn > 0f ? MathUtil.Clamp((darkTime - DarkVisionDelay) / DarkVisionFadeIn, 0f, 1f) : (darkTime > DarkVisionDelay ? 1f : 0f);
        adjust = hidden ? 0f : MathUtil.SmoothStep(adjust) * MathUtil.Clamp(VisionScale, 0f, 1f);
        darkVision.Enabled = adjust > 0f;
        darkVision.Intensity = DarkVisionIntensity * adjust;
        if (darkVision.Enabled)
        {
            // A little in front of and below the eyes, so the hands are not lit much more than what is ahead.
            var view = player.ViewRotation;
            darkVision.Entity.Transform.Position = player.EyePosition + Vector3.Transform(new Vector3(0f, -0.2f, -0.9f), view);
        }
    }

    /// <summary>The dropped flashlight sputters (loose contacts after the knock), then dies for good.</summary>
    private float DroppedLevel(float dt)
    {
        var fade = DroppedFadeTime > 0f
            ? 1f - MathUtil.Clamp((dropTime - DroppedLightTime) / DroppedFadeTime, 0f, 1f)
            : dropTime < DroppedLightTime ? 1f : 0f;
        return fade > 0f ? DroppedIntensity * fade * Flicker(0.65f, dt) : 0f;
    }

    /// <summary>
    /// Behind a loading screen: shines from <paramref name="position"/> along <paramref name="rotation"/> with the light the
    /// <see cref="LoadingTour"/> asks for, for this frame. <see cref="EndShowForLoading"/> ends it.
    /// </summary>
    internal void ShowForLoading(Vector3 position, Quaternion rotation, LoadingLight shown)
    {
        flashlight.Transform.Position = position;
        flashlight.Transform.Rotation = rotation;
        spot.AngleOuter = shown == LoadingLight.Everything ? 90f : AngleOuter;
        spot.Range = shown == LoadingLight.Everything ? 100f : 0.1f;
        var dark = shown == LoadingLight.Dark;
        light.Enabled = handFill.Enabled = !dark;
        if (lightShaft != null) lightShaft.Enabled = !dark && lightShaftsAllowed;
        darkVision.Enabled = dark;
        darkVision.Intensity = DarkVisionIntensity;
        darkVision.Entity.Transform.Position = position;
    }

    /// <summary>Back where it was, in the hand or on the floor, with its own light.</summary>
    internal void EndShowForLoading()
    {
        spot.AngleOuter = AngleOuter;
        spot.Range = Range;
        if (onFloor)
        {
            flashlight.Transform.Position = floorPosition;
            flashlight.Transform.Rotation = floorRotation;
        }
        else PlaceFlashlight();
        UpdateLight(0f);
    }

    private void ApplyQuality()
    {
        var level = Quality;
        // A bigger map costs almost nothing (one depth-only pass), but its smaller texels allow a smaller bias, so
        // shadows stay attached at the lower levels too; the filter (texture reads per lit pixel) is what costs.
        (spot.Shadow.Size, var filter) = level switch
        {
            QualityLevel.Low => (LightShadowMapSize.Medium, LightShadowMapFilterTypePcfSize.Filter3x3),
            QualityLevel.Medium => (LightShadowMapSize.Large, LightShadowMapFilterTypePcfSize.Filter5x5),
            QualityLevel.High => (LightShadowMapSize.XLarge, LightShadowMapFilterTypePcfSize.Filter5x5),
            _ => (ShadowMapSize, ShadowFilterSize),
        };
        if (spot.Shadow.Filter is not LightShadowMapFilterTypePcf pcf || pcf.FilterSize != filter)
            spot.Shadow.Filter = new LightShadowMapFilterTypePcf { FilterSize = filter };

        // Bias in texels of this level's map. Stride caps a spot light's map at 1024 x the size factor (Small 256 ...
        // XLarge 2048), which the flashlight's cone always reaches on a window of 1280 px or more.
        var resolution = 1024f * MathF.Pow(2f, (int)spot.Shadow.Size - (int)LightShadowMapSize.Large);
        var texelPerMeter = 2f * MathF.Tan(MathUtil.DegreesToRadians(AngleOuter * 0.5f)) / resolution; // texel width / distance
        // Stride subtracts DepthBias from the projected depth before the perspective divide, which shifts the compared
        // depth by a fixed fraction of the distance to the light: fraction = DepthBias / (near + DepthBias).
        var fraction = Math.Clamp(ShadowBias * texelPerMeter, 0f, 0.5f);
        spot.Shadow.BiasParameters.DepthBias = SpotShadowNearPlane * fraction / (1f - fraction);
        // The normal offset is in world units: 2 * NormalOffsetScale / atlas size * (1 - N.L).
        spot.Shadow.BiasParameters.NormalOffsetScale = ShadowNormalBias * texelPerMeter * ShadowNormalBiasDistance * ShadowAtlasSize * 0.5f;

        lightShaftsAllowed = level >= QualityLevel.High;
        if (lightShaft != null)
        {
            lightShaft.SampleCount = level == QualityLevel.Max ? LightShaftSamples : Math.Max(8, LightShaftSamples / 2);
            lightShaft.Enabled = light.Enabled && lightShaftsAllowed && !dropped && !onFloor;
        }

        // Screen effects of the game's forward renderer.
        var renderer = FindForwardRenderer(SceneSystem.GraphicsCompositor?.Game);
        if (renderer == null) return;
        if (renderer.LightShafts != null) renderer.LightShafts.Enabled = lightShaftsAllowed;
        if (renderer.PostEffects is PostProcessingEffects post)
            post.AmbientOcclusion.Enabled = level >= QualityLevel.High;
    }

    internal static ForwardRenderer FindForwardRenderer(ISceneRenderer renderer)
    {
        switch (renderer)
        {
            case ForwardRenderer forward:
                return forward;
            case SceneCameraRenderer camera:
                return FindForwardRenderer(camera.Child);
            case SceneRendererCollection collection:
                foreach (var child in collection.Children)
                {
                    var found = FindForwardRenderer(child);
                    if (found != null) return found;
                }
                return null;
            default:
                return null;
        }
    }

    /// <summary>Brightness multiplier: slight dimming over the battery life, flicker near the end.</summary>
    private float BatteryLevel(float dt)
    {
        var fraction = MathUtil.Clamp(BatteryFraction, 0f, 1f);
        var level = 1f - LowBatteryDimming * (float)Math.Pow(1f - fraction, 1.5f);

        if (FlickerTime <= 0f || BatteryRemaining > FlickerTime)
        {
            if (ExtraFlicker > 0f) return level * Flicker(ExtraFlicker, dt);
            burstTimer = 0f;
            return level;
        }

        // 0 when flickering starts, 1 when the battery dies.
        level *= Flicker(1f - BatteryRemaining / FlickerTime, dt);

        // Final fade in the last second.
        if (BatteryRemaining < 1f) level *= BatteryRemaining;
        return level;
    }

    /// <summary>
    /// Brightness multiplier of a dying light: a faint constant unsteadiness plus flicker bursts that come more often
    /// and go deeper as <paramref name="t"/> goes from 0 to 1.
    /// </summary>
    private float Flicker(float t, float dt)
    {
        var wobble = 0.5f + 0.25f * (float)(Math.Sin(time * 23.0) + Math.Sin(time * 37.7 + 1.3));
        var level = 1f - 0.12f * t * wobble;

        if (burstTimer > 0f)
        {
            burstTimer -= dt;
            burstStepTimer -= dt;
            if (burstStepTimer <= 0f)
            {
                burstStepTimer = 0.025f + (float)random.NextDouble() * 0.06f;
                var dip = random.NextDouble() < 0.25 + 0.5 * t;
                burstLevel = dip ? (float)random.NextDouble() * 0.15f : 0.3f + (float)random.NextDouble() * 0.6f;
            }
            if (burstTimer <= 0f) burstLevel = 1f;
        }
        else
        {
            var burstsPerSecond = MathUtil.Lerp(0.25f, 3f, t * t);
            if (random.NextDouble() < burstsPerSecond * dt)
            {
                burstTimer = MathUtil.Lerp(0.08f, 0.6f, t) * (0.5f + (float)random.NextDouble());
                burstStepTimer = 0f;
            }
            burstLevel = 1f;
        }
        flickerCrackle = 1f - burstLevel;
        flickerUnsteadiness = t;
        return level * burstLevel;
    }

    // ---------------- Flashlight model ----------------

    private Entity BuildFlashlightModel()
    {
        var anodized = MakeMaterial(new Color4(0.025f, 0.025f, 0.028f, 1f), metalness: 0.6f, gloss: 0.35f);
        var rubber = MakeMaterial(new Color4(0.012f, 0.012f, 0.012f, 1f), metalness: 0f, gloss: 0.25f);
        var chrome = MakeMaterial(new Color4(0.6f, 0.6f, 0.62f, 1f), metalness: 1f, gloss: 0.5f);
        lensMaterial = MakeMaterial(new Color4(0.04f, 0.04f, 0.04f, 1f), metalness: 0f, gloss: 0.95f,
            emissive: new Color4(1f, 0.9f, 0.75f, 1f));

        var root = new Entity("Flashlight");
        // Cylinders are built along Y and turned to lie along -Z (the aim direction); z values are centers.
        root.AddChild(MakeCylinder("Tail Cap", 0.0165f, 0.014f, 0.074f, rubber));
        root.AddChild(MakeCylinder("Body", 0.0150f, 0.120f, 0.007f, anodized));
        for (var i = 0; i < 4; i++)
            root.AddChild(MakeTorus($"Grip Ring {i}", 0.0151f, 0.0011f, 0.045f - i * 0.012f, anodized));
        root.AddChild(MakeCylinder("Neck", 0.0185f, 0.016f, -0.060f, anodized));
        root.AddChild(MakeCylinder("Head", 0.0230f, 0.042f, -0.089f, anodized));
        root.AddChild(MakeTorus("Bezel", 0.0225f, 0.0028f, -0.110f, chrome));
        root.AddChild(MakeCylinder("Lens", 0.0205f, 0.002f, LensZ + 0.001f, lensMaterial));

        var button = MakeCylinder("Switch", 0.0045f, 0.008f, 0f, rubber);
        button.Transform.Rotation = Quaternion.Identity; // stands up out of the body
        button.Transform.Position = new Vector3(0f, 0.0155f, -0.035f);
        root.AddChild(button);

        return root;
    }

    private Material MakeMaterial(Color4 color, float metalness, float gloss, Color4? emissive = null)
    {
        var descriptor = new MaterialDescriptor
        {
            Attributes =
            {
                Diffuse = new MaterialDiffuseMapFeature(new ComputeColor(color)),
                DiffuseModel = new MaterialDiffuseLambertModelFeature(),
                Specular = new MaterialMetalnessMapFeature(new ComputeFloat(metalness)),
                SpecularModel = new MaterialSpecularMicrofacetModelFeature(),
                MicroSurface = new MaterialGlossinessMapFeature(new ComputeFloat(gloss)),
            }
        };
        if (emissive.HasValue)
            descriptor.Attributes.Emissive = new MaterialEmissiveMapFeature(new ComputeColor(emissive.Value)) { Intensity = new ComputeFloat(LensGlow) };
        return Material.New(GraphicsDevice, descriptor);
    }

    private Entity MakeCylinder(string name, float radius, float length, float z, Material material)
    {
        return MakePart(name, new CylinderProceduralModel { Radius = radius, Height = length, Tessellation = 32 }, z, material);
    }

    private Entity MakeTorus(string name, float radius, float thickness, float z, Material material)
    {
        return MakePart(name, new TorusProceduralModel { Radius = radius, Thickness = thickness, Tessellation = 32 }, z, material);
    }

    private Entity MakePart(string name, PrimitiveProceduralModelBase shape, float z, Material material)
    {
        shape.MaterialInstance.Material = material;
        var model = new Model();
        new ProceduralModelDescriptor(shape).GenerateModel(Services, model);

        var entity = new Entity(name);
        entity.Transform.Position = new Vector3(0f, 0f, z);
        entity.Transform.Rotation = Quaternion.RotationX(-MathUtil.PiOverTwo); // Y axis -> -Z axis
        // The flashlight must never shadow its own beam or the view.
        entity.Add(new ModelComponent(model) { IsShadowCaster = false });
        return entity;
    }
}
