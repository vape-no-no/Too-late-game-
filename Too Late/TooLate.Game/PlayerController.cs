using System;
using System.Collections.Generic;
using Stride.Animations;
using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Engine.Design;
using Stride.Input;
using Stride.Physics;
using Stride.Rendering;

namespace TooLate;

/// <summary>
/// First-person player. Put this on the Camera entity.
///  - Capsule character body with collisions (created at runtime).
///  - Mannequin legs (only the "lower" meshes) with Idle/Walk/Run/Jump animations, visible when looking down.
///  - First-person arms (mannequinHandModel). Gun_Idle/Gun_Run drive the left fingers and the chest bob; the arm
///    bones are posed procedurally (two-bone IK): the right hand holds the flashlight palm-up in the lower right of
///    the screen (fingers curled around the barrel from below, thumb along its side) and the left hand rests lower left. The <see cref="Flashlight"/> script follows
///    <see cref="RightHandAnchor"/>.
///  - <see cref="Die"/>: procedural collapse to the floor.
/// Controls: WASD move, mouse look, Shift run, Space jump, Esc release mouse, click to recapture.
/// </summary>
/// <remarks>
/// Both mannequin FBX files face +Z, Stride's forward is -Z, so the models are always turned 180 degrees around Y
/// (verified at runtime: with that turn the CATRigL* bones are on the camera's left).
/// "Camera space" below: +X right, +Y up, -Z forward, origin at the eyes.
/// </remarks>
public class PlayerController : SyncScript
{
    // ---------------- Movement ----------------
    public float WalkSpeed { get; set; } = 2.0f;
    public float RunSpeed { get; set; } = 4.5f;
    public float JumpSpeed { get; set; } = 4.5f;
    public float MouseSensitivity { get; set; } = 0.003f;
    public float EyeHeight { get; set; } = 1.7f;
    /// <summary>Moves the camera forward/back from the body's center (meters).</summary>
    public float CameraForwardOffset { get; set; } = 0f;
    /// <summary>Spawn point; defaults to the middle of the room.</summary>
    public Vector3 SpawnPosition { get; set; } = new Vector3(100f, 0.1f, 0f);

    // ---------------- Models (assigned in the scene so they get built into the game) ----------------
    public Model BodyModel { get; set; }
    public Model ArmsModel { get; set; }
    public AnimationClip IdleAnimation { get; set; }
    public AnimationClip WalkAnimation { get; set; }
    public AnimationClip RunAnimation { get; set; }
    public AnimationClip JumpStartAnimation { get; set; }
    public AnimationClip JumpLoopAnimation { get; set; }
    public AnimationClip JumpEndAnimation { get; set; }
    public AnimationClip ArmsIdleAnimation { get; set; }
    public AnimationClip ArmsRunAnimation { get; set; }

    // ---------------- Tuning ----------------
    public float BodyScale { get; set; } = 1f;
    /// <summary>How far the legs stand behind the eyes (meters), so looking down shows the legs and feet instead of the hips.</summary>
    public float BodyBackOffset { get; set; } = 0.45f;
    /// <summary>Offset of the arms rig (shoulders) from the camera, camera space. The hands are placed by the hand targets.</summary>
    public Vector3 ArmsOffset { get; set; } = new Vector3(0f, -0.06f, 0.04f);
    /// <summary>Where the flashlight barrel rests in the right hand (the hand anchor), camera space (meters).</summary>
    public Vector3 RightHandPosition { get; set; } = new Vector3(0.17f, -0.21f, -0.37f);
    /// <summary>Left wrist target, camera space (meters).</summary>
    public Vector3 LeftHandPosition { get; set; } = new Vector3(-0.23f, -0.25f, -0.35f);
    /// <summary>Bone of the arms rig that <see cref="RightHandAnchor"/> follows.</summary>
    public string RightHandBoneName { get; set; } = "CATRigRArmPalm";
    /// <summary>Vertical field of view in degrees.</summary>
    public float FieldOfView { get; set; } = 70f;
    /// <summary>Walk animation plays at normal speed when moving this fast (m/s).</summary>
    public float WalkAnimationReferenceSpeed { get; set; } = 1.4f;
    /// <summary>Run animation plays at normal speed when moving this fast (m/s).</summary>
    public float RunAnimationReferenceSpeed { get; set; } = 4.0f;
    /// <summary>Strength of the procedural arm bob while walking/running (1 = default).</summary>
    public float ArmsBobAmount { get; set; } = 1f;

    /// <summary>
    /// Where the flashlight barrel rests in the right hand: a point on the barrel axis just above the palm.
    /// A direct child of the first-person arms entity whose world transform follows the right palm bone
    /// (<see cref="RightHandBoneName"/>) with a local offset: its local -Z axis runs along the barrel towards the
    /// lens, aimed at the point the player looks at (Flashlight.AimDistance ahead), +Y points away from the palm.
    /// Null when there is no arms model.
    /// </summary>
    [DataMemberIgnore]
    public Entity RightHandAnchor => palmLink;
    /// <summary>World position of the camera (eyes), updated every frame.</summary>
    [DataMemberIgnore]
    public Vector3 EyePosition { get; private set; }
    /// <summary>Camera rotation (yaw + pitch, plus roll while dying), updated every frame.</summary>
    [DataMemberIgnore]
    public Quaternion ViewRotation { get; private set; } = Quaternion.Identity;

    /// <summary>When false the player ignores move, look and jump input (used by the win/lose screens).</summary>
    [DataMemberIgnore]
    public bool InputEnabled { get; set; } = true;

    /// <summary>
    /// True while the mouse is captured for looking around: hidden, locked and confined to the game window.
    /// Owned by <see cref="GameManager"/> (menus, pause and end screens release it; starting/resuming a round captures it).
    /// </summary>
    [DataMemberIgnore]
    public bool MouseCaptured
    {
        get => mouseCaptured;
        set => SetMouseCapture(value);
    }

    /// <summary>True after <see cref="Die"/> until <see cref="Respawn"/>.</summary>
    [DataMemberIgnore]
    public bool IsDead { get; private set; }
    /// <summary>True once the death fall has settled on the floor.</summary>
    [DataMemberIgnore]
    public bool IsDeathAnimationDone { get; private set; }
    /// <summary>
    /// True from the moment the right hand lets go of the flashlight during the death fall (shortly after
    /// <see cref="Die"/>, as the heart gives out) until <see cref="Respawn"/>. While true the flashlight no longer
    /// follows <see cref="RightHandAnchor"/> (the anchor stays valid).
    /// </summary>
    [DataMemberIgnore]
    public bool HandReleased { get; private set; }

    // ---------------- State ----------------
    private static readonly Quaternion ModelTurn = Quaternion.RotationY(MathUtil.Pi);

    private Entity body;
    private CharacterComponent character;

    private float yaw;
    private float pitch;
    private bool mouseCaptured;
    private bool windowWasActive = true;
    private int ignoreMouseFrames;

    private Vector3 lastBodyPosition;
    private float measuredSpeed;
    private float speedWindowTime;
    private float lastDt = 1f / 60f;

    // Body (legs)
    private Entity bodyModelEntity;
    private ModelComponent bodyModelComponent;
    private readonly Layer[] bodyLayers = new Layer[6];
    private const int BIdle = 0, BWalk = 1, BRun = 2, BJumpStart = 3, BJumpLoop = 4, BJumpEnd = 5;
    private enum JumpPhase { None, Start, Air, Land }
    private JumpPhase jumpPhase;
    private float jumpPhaseTime;
    private float airTime;
    private float legsYaw;
    private int bodyHub = -1;
    private Vector3 bodyHubRest;
    private bool bodyHubRestKnown;

    // Arms
    private Entity armsEntity;
    private ModelComponent armsModelComponent;
    private readonly Layer[] armsLayers = new Layer[2];
    private Entity palmLink;
    private ArmChain rightArm, leftArm;
    private int armsHub = -1;
    private Vector3 armsHubSmoothed;
    private bool armsHubSmoothedKnown;
    private Matrix[] armsModelSpace;
    private int[][] rightFingers;      // digits 2..5 (index..pinky), joints 1..3
    private float[][] rightFingerCurl; // palm-space curl angle of each finger bone (radians, negative = towards the palm)
    private int[] rightThumb;          // joints 1..3
    private Flashlight flashlightScript;
    private Vector3 armsBob;
    private float bobPhase;
    private float bobWeight;
    private Vector2 sway;
    private float breathTime;

    // Death
    private float deathTime;
    private int deathSeed;
    private float deathSide = 1f;              // +1 falls to the right, -1 to the left
    private float deathStartPitch;
    private Vector3 deathStartPosition;
    private Vector3 deathFallDirection;        // horizontal direction the body topples towards
    private float deathForwardness;            // 0 = straight to the side, 1 = straight forward
    private float deathFallAngle;              // torso angle from vertical when the head reaches the floor
    private float deathYawTurn;                // head turn when lying (positive = left), towards the dropped flashlight
    private float deathLyingRadius;            // hips -> eyes distance when lying
    private float toppleAngle, toppleSpeed, toppleClock; // pendulum state (nominal angle)
    private float deathProgress;               // 0 kneeling .. 1 head on the floor
    private float deathImpactTime = -1f;       // deathTime when the head hit the floor, -1 before
    private float swayPhase1, swayPhase2, swayPhase3, swayPhase4;
    private readonly List<HitResult> deathHits = new();

    // Hand targets and palm directions (camera space), driven by UpdateArms (the death fall moves them).
    private Vector3 rightHandTarget, leftHandTarget;
    private Vector3 leftFingers, leftBack, rightLimpFingers, rightLimpBack;
    private float rightLimp;   // 0 = palm aimed with the flashlight grip, 1 = limp palm (rightLimpFingers/-Back)
    private float gripOpen;    // 0 = fingers curled around the flashlight, 1 = relaxed

    private struct Layer
    {
        public PlayingAnimation Playing;
        public float Target;
    }

    private sealed class ArmChain
    {
        public int Collar, Upper, Fore, Palm;
        public float Side;   // +1 right, -1 left (camera space)
    }

    // =====================================================================
    public override void Start()
    {
        var camera = Entity.Get<CameraComponent>();
        if (camera != null)
        {
            camera.VerticalFieldOfView = FieldOfView;
            camera.NearClipPlane = 0.05f; // hands are ~0.3 m away; keep them clear of the near plane
        }

        BuildCharacter();
        BuildBody();
        BuildArms();
        flashlightScript = Entity.Get<Flashlight>();

        yaw = 0f;
        pitch = 0f;
        lastBodyPosition = body.Transform.Position;
    }

    private void BuildCharacter()
    {
        const float radius = 0.35f;
        const float length = 1.15f; // cylinder part; total height = length + 2 * radius = 1.85 m (same as the mannequin)

        character = new CharacterComponent
        {
            FallSpeed = 20f,
            CollisionGroup = CollisionFilterGroups.CharacterFilter, // lets the dropped flashlight ignore the capsule
            JumpSpeed = JumpSpeed,
            Gravity = new Vector3(0f, -12f, 0f),
        };
        character.ColliderShapes.Add(new CapsuleColliderShapeDesc
        {
            Length = length,
            Radius = radius,
            LocalOffset = new Vector3(0f, length / 2f + radius, 0f), // feet at entity origin
        });

        body = new Entity("Player Body") { Transform = { Position = SpawnPosition } };
        body.Add(character);
        Entity.Scene.Entities.Add(body);
    }

    private void BuildBody()
    {
        if (BodyModel == null)
        {
            Log.Warning("PlayerController: BodyModel is not set, no body will be shown.");
            return;
        }

        // First person: only the legs are drawn. The mannequin's meshes are attached to the nodes
        // "upper", "lower", "arm" and "hand" (meshes lower_1..lower_5 are the legs and hips).
        // A new Model is built so the shared asset is not modified.
        var nodes = BodyModel.Skeleton?.Nodes;
        var legs = new Model { Skeleton = BodyModel.Skeleton };
        foreach (var material in BodyModel.Materials) legs.Materials.Add(material);
        foreach (var mesh in BodyModel.Meshes)
        {
            var nodeName = nodes != null && mesh.NodeIndex >= 0 && mesh.NodeIndex < nodes.Length ? nodes[mesh.NodeIndex].Name : mesh.Name;
            if (nodeName == "lower") legs.Meshes.Add(mesh);
        }
        if (legs.Meshes.Count == 0)
        {
            Log.Warning("PlayerController: the body model has no meshes on the node \"lower\", no legs will be shown.");
            return;
        }
        legs.BoundingBox = BodyModel.BoundingBox;
        legs.BoundingSphere = BodyModel.BoundingSphere;

        bodyModelEntity = new Entity("Player Body Model");
        bodyModelEntity.Transform.Scale = new Vector3(BodyScale);
        bodyModelComponent = new ModelComponent(legs) { IsShadowCaster = false }; // would shadow the floor in the flashlight beam
        bodyModelEntity.Add(bodyModelComponent);

        var anim = new AnimationComponent();
        bodyModelEntity.Add(anim);
        bodyLayers[BIdle].Playing = AddLayer(anim, IdleAnimation, AnimationRepeatMode.LoopInfinite, 1f);
        bodyLayers[BWalk].Playing = AddLayer(anim, WalkAnimation, AnimationRepeatMode.LoopInfinite, 0f);
        bodyLayers[BRun].Playing = AddLayer(anim, RunAnimation, AnimationRepeatMode.LoopInfinite, 0f);
        bodyLayers[BJumpStart].Playing = AddLayer(anim, JumpStartAnimation, AnimationRepeatMode.PlayOnceHold, 0f);
        bodyLayers[BJumpLoop].Playing = AddLayer(anim, JumpLoopAnimation, AnimationRepeatMode.LoopInfinite, 0f);
        bodyLayers[BJumpEnd].Playing = AddLayer(anim, JumpEndAnimation, AnimationRepeatMode.PlayOnceHold, 0f);
        bodyLayers[BIdle].Target = 1f;

        bodyHub = FindNode(BodyModel.Skeleton, "CATRigHub001");
        bodyModelEntity.Add(new PoseOverrideComponent { Apply = ApplyBodyPose });

        Entity.Scene.Entities.Add(bodyModelEntity);
    }

    private void BuildArms()
    {
        if (ArmsModel == null)
        {
            Log.Warning("PlayerController: ArmsModel is not set, no first-person arms will be shown.");
            return;
        }

        var skeleton = ArmsModel.Skeleton;
        rightArm = FindArm(skeleton, "R", 1f);
        leftArm = FindArm(skeleton, "L", -1f);
        armsHub = FindNode(skeleton, "CATRigHub002");
        if (rightArm == null || leftArm == null || armsHub < 0)
        {
            Log.Warning("PlayerController: the arms model does not have the expected CATRig bones, no first-person arms will be shown.");
            return;
        }
        BuildGrip(skeleton);
        armsModelSpace = new Matrix[skeleton.Nodes.Length];

        // The meshes' bounding boxes are for the bind pose around the model origin (the eyes); the posed hands
        // reach further forward, so widen them to keep the arms from being culled.
        foreach (var mesh in ArmsModel.Meshes)
        {
            mesh.BoundingBox = new BoundingBox(new Vector3(-0.8f, -1f, -0.4f), new Vector3(0.8f, 0.3f, 1f));
            mesh.BoundingSphere = BoundingSphere.FromBox(mesh.BoundingBox);
        }

        armsEntity = new Entity("First Person Arms");
        armsModelComponent = new ModelComponent(ArmsModel) { IsShadowCaster = false };
        armsEntity.Add(armsModelComponent);

        var anim = new AnimationComponent();
        armsEntity.Add(anim);
        armsLayers[0].Playing = AddLayer(anim, ArmsIdleAnimation, AnimationRepeatMode.LoopInfinite, 1f);
        armsLayers[1].Playing = AddLayer(anim, ArmsRunAnimation, AnimationRepeatMode.LoopInfinite, 0f);
        armsLayers[0].Target = 1f;

        // Follows the right palm bone; its local transform puts it on the flashlight's barrel axis above the palm,
        // -Z along the barrel towards the lens, +Y away from the palm.
        palmLink = new Entity("Right Hand Anchor");
        palmLink.Add(new ModelNodeLinkComponent { Target = armsModelComponent, NodeName = RightHandBoneName });
        palmLink.Transform.Position = GripPoint;
        palmLink.Transform.Rotation = Quaternion.RotationMatrix(Axes(Vector3.Cross(-Vector3.UnitY, -GripDirection), -Vector3.UnitY, -GripDirection));
        armsEntity.AddChild(palmLink);

        armsEntity.Add(new PoseOverrideComponent { Apply = ApplyArmsPose });
        Entity.Scene.Entities.Add(armsEntity);
    }

    // =====================================================================
    public override void Update()
    {
        var dt = (float)Game.UpdateTime.Elapsed.TotalSeconds;
        if (dt <= 0f) dt = 1f / 60f;
        lastDt = dt;

        UpdateMouseCapture();

        var lookDelta = Vector2.Zero;
        if (mouseCaptured && InputEnabled && !IsDead && Game.IsActive)
        {
            if (ignoreMouseFrames > 0)
            {
                ignoreMouseFrames--;
            }
            else
            {
                var delta = Input.AbsoluteMouseDelta; // pixels (MouseDelta is a 0..1 fraction of the window)
                lookDelta = new Vector2(-delta.X * MouseSensitivity, -delta.Y * MouseSensitivity);
                yaw += lookDelta.X;
                pitch = MathUtil.Clamp(pitch + lookDelta.Y, -1.45f, 1.45f);
            }
        }

        var yawRotation = Quaternion.RotationY(yaw);

        // Movement relative to where we face (flat on the ground)
        var move = Vector3.Zero;
        var canMove = InputEnabled && !IsDead;
        if (canMove)
        {
            if (Input.IsKeyDown(Keys.W)) move.Z -= 1f;
            if (Input.IsKeyDown(Keys.S)) move.Z += 1f;
            if (Input.IsKeyDown(Keys.A)) move.X -= 1f;
            if (Input.IsKeyDown(Keys.D)) move.X += 1f;
        }
        if (move.LengthSquared() > 0f) move.Normalize();

        var running = canMove && (Input.IsKeyDown(Keys.LeftShift) || Input.IsKeyDown(Keys.RightShift));
        var speed = running ? RunSpeed : WalkSpeed;
        character.SetVelocity(Vector3.Transform(move, yawRotation) * speed);
        character.Orientation = yawRotation;

        var grounded = character.IsGrounded;
        var jumped = false;
        if (canMove && grounded && Input.IsKeyPressed(Keys.Space))
        {
            character.Jump();
            jumped = true;
        }

        // Real horizontal speed (walking into a wall stops the feet)
        // Measured over >= 0.1 s windows: physics runs at a fixed rate, so per-frame steps are uneven.
        var bodyPosition = body.Transform.Position;
        speedWindowTime += dt;
        if (speedWindowTime >= 0.1f)
        {
            var step = bodyPosition - lastBodyPosition;
            step.Y = 0f;
            var sample = Math.Min(step.Length() / speedWindowTime, RunSpeed * 1.5f);
            measuredSpeed = MathUtil.Lerp(measuredSpeed, sample, 0.6f);
            lastBodyPosition = bodyPosition;
            speedWindowTime = 0f;
        }
        var horizontalSpeed = measuredSpeed < 0.05f ? 0f : measuredSpeed;

        // Camera sits at the eyes of the body
        Vector3 cameraPosition;
        Quaternion viewRotation;
        if (IsDead)
        {
            UpdateDeath(dt, out cameraPosition, out viewRotation);
        }
        else
        {
            cameraPosition = bodyPosition
                             + new Vector3(0f, EyeHeight, 0f)
                             + Vector3.Transform(new Vector3(0f, 0f, -CameraForwardOffset), yawRotation);
            viewRotation = Quaternion.RotationYawPitchRoll(yaw, pitch, 0f);
        }
        Entity.Transform.Position = cameraPosition;
        Entity.Transform.Rotation = viewRotation;
        EyePosition = cameraPosition;
        ViewRotation = viewRotation;

        UpdateBody(yawRotation, move, grounded, jumped, horizontalSpeed, dt);
        UpdateArms(cameraPosition, viewRotation, grounded, horizontalSpeed, lookDelta, dt);
    }

    /// <summary>Puts the player back at <see cref="SpawnPosition"/>, standing still and looking forward (also ends the death state).</summary>
    public void Respawn()
    {
        IsDead = false;
        IsDeathAnimationDone = false;
        HandReleased = false;
        deathTime = 0f;
        deathProgress = 0f;
        deathImpactTime = -1f;
        character.Teleport(SpawnPosition);
        character.SetVelocity(Vector3.Zero);
        body.Transform.Position = SpawnPosition;
        lastBodyPosition = SpawnPosition;
        measuredSpeed = 0f;
        speedWindowTime = 0f;
        yaw = 0f;
        pitch = 0f;
        jumpPhase = JumpPhase.None;
        airTime = 0f;
        legsYaw = 0f;
        sway = Vector2.Zero;
        bobWeight = 0f;
        ignoreMouseFrames = 2;
        if (bodyModelComponent != null) bodyModelComponent.Enabled = true;

        EyePosition = SpawnPosition + new Vector3(0f, EyeHeight, 0f);
        ViewRotation = Quaternion.Identity;
        Entity.Transform.Position = EyePosition;
        Entity.Transform.Rotation = ViewRotation;
    }

    /// <summary>
    /// The heart gives out: a flinch, a few unsteady seconds, the knees buckle onto the floor, the body sways on its
    /// knees and topples over (sideways or diagonally forward, where there is room) until the head hits the floor.
    /// <see cref="IsDeathAnimationDone"/> after about 4.3 s. Disables input; <see cref="Respawn"/> restores everything.
    /// </summary>
    public void Die()
    {
        if (IsDead) return;
        IsDead = true;
        IsDeathAnimationDone = false;
        HandReleased = false;
        InputEnabled = false;
        deathTime = 0f;
        deathSeed = Environment.TickCount;
        deathStartPitch = pitch;
        deathStartPosition = body.Transform.Position;
        deathProgress = 0f;
        deathImpactTime = -1f;
        toppleAngle = ToppleLeanAngle;
        toppleSpeed = 2f * ToppleLeanAngle / (DeathToppleStart - DeathLeanStart); // where the lean leaves off
        toppleClock = 0f;
        swayPhase1 = MathUtil.TwoPi * Hash01(deathSeed, 1);
        swayPhase2 = MathUtil.TwoPi * Hash01(deathSeed, 2);
        swayPhase3 = MathUtil.TwoPi * Hash01(deathSeed, 3);
        swayPhase4 = MathUtil.TwoPi * Hash01(deathSeed, 4);
        PlanFall();
    }

    // =====================================================================
    // Death
    // =====================================================================
    // Timeline (seconds after Die)
    /// <summary>Seconds after <see cref="Die"/> when the right hand lets go of the flashlight (<see cref="HandReleased"/>).</summary>
    private const float DeathReleaseTime = 0.5f;
    private const float DeathBuckleStart = 1.45f;  // the knees give out
    private const float DeathKneelTime = 1.87f;    // the knees hit the floor
    private const float DeathLeanStart = 2.3f;     // the torso starts to lean over
    private const float DeathToppleStart = 2.8f;   // past the balance point: free topple about the hips
    private const float DeathSettleTime = 0.85f;   // from the head hitting the floor to IsDeathAnimationDone

    // Body geometry (meters above the floor)
    private const float KneelEyeHeight = 1.08f;
    private const float KneelHipsHeight = 0.35f;   // sitting back on the heels
    private const float LyingHipsHeight = 0.15f;
    private const float DeadEyeHeight = 0.2f;
    private const float KneelForward = 0.1f;       // the head moves forward as the knees go down
    private const float SagDepth = 0.12f;          // the knees soften while still standing
    private const float SlumpDepth = 0.05f;        // the back rounds on the knees
    private const float MaxFallReach = 0.72f;      // hips -> eyes, horizontally, lying stretched out
    private const float HeadClearance = 0.15f;     // free space planned around the eyes
    private const float KneeCompressionTime = 0.05f;

    // Topple: an inverted pendulum about the hips, angle'' = ToppleGravity * sin(angle), on a nominal angle that is
    // mapped onto the planned fall (ToppleEndAngle = head on the floor).
    private const float ToppleLeanAngle = 0.15f;
    private const float ToppleEndAngle = 1.5f;
    private const float ToppleGravity = 12f;       // 1/s^2: 3g/2L for torso and head, a little less for the limp resistance
    private const float ToppleStep = 1f / 480f;

    // View when lying
    private const float DeadRoll = 80f * MathUtil.Pi / 180f;
    private const float DeadPitch = -0.06f;
    /// <summary>Where the dropped flashlight comes to rest, ahead of the standing position (meters); the eyes end up looking towards it.</summary>
    private const float DroppedFlashlightDistance = 0.6f;

    /// <summary>
    /// Fall directions tried, in radians from straight sideways towards forward (negative = diagonally backwards),
    /// with their preference added to the score.
    /// </summary>
    private static readonly float[] FallAngles = { 0.25f, -0.45f, 0.6f, 0.95f };
    private static readonly float[] FallPreference = { 0.05f, 0.03f, 0f, -0.05f };
    /// <summary>How far the head may land from the hips (meters), tried from stretched out to curled up.</summary>
    private static readonly float[] FallReaches = { MaxFallReach, 0.58f, 0.45f, 0.33f };

    // Hands while dying (camera space)
    private static readonly Vector3 LeftClutch = new Vector3(-0.06f, -0.3f, -0.24f);   // on the chest
    private static readonly Vector3 RightHang = new Vector3(0.22f, -0.5f, -0.15f);
    private static readonly Vector3 LeftHang = new Vector3(-0.24f, -0.5f, -0.15f);
    private static readonly Vector3 RightShoulder = new Vector3(0.17f, -0.2f, 0f);
    private static readonly Vector3 LeftShoulder = new Vector3(-0.17f, -0.2f, 0f);
    private static readonly Vector3 LeftFingersRest = new Vector3(0.35f, -0.1f, -0.93f);
    private static readonly Vector3 LeftBackRest = new Vector3(-0.2f, 0.95f, 0.1f);    // back of the hand: up

    /// <summary>
    /// Picks where the body falls: to the left or right, sideways, diagonally forward or diagonally backwards, as far
    /// as walls and furniture allow (raycasts along the path of the head and along the floor), preferring a sideways
    /// fall with plenty of room and a free view ahead. The head turns so the eyes end up looking along the floor
    /// towards the dropped flashlight, roughly in the original forward direction. With no room at all the body curls
    /// up on the spot.
    /// </summary>
    private void PlanFall()
    {
        var yawRotation = Quaternion.RotationY(yaw);
        var right = Vector3.Transform(Vector3.UnitX, yawRotation);
        var forward = Vector3.Transform(-Vector3.UnitZ, yawRotation);
        var pivot = deathStartPosition + forward * KneelForward;
        var simulation = this.GetSimulation();
        var bestScore = float.MinValue;
        var bestReach = 0f;
        for (var s = 0; s < 2; s++)
        {
            var side = s == 0 ? 1f : -1f;
            for (var a = 0; a < FallAngles.Length; a++)
            {
                var angle = FallAngles[a];
                var direction = right * (side * (float)Math.Cos(angle)) + forward * (float)Math.Sin(angle);
                var reach = simulation == null ? MaxFallReach : 0.25f;
                if (simulation != null)
                {
                    foreach (var candidate in FallReaches)
                    {
                        if (!FallPathClear(simulation, pivot, direction, candidate)) continue;
                        reach = candidate;
                        break;
                    }
                }

                // Turn the head towards the flashlight (positive yaw = left), most of the way.
                var toFlashlight = deathStartPosition + forward * DroppedFlashlightDistance - (pivot + direction * reach);
                var turn = 0.7f * (float)Math.Atan2(-Vector3.Dot(toFlashlight, right), Vector3.Dot(toFlashlight, forward));
                var score = reach + FallPreference[a] + 0.06f * Hash01(deathSeed, 10 + s * FallAngles.Length + a);
                if (simulation != null)
                {
                    // Lying with the face against something hides everything.
                    var eyes = pivot + direction * reach + new Vector3(0f, DeadEyeHeight, 0f);
                    var gaze = Vector3.Transform(-Vector3.UnitZ, Quaternion.RotationY(yaw + turn));
                    if (StaticHit(simulation, eyes, eyes + gaze * 0.45f, out _)) score -= 0.25f;
                }
                if (score <= bestScore) continue;
                bestScore = score;
                bestReach = reach;
                deathSide = side;
                deathForwardness = (float)Math.Sin(angle);
                deathFallDirection = direction;
                deathYawTurn = turn;
            }
        }
        deathFallAngle = (float)Math.Atan2(bestReach, DeadEyeHeight - LyingHipsHeight);
        deathLyingRadius = new Vector2(bestReach, DeadEyeHeight - LyingHipsHeight).Length();
    }

    /// <summary>True when the head can fall from kneeling to <paramref name="reach"/> meters from the hips without hitting anything.</summary>
    private bool FallPathClear(Simulation simulation, Vector3 pivot, Vector3 direction, float reach)
    {
        var up = Vector3.UnitY;
        var fallAngle = (float)Math.Atan2(reach, DeadEyeHeight - LyingHipsHeight);
        var lyingRadius = new Vector2(reach, DeadEyeHeight - LyingHipsHeight).Length();
        const float kneelRadius = KneelEyeHeight - KneelHipsHeight - SlumpDepth;
        var previous = pivot + up * (KneelEyeHeight - SlumpDepth);
        for (var i = 1; i <= 6; i++)
        {
            var q = i / 6f;
            var angle = q * fallAngle;
            var radius = MathUtil.Lerp(kneelRadius, lyingRadius, q) + HeadClearance;
            var point = pivot + up * MathUtil.Lerp(KneelHipsHeight, LyingHipsHeight, q)
                        + (up * (float)Math.Cos(angle) + direction * (float)Math.Sin(angle)) * radius;
            if (StaticHit(simulation, previous, point, out _)) return false;
            previous = point;
        }
        // The torso and head lie on the floor (nothing low in the way, like a pallet), and nothing sits under the face.
        return !StaticHit(simulation, pivot + up * 0.3f, pivot + up * 0.25f + direction * reach, out _)
               && !StaticHit(simulation, pivot + up * 0.06f, pivot + up * 0.06f + direction * (reach + HeadClearance), out _)
               && !StaticHit(simulation, previous, new Vector3(previous.X, pivot.Y + 0.05f, previous.Z), out _);
    }

    /// <summary>Nearest hit of static scenery (walls, furniture) between two points, as a fraction of the way.</summary>
    private bool StaticHit(Simulation simulation, Vector3 from, Vector3 to, out float fraction)
    {
        deathHits.Clear();
        simulation.RaycastPenetrating(from, to, deathHits);
        fraction = 1f;
        foreach (var hit in deathHits)
            if (hit.Succeeded && hit.Collider is StaticColliderComponent) fraction = Math.Min(fraction, hit.HitFraction);
        return fraction < 1f;
    }

    /// <summary>
    /// Camera while dying. Beats: flinch (0-0.4 s), unsteady sway with sagging knees (to 1.45 s), knees buckle and
    /// hit the floor (1.87 s), swaying on the knees with the head hanging, leaning over (from 2.3 s), toppling about
    /// the hips (from 2.8 s, ~0.65 s) until the head hits the floor, then a heavy jolt, shake and slow breathing.
    /// </summary>
    private void UpdateDeath(float dt, out Vector3 cameraPosition, out Quaternion viewRotation)
    {
        deathTime += dt;
        var t = deathTime;
        if (t >= DeathReleaseTime) HandReleased = true;

        // Lean (ease-in), then the pendulum, integrated at a fixed step
        float nominal;
        if (t < DeathToppleStart)
        {
            var u = MathUtil.Clamp((t - DeathLeanStart) / (DeathToppleStart - DeathLeanStart), 0f, 1f);
            nominal = ToppleLeanAngle * u * u;
        }
        else
        {
            while (deathImpactTime < 0f && toppleClock < t - DeathToppleStart)
            {
                toppleSpeed += ToppleGravity * (float)Math.Sin(toppleAngle) * ToppleStep;
                toppleAngle += toppleSpeed * ToppleStep;
                toppleClock += ToppleStep;
                if (toppleAngle < ToppleEndAngle) continue;
                toppleAngle = ToppleEndAngle;
                deathImpactTime = DeathToppleStart + toppleClock;
            }
            nominal = toppleAngle;
        }
        var q = nominal / ToppleEndAngle;
        deathProgress = q;
        var angle = q * deathFallAngle;
        var s = deathImpactTime >= 0f ? t - deathImpactTime : -1f; // since the head hit the floor
        if (s >= DeathSettleTime) IsDeathAnimationDone = true;

        // Unsteady: fades in after the flinch, out as the body goes over
        var wobble = Ramp(t, 0.25f, 0.8f) * (1f - Ramp(t, DeathLeanStart, DeathToppleStart - DeathLeanStart + 0.2f));
        var breath = s >= 0f ? Wave(0.24f, s, 0f) * Ramp(s, 0.3f, 1.2f) : 0f;

        // Height: flinch dip and sagging knees, then an accelerating drop onto the knees (the knees and hips absorb
        // the landing), then the torso swings down about the hips.
        float height, radius = 0f;
        if (t < DeathKneelTime)
        {
            var u = MathUtil.Clamp((t - DeathBuckleStart) / (DeathKneelTime - DeathBuckleStart), 0f, 1f);
            height = EyeHeight - 0.05f * Pulse(t, 0.07f) - SagDepth * Ramp(t, 0.2f, DeathBuckleStart - 0.2f)
                     - (EyeHeight - SagDepth - KneelEyeHeight) * u * u;
        }
        else
        {
            var kneelSpeed = 2f * (EyeHeight - SagDepth - KneelEyeHeight) / (DeathKneelTime - DeathBuckleStart);
            var compression = 0.7f * kneelSpeed * KneeCompressionTime / (float)Math.E; // keeps most of the landing speed
            radius = MathUtil.Lerp(KneelEyeHeight - KneelHipsHeight - SlumpDepth * Ramp(t, DeathKneelTime, 0.8f), deathLyingRadius, q);
            height = MathUtil.Lerp(KneelHipsHeight, LyingHipsHeight, q) + radius * (float)Math.Cos(angle)
                     - compression * Pulse(t - DeathKneelTime, KneeCompressionTime);
        }
        if (s >= 0f) height += -0.018f * Pulse(s, 0.03f) + 0.004f * breath;

        var yawRotation = Quaternion.RotationY(yaw);
        var right = Vector3.Transform(Vector3.UnitX, yawRotation);
        var forward = Vector3.Transform(-Vector3.UnitZ, yawRotation);
        var lateral = wobble * (0.04f * Wave(0.42f, t, swayPhase1) + 0.012f * Wave(1.1f, t, swayPhase2));
        var surge = wobble * 0.02f * Wave(0.31f, t, swayPhase3);
        var slide = s >= 0f ? 0.03f * (1f - (float)Math.Exp(-s * 10f)) : 0f;
        var eyes = deathStartPosition + new Vector3(0f, height, 0f)
                   + forward * (KneelForward * Ramp(t, DeathBuckleStart, DeathKneelTime - DeathBuckleStart + 0.15f) + surge)
                   + right * lateral
                   + deathFallDirection * (radius * (float)Math.Sin(angle) + slide);
        cameraPosition = KeepClear(eyes);

        // View: the head drops forward (hanging lower once on the knees), nods at the flinch and the knee impact,
        // tilts towards the fall side, then follows the torso over; a forward fall looks down at the floor rushing
        // up before the head turns onto its side. (A positive roll turns the view's up towards -X, so falling to
        // the right needs a negative roll.)
        var flinch = Pulse(t, 0.08f);
        var kneeShock = t >= DeathKneelTime ? Pulse(t - DeathKneelTime, 0.07f) : 0f;
        var hang = MathUtil.Lerp(MathUtil.Lerp(deathStartPitch, -0.25f, Ramp(t, 0.05f, 1.4f)), -0.5f, Ramp(t, DeathKneelTime - 0.1f, 0.9f));
        var basePitch = hang - 0.1f * flinch - 0.09f * kneeShock + wobble * 0.03f * Wave(0.27f, t, swayPhase4);
        var baseRoll = wobble * 0.06f * Wave(0.37f, t, swayPhase2 + 1f) + deathSide * 0.03f * flinch
                       - deathSide * 0.07f * Ramp(t, DeathKneelTime, 0.9f) + deathSide * 0.02f * kneeShock;
        var viewPitch = MathUtil.Lerp(basePitch, DeadPitch, MathUtil.SmoothStep(q)) - deathForwardness * 0.45f * (float)Math.Sin(MathUtil.Pi * q);
        var viewRoll = MathUtil.Lerp(baseRoll, -deathSide * DeadRoll, q);
        var viewYaw = yaw + wobble * 0.04f * Wave(0.23f, t, swayPhase3 + 2f) + deathYawTurn * MathUtil.SmoothStep(q);
        if (s >= 0f)
        {
            // Impact: a heavy jolt with a short shake, the head rolls a little further onto its side, then drifts.
            var decay = (float)Math.Exp(-s * 13f);
            viewPitch += 0.035f * Wave(8.3f, s, 0f) * decay - 0.015f * (1f - (float)Math.Exp(-s * 0.8f)) + 0.004f * breath;
            viewYaw += 0.02f * Wave(6.2f, s, 1f) * decay;
            viewRoll += -deathSide * (0.09f * Pulse(s, 0.06f) + 0.025f * (1f - (float)Math.Exp(-s * 1.2f))) + 0.025f * Wave(7.1f, s, 2f) * decay;
        }
        viewRotation = Quaternion.RotationYawPitchRoll(viewYaw, viewPitch, viewRoll);

        // The standing legs would poke into the view once the body goes down
        if (bodyModelComponent != null && t >= DeathBuckleStart) bodyModelComponent.Enabled = false;
    }

    /// <summary>Pulls the eyes back towards the body when walls or furniture are closer than 0.1 m.</summary>
    private Vector3 KeepClear(Vector3 eyes)
    {
        const float clearance = 0.1f;
        var simulation = this.GetSimulation();
        if (simulation == null) return eyes;
        // From the middle of the body (inside the capsule): the chest while kneeling, the hips once going over.
        var from = deathStartPosition + new Vector3(0f, MathUtil.Lerp(0.9f, 0.3f, deathProgress), 0f);
        var path = eyes - from;
        var length = path.Length();
        if (length < 1e-4f) return eyes;
        var direction = path / length;
        if (!StaticHit(simulation, from, eyes + direction * clearance, out var fraction)) return eyes;
        return from + direction * Math.Max(fraction * (length + clearance) - clearance, 0f);
    }

    /// <summary>
    /// Hand targets while dying (camera space): a flinch, the left hand to the chest, the right hand losing its grip
    /// and hanging, both lagging as the body drops onto the knees, reaching for the floor as it topples, then limp:
    /// the upper arm draped on the floor in front of the face, the other one under the body.
    /// </summary>
    private void UpdateDeathArms(Vector3 cameraPosition, Quaternion viewRotation)
    {
        var t = deathTime;
        var s = deathImpactTime >= 0f ? t - deathImpactTime : -1f;
        var inverse = Quaternion.Conjugate(viewRotation);
        var down = Vector3.Transform(-Vector3.UnitY, inverse);
        var fall = Vector3.Transform(deathFallDirection, inverse);
        var ahead = Vector3.Normalize(new Vector3(0f, 0f, -1f) + down * down.Z); // along the floor

        var clutch = Ramp(t, 0.05f, 0.45f);
        var hangRight = Ramp(t, DeathReleaseTime - 0.05f, 0.8f);
        var hangLeft = Ramp(t, DeathBuckleStart - 0.1f, 0.5f);
        var brace = Ramp(deathProgress, 0.1f, 0.4f);
        var limp = s >= 0f ? Ramp(s, 0f, 0.45f) : 0f;
        var reachOut = down * 0.3f + fall * 0.1f + new Vector3(0f, 0f, -0.42f);
        // The hands lag behind as the body drops onto the knees and swing down at the landing.
        var lift = t < DeathKneelTime
            ? 0.1f * Square(MathUtil.Clamp((t - DeathBuckleStart) / (DeathKneelTime - DeathBuckleStart), 0f, 1f))
            : 0.1f * (float)Math.Exp(-(t - DeathKneelTime) / 0.12f);
        // Lying: the arm on the side the body fell to is under it, the other one lies on the floor by the chest, at the
        // edge of the view.
        var onFloor = ahead * 0.12f + down * (cameraPosition.Y - deathStartPosition.Y - 0.04f) - fall * 0.25f;
        var under = new Vector3(deathSide * 0.2f, -0.3f, 0.12f);

        var right = RightHandPosition + new Vector3(0.01f, -0.03f, 0.04f) * Pulse(t, 0.08f);
        right = Vector3.Lerp(right, RightHang, hangRight) + new Vector3(0f, lift, 0f);
        right = Vector3.Lerp(right, RightShoulder + reachOut, brace);
        rightHandTarget = Vector3.Lerp(right, deathSide > 0f ? under : onFloor, limp);

        var left = Vector3.Lerp(LeftHandPosition, LeftClutch, clutch);
        left = Vector3.Lerp(left, LeftHang, hangLeft) + new Vector3(0f, lift, 0f);
        left = Vector3.Lerp(left, LeftShoulder + reachOut, brace);
        leftHandTarget = Vector3.Lerp(left, deathSide > 0f ? onFloor : under, limp);

        // Palms: fingers (+X) and back of the hand (+Y) directions
        var braceFingers = Vector3.Normalize(reachOut);
        leftFingers = Vector3.Lerp(Vector3.Lerp(Vector3.Lerp(Vector3.Lerp(LeftFingersRest, new Vector3(0.95f, 0.25f, 0.15f), clutch),
            new Vector3(0.1f, -1f, -0.2f), hangLeft), braceFingers, brace), ahead, limp);
        leftBack = Vector3.Lerp(Vector3.Lerp(Vector3.Lerp(LeftBackRest, new Vector3(0f, 0.3f, -0.95f), clutch),
            new Vector3(-1f, 0f, 0.2f), hangLeft), -down, brace);
        rightLimpFingers = Vector3.Lerp(Vector3.Lerp(new Vector3(-0.1f, -1f, -0.2f), braceFingers, brace), ahead, limp);
        rightLimpBack = Vector3.Lerp(new Vector3(1f, 0f, 0.2f), -down, brace);
        rightLimp = Ramp(t, DeathReleaseTime, 0.35f);
        gripOpen = Ramp(t, DeathReleaseTime, 0.25f);
    }

    /// <summary>0 at t = 0, rising to 1 at t = <paramref name="tau"/> and decaying after (a jolt that starts with a kick).</summary>
    private static float Pulse(float t, float tau) => t <= 0f ? 0f : t / tau * (float)Math.Exp(1f - t / tau);

    /// <summary>Smooth 0 -> 1 between <paramref name="start"/> and <paramref name="start"/> + <paramref name="duration"/>.</summary>
    private static float Ramp(float t, float start, float duration) => MathUtil.SmoothStep(MathUtil.Clamp((t - start) / duration, 0f, 1f));

    private static float Wave(float hertz, float t, float phase) => (float)Math.Sin(MathUtil.TwoPi * hertz * t + phase);

    private static float Square(float x) => x * x;

    /// <summary>Deterministic pseudo-random number in [0, 1) for a seed and an index.</summary>
    private static float Hash01(int seed, int index)
    {
        var h = unchecked((uint)seed * 0x9E3779B1u + (uint)index * 0x85EBCA77u);
        h ^= h >> 15;
        h = unchecked(h * 0x2C1B3C6Du);
        h ^= h >> 12;
        h = unchecked(h * 0x297A2D39u);
        h ^= h >> 15;
        return (h & 0xFFFFFF) / 16777216f;
    }

    // =====================================================================
    // Body (legs)
    // =====================================================================
    private void UpdateBody(Quaternion yawRotation, Vector3 move, bool grounded, bool jumped, float horizontalSpeed, float dt)
    {
        if (bodyModelEntity == null) return;

        // The model faces +Z: turn it 180 degrees, then by the player's yaw. It stands behind the eyes.
        var back = Vector3.Transform(new Vector3(0f, 0f, BodyBackOffset), yawRotation);
        bodyModelEntity.Transform.Position = (IsDead ? deathStartPosition : body.Transform.Position) + back;
        // Strafing turns the legs up to 50 degrees towards the movement; walking backwards plays the clips in reverse.
        var legsTarget = 0f;
        var backwards = false;
        if (move.LengthSquared() > 0f && horizontalSpeed > 0.15f && !IsDead)
        {
            var angle = (float)Math.Atan2(-move.X, -move.Z); // 0 = forward, +90 degrees = left
            if (Math.Abs(angle) > MathUtil.DegreesToRadians(100f))
            {
                backwards = true;
                angle -= Math.Sign(angle) * MathUtil.Pi;
            }
            legsTarget = MathUtil.Clamp(angle, -MathUtil.DegreesToRadians(50f), MathUtil.DegreesToRadians(50f));
        }
        legsYaw = MathUtil.Lerp(legsYaw, legsTarget, MathUtil.Clamp(dt * 8f, 0f, 1f));
        bodyModelEntity.Transform.Rotation = ModelTurn * Quaternion.RotationY(legsYaw) * yawRotation;

        if (grounded) airTime = 0f; else airTime += dt;
        jumpPhaseTime += dt;

        // Jump phases: Jump_Start once, Jump_Loop while in the air, Jump_End once on landing.
        // ApplyBodyPose keeps the hips at their standing height so the tucked legs stay under the camera.
        switch (jumpPhase)
        {
            case JumpPhase.None:
                if (jumped) EnterJumpPhase(JumpPhase.Start);
                else if (airTime > 0.2f) EnterJumpPhase(JumpPhase.Air); // walked off something
                break;
            case JumpPhase.Start:
                if (grounded && jumpPhaseTime > 0.2f) EnterJumpPhase(JumpPhase.Land);
                else if (jumpPhaseTime >= ClipSeconds(JumpStartAnimation, 0.25f)) EnterJumpPhase(JumpPhase.Air);
                break;
            case JumpPhase.Air:
                if (grounded && jumpPhaseTime > 0.1f) EnterJumpPhase(JumpPhase.Land);
                break;
            case JumpPhase.Land:
                if (jumped) EnterJumpPhase(JumpPhase.Start);
                else if (jumpPhaseTime >= ClipSeconds(JumpEndAnimation, 0.45f) * (horizontalSpeed > 0.3f ? 0.5f : 1f))
                    EnterJumpPhase(JumpPhase.None);
                break;
        }

        for (var i = 0; i < bodyLayers.Length; i++) bodyLayers[i].Target = 0f;
        var jumpLayer = jumpPhase switch
        {
            JumpPhase.Start => BJumpStart,
            JumpPhase.Air => BJumpLoop,
            JumpPhase.Land => BJumpEnd,
            _ => -1,
        };
        if (IsDead) jumpLayer = -1;
        if (jumpLayer >= 0 && bodyLayers[jumpLayer].Playing != null)
        {
            bodyLayers[jumpLayer].Target = 1f;
        }
        else if (horizontalSpeed < 0.15f || IsDead)
        {
            bodyLayers[BIdle].Target = 1f;
        }
        else
        {
            // Walk below walking speed, blend into Run towards running speed
            var runBlend = MathUtil.Clamp((horizontalSpeed - WalkSpeed * 1.1f) / Math.Max(RunSpeed - WalkSpeed * 1.1f, 0.1f), 0f, 1f);
            bodyLayers[BWalk].Target = 1f - runBlend;
            bodyLayers[BRun].Target = runBlend;
        }
        FixMissingTarget(bodyLayers, BIdle);
        BlendLayers(bodyLayers, dt, 0.15f);

        // Keep the feet in step with the actual speed
        var direction = backwards ? -1f : 1f;
        SetTimeFactor(bodyLayers[BWalk].Playing, direction * MathUtil.Clamp(horizontalSpeed / WalkAnimationReferenceSpeed, 0.6f, 2f));
        SetTimeFactor(bodyLayers[BRun].Playing, direction * MathUtil.Clamp(horizontalSpeed / RunAnimationReferenceSpeed, 0.6f, 1.6f));
    }

    private void EnterJumpPhase(JumpPhase phase)
    {
        jumpPhase = phase;
        jumpPhaseTime = 0f;
        var layer = phase switch
        {
            JumpPhase.Start => BJumpStart,
            JumpPhase.Air => BJumpLoop,
            JumpPhase.Land => BJumpEnd,
            _ => -1,
        };
        if (layer >= 0 && bodyLayers[layer].Playing != null)
            bodyLayers[layer].Playing.CurrentTime = TimeSpan.Zero;
    }

    /// <summary>Runs after the leg animations were applied, before the bone matrices are computed.</summary>
    private void ApplyBodyPose()
    {
        var skeleton = bodyModelComponent?.Skeleton;
        if (skeleton == null || bodyHub < 0) return;
        ref var hub = ref skeleton.NodeTransformations[bodyHub];

        // Remember where the hips are when standing; the jump clips lift and tuck the whole body, which
        // would put the legs in front of the camera, so their hip translation is replaced by the standing one.
        var jumpWeight = 0f;
        for (var i = BJumpStart; i <= BJumpEnd; i++)
            if (bodyLayers[i].Playing != null) jumpWeight += bodyLayers[i].Playing.Weight;
        jumpWeight = MathUtil.Clamp(jumpWeight, 0f, 1f);

        if (!bodyHubRestKnown && jumpWeight <= 0f)
        {
            bodyHubRest = hub.Transform.Position;
            bodyHubRestKnown = true;
        }
        if (bodyHubRestKnown && jumpWeight > 0f)
            hub.Transform.Position = Vector3.Lerp(hub.Transform.Position, bodyHubRest, jumpWeight);
    }

    // =====================================================================
    // Arms
    // =====================================================================
    private void UpdateArms(Vector3 cameraPosition, Quaternion viewRotation, bool grounded, float horizontalSpeed, Vector2 lookDelta, float dt)
    {
        if (armsEntity == null) return;

        // Animation layers: Gun_Idle standing, Gun_Run when moving (it drives the grip and the chest bob).
        var moving = grounded && horizontalSpeed > 0.15f && !IsDead;
        armsLayers[0].Target = moving ? 0f : 1f;
        armsLayers[1].Target = moving ? 1f : 0f;
        FixMissingTarget(armsLayers, 0);
        BlendLayers(armsLayers, dt, 0.25f);
        SetTimeFactor(armsLayers[1].Playing, MathUtil.Clamp(horizontalSpeed / RunAnimationReferenceSpeed, 0.5f, 1.3f));

        // Procedural bob (steps) and sway (lags behind mouse look)
        bobWeight = MathUtil.Lerp(bobWeight, moving ? MathUtil.Clamp(horizontalSpeed / WalkSpeed, 0f, 1.6f) : 0f, MathUtil.Clamp(dt * 6f, 0f, 1f));
        bobPhase += dt * MathUtil.TwoPi * (moving ? MathUtil.Clamp(horizontalSpeed / 2.4f, 0.6f, 1.6f) : 1f);
        if (bobPhase > MathUtil.TwoPi * 100f) bobPhase -= MathUtil.TwoPi * 100f;
        breathTime += dt;

        var targetSway = new Vector2(MathUtil.Clamp(lookDelta.X * 0.6f, -0.03f, 0.03f), MathUtil.Clamp(lookDelta.Y * 0.6f, -0.03f, 0.03f));
        sway = Vector2.Lerp(sway, targetSway, MathUtil.Clamp(dt * 8f, 0f, 1f));

        var bobAmount = bobWeight * ArmsBobAmount;
        var bob = new Vector3(
            (float)Math.Sin(bobPhase) * 0.012f * bobAmount - sway.X,
            -(float)Math.Abs(Math.Cos(bobPhase)) * 0.014f * bobAmount + (float)Math.Sin(breathTime * 1.7f) * 0.003f - sway.Y,
            0f);

        // Hand targets: resting, or driven by the death fall
        rightHandTarget = RightHandPosition;
        leftHandTarget = LeftHandPosition;
        leftFingers = LeftFingersRest;
        leftBack = LeftBackRest;
        rightLimp = 0f;
        gripOpen = 0f;
        if (IsDead) UpdateDeathArms(cameraPosition, viewRotation);

        armsBob = bob;
        armsEntity.Transform.Position = cameraPosition + Vector3.Transform(ArmsOffset + bob, viewRotation);
        armsEntity.Transform.Rotation = ModelTurn * viewRotation;
    }

    /// <summary>
    /// Runs after the arm animations were applied and before the bone matrices are computed: poses both arms with
    /// two-bone IK so the wrists reach the hand targets, sets the palm orientations, and places the hand anchor.
    /// </summary>
    private void ApplyArmsPose()
    {
        var skeleton = armsModelComponent?.Skeleton;
        if (skeleton == null || rightArm == null) return;
        var nodes = skeleton.Nodes;
        var transforms = skeleton.NodeTransformations;
        var ms = armsModelSpace;
        ComputeModelSpace(nodes, transforms, ms);

        // Pass the chest motion of the clips (breathing, run bob) on to the hands, without their static pose.
        var hub = ms[armsHub].TranslationVector;
        if (!armsHubSmoothedKnown)
        {
            armsHubSmoothed = hub;
            armsHubSmoothedKnown = true;
        }
        armsHubSmoothed = Vector3.Lerp(armsHubSmoothed, hub, MathUtil.Clamp(lastDt * 2.5f, 0f, 1f));
        var clipBob = (hub - armsHubSmoothed) * 0.6f;

        // Right hand: palm up under the flashlight. The barrel lies diagonally in the palm (GripDirection), the
        // fingers curl up around it from below, the thumb rests along its side; lens in front of the fingers,
        // tail cap towards the heel of the hand. The palm is turned so the barrel points at the aim point and
        // the back of the hand faces down and out. For both palms +X points along the fingers and +Y out of the
        // back of the hand.
        var gripCam = rightHandTarget - ArmsOffset;
        var aimDistance = Math.Max(flashlightScript?.AimDistance ?? 4f, 0.5f);
        var aimCam = new Vector3(0f, 0f, -aimDistance) - ArmsOffset - armsBob;
        var barrel = ToModelDirection(aimCam - gripCam);
        var backOfHand = ToModelDirection(RightHandBackDirection);
        backOfHand = Vector3.Normalize(backOfHand - barrel * Vector3.Dot(backOfHand, barrel));
        var side = Vector3.Cross(barrel, backOfHand);
        // Palm axes with cos(a) * X - sin(a) * Z = barrel (GripDirection in palm space) and Y = backOfHand.
        var cosA = GripDirection.X;
        var sinA = -GripDirection.Z;
        var rightPalm = Axes(cosA * barrel + sinA * side, backOfHand, -sinA * barrel + cosA * side);
        if (rightLimp > 0f) // let go of the flashlight: the palm goes limp
            rightPalm = Matrix.RotationQuaternion(Quaternion.Slerp(Quaternion.RotationMatrix(rightPalm),
                Quaternion.RotationMatrix(PalmRotation(ToModelDirection(rightLimpFingers), ToModelDirection(rightLimpBack))), rightLimp));
        var grip = ToModel(gripCam) + clipBob;
        var wrist = grip - GripPoint.X * Row(rightPalm, 0) - GripPoint.Y * Row(rightPalm, 1) - GripPoint.Z * Row(rightPalm, 2);
        SolveArm(transforms, nodes, ms, rightArm, wrist,
            ToModelDirection(new Vector3(0.65f, -0.35f, 0.9f)),     // elbow hint: down, out and back
            rightPalm);
        PoseRightFingers(transforms, nodes, ms);

        // Left hand: relaxed at the lower left, palm down (moved while dying).
        SolveArm(transforms, nodes, ms, leftArm,
            ToModel(leftHandTarget - ArmsOffset) + clipBob,
            ToModelDirection(new Vector3(-0.65f, -0.35f, 0.9f)),
            PalmRotation(ToModelDirection(leftFingers), ToModelDirection(leftBack)));

        ComputeModelSpace(nodes, transforms, ms);
    }

    // ---------------- Flashlight grip ----------------
    // Palm space of CATRigRArmPalm: +X from the wrist to the knuckles, +Y out of the back of the hand,
    // +Z along the knuckles from the index to the little finger.
    /// <summary>Angle between the barrel and the palm's +X axis, towards the index side.</summary>
    private const float GripAngleDegrees = 50f;
    /// <summary>Barrel direction (towards the lens) in palm space: diagonal across the palm, heel -> index knuckle.</summary>
    private static readonly Vector3 GripDirection = new Vector3(
        (float)Math.Cos(GripAngleDegrees * Math.PI / 180.0), 0f, -(float)Math.Sin(GripAngleDegrees * Math.PI / 180.0));
    /// <summary>A point of the barrel axis in palm space (the hand anchor), resting on the palm.</summary>
    private static readonly Vector3 GripPoint = new Vector3(0.045f, -0.031f, 0f);
    /// <summary>Radius of the flashlight's grip section (body + knurling rings).</summary>
    private const float GripRadius = 0.0162f;
    /// <summary>Half the thickness of the mannequin's fingers.</summary>
    private const float FingerHalfThickness = 0.009f;
    private Vector3[] thumbJoints; // palm space

    /// <summary>Direction the back of the right hand faces, camera space (the palm faces the opposite way, up and in).</summary>
    public Vector3 RightHandBackDirection { get; set; } = new Vector3(0.35f, -0.9f, 0.25f);

    private void BuildGrip(Skeleton skeleton)
    {
        var nodes = skeleton.Nodes;
        var minDistance = GripRadius + FingerHalfThickness;
        rightFingers = new int[4][];
        rightFingerCurl = new float[4][];
        for (var digit = 2; digit <= 5; digit++)
        {
            var joints = new int[3];
            for (var j = 0; j < 3; j++) joints[j] = FindNode(skeleton, $"CATRigRArmDigit{digit}{j + 1}");
            if (Array.IndexOf(joints, -1) >= 0) { rightFingers = null; break; }
            rightFingers[digit - 2] = joints;

            // Curl each bone (in the palm's XY plane) as far as it goes without the finger entering the barrel.
            var lengths = new[]
            {
                nodes[joints[1]].Transform.Position.Length(),
                nodes[joints[2]].Transform.Position.Length(),
                nodes[joints[2]].Transform.Position.Length() * 0.8f, // fingertip bone (no end node)
            };
            rightFingerCurl[digit - 2] = WrapAround(nodes[joints[0]].Transform.Position, lengths, minDistance);
        }

        rightThumb = new int[3];
        for (var j = 0; j < 3; j++) rightThumb[j] = FindNode(skeleton, $"CATRigRArmDigit1{j + 1}");
        if (Array.IndexOf(rightThumb, -1) >= 0)
        {
            rightThumb = null;
            return;
        }

        // Thumb: along the barrel's index side, slightly on top, pointing towards the lens.
        var outward = Vector3.Normalize(new Vector3(-GripDirection.Z, 0f, GripDirection.X)); // towards the little finger, across the barrel
        var offset = (GripRadius + FingerHalfThickness + 0.002f) * Vector3.Normalize(-outward * 0.75f - Vector3.UnitY * 0.65f);
        var basePoint = nodes[rightThumb[0]].Transform.Position;
        var lengthsThumb = new[] { nodes[rightThumb[1]].Transform.Position.Length(), nodes[rightThumb[2]].Transform.Position.Length(), 0.025f };
        thumbJoints = new Vector3[3];
        var linePoint = GripPoint + offset;
        // First joint: the point of the side line at the thumb's first bone length from its base, nearest the lens.
        var t = 0f;
        for (var k = -0.2f; k <= 0.2f; k += 0.0005f)
            if (Vector3.Distance(linePoint + GripDirection * k, basePoint) <= lengthsThumb[0]) t = k;
        thumbJoints[0] = linePoint + GripDirection * t;
        thumbJoints[1] = thumbJoints[0] + GripDirection * lengthsThumb[1];
        thumbJoints[2] = thumbJoints[1] + GripDirection * lengthsThumb[2];
    }

    /// <summary>Distance of a palm-space point from the barrel axis.</summary>
    private static float BarrelDistance(Vector3 p) => Vector3.Cross(p - GripPoint, GripDirection).Length();

    /// <summary>Curl angles (in the palm's XY plane) of a finger starting at <paramref name="start"/>; each bone curls as far as possible while staying <paramref name="minDistance"/> away from the barrel axis.</summary>
    private static float[] WrapAround(Vector3 start, float[] lengths, float minDistance)
    {
        var angles = new float[lengths.Length];
        var point = start;
        var previous = 0f;
        for (var i = 0; i < lengths.Length; i++)
        {
            var best = previous;
            for (var a = previous; a >= previous - 2.2f; a -= 0.01f)
            {
                var step = lengths[i] * new Vector3((float)Math.Cos(a), (float)Math.Sin(a), 0f);
                var clear = true;
                for (var k = 0; k <= 8 && clear; k++)
                    clear = BarrelDistance(point + step * (k / 8f)) >= minDistance;
                if (!clear) break;
                best = a;
            }
            angles[i] = best;
            point += lengths[i] * new Vector3((float)Math.Cos(best), (float)Math.Sin(best), 0f);
            previous = best;
        }
        return angles;
    }

    /// <summary>Curls the right fingers up around the flashlight barrel and lays the thumb along its side.</summary>
    private void PoseRightFingers(ModelNodeTransformation[] transforms, ModelNodeDefinition[] nodes, Matrix[] ms)
    {
        var palm = ms[rightArm.Palm];
        var px = Row(palm, 0);
        var py = Row(palm, 1);
        var pz = Row(palm, 2);
        if (rightFingers != null)
        {
            for (var f = 0; f < rightFingers.Length; f++)
                for (var j = 0; j < 3; j++)
                {
                    var index = rightFingers[f][j];
                    var angle = rightFingerCurl[f][j] * (1f - 0.7f * gripOpen);
                    var cos = (float)Math.Cos(angle);
                    var sin = (float)Math.Sin(angle);
                    transforms[index].Transform.Position = nodes[index].Transform.Position;
                    SetWorldRotation(transforms, nodes, ms, index, Axes(cos * px + sin * py, -sin * px + cos * py, pz));
                }
        }
        if (rightThumb != null)
        {
            var previous = nodes[rightThumb[0]].Transform.Position;
            for (var j = 0; j < 3; j++)
            {
                var index = rightThumb[j];
                transforms[index].Transform.Position = nodes[index].Transform.Position;
                var d = thumbJoints[j] - (j == 0 ? previous : thumbJoints[j - 1]);
                var x = Vector3.Normalize(d.X * px + d.Y * py + d.Z * pz);
                SetWorldRotation(transforms, nodes, ms, index, AxesFromXZ(x, py));
            }
        }
    }

    private static void SolveArm(ModelNodeTransformation[] transforms, ModelNodeDefinition[] nodes, Matrix[] ms, ArmChain arm,
        Vector3 hand, Vector3 elbowHint, Matrix palmRotation)
    {
        // Collarbone: back to its bind position, pointing outwards and a little down/back (relaxed shoulders).
        // The Gun clips pull both shoulders forward to the right to hold a rifle.
        ref var collar = ref transforms[arm.Collar];
        collar.Transform.Position = nodes[arm.Collar].Transform.Position;
        var collarX = ToModelDirection(Vector3.Normalize(new Vector3(arm.Side, -0.25f, 0.15f)));
        SetWorldRotation(transforms, nodes, ms, arm.Collar, AxesFromXZ(collarX, Row(ms[arm.Collar], 2)));

        // Two-bone IK: shoulder -> elbow -> wrist
        var upperLength = nodes[arm.Fore].Transform.Position.Length();
        var foreLength = nodes[arm.Palm].Transform.Position.Length();
        transforms[arm.Upper].Transform.Position = nodes[arm.Upper].Transform.Position;
        transforms[arm.Fore].Transform.Position = nodes[arm.Fore].Transform.Position;
        transforms[arm.Palm].Transform.Position = nodes[arm.Palm].Transform.Position;
        var shoulder = Vector3.TransformCoordinate(nodes[arm.Upper].Transform.Position, ms[arm.Collar]);

        var toHand = hand - shoulder;
        var distance = toHand.Length();
        var reach = MathUtil.Clamp(distance, Math.Abs(upperLength - foreLength) + 0.01f, (upperLength + foreLength) * 0.995f);
        var along = distance > 1e-5f ? toHand / distance : collarX;
        hand = shoulder + along * reach;

        var pole = elbowHint - along * Vector3.Dot(elbowHint, along);
        if (pole.LengthSquared() < 1e-8f) pole = Vector3.UnitY * -1f;
        pole.Normalize();
        var cosA = MathUtil.Clamp((upperLength * upperLength + reach * reach - foreLength * foreLength) / (2f * upperLength * reach), -1f, 1f);
        var sinA = (float)Math.Sqrt(1f - cosA * cosA);
        var elbow = shoulder + upperLength * (cosA * along + sinA * pole);

        // CAT rig arm bones point along local +X and the elbow bends towards local +Y (hinge = local Z), both sides.
        var upperX = Vector3.Normalize(elbow - shoulder);
        var upperY = hand - shoulder;
        upperY -= upperX * Vector3.Dot(upperY, upperX);
        upperY.Normalize();
        var upperZ = Vector3.Cross(upperX, upperY);
        SetWorldRotation(transforms, nodes, ms, arm.Upper, Axes(upperX, upperY, upperZ));

        var foreX = Vector3.Normalize(hand - elbow);
        // Twist the forearm half way towards the palm's orientation so the wrist does not wring.
        var palmZ = Row(palmRotation, 2);
        var foreZ = Vector3.Normalize(upperZ + (palmZ - foreX * Vector3.Dot(palmZ, foreX)));
        foreZ -= foreX * Vector3.Dot(foreZ, foreX);
        if (foreZ.LengthSquared() < 1e-6f) foreZ = upperZ;
        foreZ.Normalize();
        SetWorldRotation(transforms, nodes, ms, arm.Fore, Axes(foreX, Vector3.Cross(foreZ, foreX), foreZ));

        SetWorldRotation(transforms, nodes, ms, arm.Palm, palmRotation);
    }

    /// <summary>Palm rotation from the finger direction (+X) and the +Y direction.</summary>
    private static Matrix PalmRotation(Vector3 fingers, Vector3 y)
    {
        var x = Vector3.Normalize(fingers);
        var z = Vector3.Normalize(Vector3.Cross(x, y));
        return Axes(x, Vector3.Cross(z, x), z);
    }

    /// <summary>Sets the local rotation of a node so its model-space rotation is <paramref name="world"/>, and updates its model-space matrix.</summary>
    private static void SetWorldRotation(ModelNodeTransformation[] transforms, ModelNodeDefinition[] nodes, Matrix[] ms, int index, Matrix world)
    {
        var parent = nodes[index].ParentIndex;
        var local = world * Transpose3(RotationOnly(ms[parent]));
        ref var node = ref transforms[index];
        node.Transform.Rotation = Quaternion.RotationMatrix(local);
        node.Transform.Rotation.Normalize();
        ms[index] = LocalMatrix(node.Transform) * ms[parent];
    }

    // =====================================================================
    // Helpers
    // =====================================================================
    /// <summary>Camera space -> arms model space (the model is turned 180 degrees around Y).</summary>
    private static Vector3 ToModel(Vector3 v) => new Vector3(-v.X, v.Y, -v.Z);
    private static Vector3 ToModelDirection(Vector3 v) => Vector3.Normalize(new Vector3(-v.X, v.Y, -v.Z));

    private static Vector3 Row(Matrix m, int row) => row switch
    {
        0 => Vector3.Normalize(new Vector3(m.M11, m.M12, m.M13)),
        1 => Vector3.Normalize(new Vector3(m.M21, m.M22, m.M23)),
        _ => Vector3.Normalize(new Vector3(m.M31, m.M32, m.M33)),
    };

    private static Matrix Axes(Vector3 x, Vector3 y, Vector3 z)
    {
        var m = Matrix.Identity;
        m.M11 = x.X; m.M12 = x.Y; m.M13 = x.Z;
        m.M21 = y.X; m.M22 = y.Y; m.M23 = y.Z;
        m.M31 = z.X; m.M32 = z.Y; m.M33 = z.Z;
        return m;
    }

    /// <summary>Rotation with the given +X axis and a +Z axis as close as possible to <paramref name="zHint"/>.</summary>
    private static Matrix AxesFromXZ(Vector3 x, Vector3 zHint)
    {
        var z = zHint - x * Vector3.Dot(zHint, x);
        if (z.LengthSquared() < 1e-6f) z = Vector3.Cross(x, Math.Abs(x.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
        z.Normalize();
        return Axes(x, Vector3.Cross(z, x), z);
    }

    private static Matrix RotationOnly(Matrix m) => Axes(Row(m, 0), Row(m, 1), Row(m, 2));

    private static Matrix Transpose3(Matrix m)
    {
        var t = Matrix.Transpose(m);
        t.M14 = t.M24 = t.M34 = 0f;
        t.M41 = t.M42 = t.M43 = 0f;
        t.M44 = 1f;
        return t;
    }

    private static Matrix LocalMatrix(TransformTRS trs)
    {
        Matrix.Transformation(ref trs.Scale, ref trs.Rotation, ref trs.Position, out var m);
        return m;
    }

    /// <summary>Model-space matrices of all nodes from their current local transforms (node 0 = model origin).</summary>
    private static void ComputeModelSpace(ModelNodeDefinition[] nodes, ModelNodeTransformation[] transforms, Matrix[] ms)
    {
        for (var i = 0; i < nodes.Length; i++)
        {
            var parent = nodes[i].ParentIndex;
            ms[i] = parent < 0 ? Matrix.Identity : LocalMatrix(transforms[i].Transform) * ms[parent];
        }
    }

    private static int FindNode(Skeleton skeleton, string name)
    {
        if (skeleton == null) return -1;
        for (var i = 0; i < skeleton.Nodes.Length; i++)
            if (skeleton.Nodes[i].Name == name) return i;
        return -1;
    }

    private static ArmChain FindArm(Skeleton skeleton, string side, float sign)
    {
        var chain = new ArmChain
        {
            Collar = FindNode(skeleton, $"CATRig{side}ArmCollarbone"),
            Upper = FindNode(skeleton, $"CATRig{side}Arm1"),
            Fore = FindNode(skeleton, $"CATRig{side}Arm2"),
            Palm = FindNode(skeleton, $"CATRig{side}ArmPalm"),
            Side = sign,
        };
        return chain.Collar < 0 || chain.Upper < 0 || chain.Fore < 0 || chain.Palm < 0 ? null : chain;
    }

    private static PlayingAnimation AddLayer(AnimationComponent component, AnimationClip clip, AnimationRepeatMode repeatMode, float weight)
    {
        return clip == null ? null : component.Add(clip, 0.0, AnimationBlendOperation.LinearBlend, 1f, weight, repeatMode);
    }

    /// <summary>If the wanted clip is missing, fall back to <paramref name="fallback"/> so something always plays.</summary>
    private static void FixMissingTarget(Layer[] layers, int fallback)
    {
        var total = 0f;
        for (var i = 0; i < layers.Length; i++)
            if (layers[i].Playing != null) total += layers[i].Target;
        if (total <= 0f) layers[fallback].Target = 1f;
    }

    /// <summary>Moves the layer weights towards their targets (cross-fade). The animation processor normalizes them.</summary>
    private static void BlendLayers(Layer[] layers, float dt, float fadeSeconds)
    {
        var rate = MathUtil.Clamp(dt / fadeSeconds, 0f, 1f);
        for (var i = 0; i < layers.Length; i++)
        {
            var playing = layers[i].Playing;
            if (playing == null) continue;
            var weight = MathUtil.Lerp(playing.Weight, layers[i].Target, rate);
            if (Math.Abs(weight - layers[i].Target) < 0.01f) weight = layers[i].Target;
            playing.Weight = weight;
        }
    }

    private static void SetTimeFactor(PlayingAnimation playing, float factor)
    {
        if (playing != null) playing.TimeFactor = factor;
    }

    private static float ClipSeconds(AnimationClip clip, float fallback) => clip != null ? (float)clip.Duration.TotalSeconds : fallback;

    // =====================================================================
    // Mouse
    // =====================================================================
    private void UpdateMouseCapture()
    {
        // Losing focus (alt-tab) drops the OS cursor lock: free the cursor for the other window, and lock it again
        // when the game window is back.
        var active = Game.IsActive;
        if (active && !windowWasActive && mouseCaptured) SetMouseCapture(true);
        else if (!active && windowWasActive) CursorClip.Release();
        windowWasActive = active;

        // Keep the cursor inside the window (re-applied every frame: resizes, moves and window-mode changes).
        if (active && mouseCaptured) CursorClip.Confine(Game.Window);
    }

    private void SetMouseCapture(bool capture)
    {
        mouseCaptured = capture;
        Game.IsMouseVisible = !capture;
        if (capture)
        {
            Input.LockMousePosition(true);
            CursorClip.Confine(Game.Window);
            ignoreMouseFrames = 2; // the first delta after locking is the jump to the window center
        }
        else
        {
            Input.UnlockMousePosition();
            CursorClip.Release();
        }
    }
}

/// <summary>
/// Lets <see cref="PlayerController"/> change bones after the animations were applied: the callback runs in
/// <see cref="PoseOverrideProcessor"/> after the AnimationProcessor (order -500) and before the node links (-300)
/// and the transform processor (-200), which computes the bone matrices.
/// </summary>
[DataContract]
[DefaultEntityComponentProcessor(typeof(PoseOverrideProcessor), ExecutionMode = ExecutionMode.Runtime)]
public sealed class PoseOverrideComponent : EntityComponent
{
    [DataMemberIgnore]
    public Action Apply { get; set; }
}

public sealed class PoseOverrideProcessor : EntityProcessor<PoseOverrideComponent>
{
    public PoseOverrideProcessor()
    {
        Order = -400;
    }

    public override void Draw(RenderContext context)
    {
        foreach (var component in ComponentDatas.Keys)
            if (component.Entity?.Scene != null) component.Apply?.Invoke();
    }
}
