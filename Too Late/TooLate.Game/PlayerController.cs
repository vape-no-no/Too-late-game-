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
///  - The hands push against walls and furniture instead of going into them: they are pulled back along the arms,
///    the flashlight tilts along the surface and the left palm presses flat on it. The legs come forward when the
///    player backs up against something.
///  - <see cref="IsCrouching"/>: a quick, weighty get-down / get-up, a shorter capsule (standing up waits for
///    headroom), a procedural crouch pose and crouch-walk cycle on the legs, a smaller arm bob.
///  - <see cref="Die"/>: procedural collapse to the floor, planned into free space; the eyes, the hands and the dropped
///    flashlight never go into walls, furniture or props.
/// Controls: the keys bound in <see cref="Options"/> (default WASD move, Left Shift run, Space jump, Left Ctrl crouch,
/// held or toggled), mouse look while <see cref="MouseCaptured"/>.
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
    /// <summary>Eye height while crouched (meters): low enough to look under the tables.</summary>
    public float CrouchEyeHeight { get; set; } = 1.05f;
    /// <summary>Walking speed while crouched (m/s); there is no running while crouched.</summary>
    public float CrouchSpeed { get; set; } = 1.05f;
    /// <summary>Moves the camera forward/back from the body's center (meters).</summary>
    public float CameraForwardOffset { get; set; } = 0f;
    /// <summary>Spawn point; defaults to the middle of the room.</summary>
    public Vector3 SpawnPosition { get; set; } = new Vector3(100f, 0.1f, 0f);
    /// <summary>Which way the player faces after spawning, in degrees: 0 looks toward -Z, positive turns left.</summary>
    public float SpawnYaw { get; set; }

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
    /// <summary>Keybinds and crouch mode (set by <see cref="GameOptions.Apply"/>); the default keys while unset.</summary>
    internal GameOptions Options { get; set; }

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

    /// <summary>The arms are not drawn (<see cref="BatteryReveal"/> looks at the room from outside; the legs are gone since the death fall).</summary>
    internal bool ArmsHidden
    {
        set
        {
            if (armsModelComponent != null) armsModelComponent.Enabled = !value;
        }
    }

    /// <summary>True after <see cref="Die"/> until <see cref="Respawn"/>.</summary>
    [DataMemberIgnore]
    public bool IsDead { get; private set; }
    /// <summary>
    /// True while crouched or getting down (the crouch key held, or toggled on); false from the moment the player starts to stand up.
    /// Stays true under something too low to stand up under.
    /// </summary>
    [DataMemberIgnore]
    public bool IsCrouching => crouched;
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
    private CapsuleColliderShapeDesc capsule;
    private SphereColliderShape headroomProbe;

    private float yaw;
    private float pitch;
    private bool mouseCaptured;
    private bool windowWasActive = true;
    private int ignoreMouseFrames;

    private Vector3 lastBodyPosition;
    private float measuredSpeed;
    private float speedWindowTime;
    private float lastDt = 1f / 60f;
    private Vector3 stepDirection;             // world direction the feet step towards, zero without move input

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
    private LegChain leftLeg, rightLeg;
    private Matrix[] bodyModelSpace;
    private bool flatFeetKnown;
    private int bodyPoseFrames;

    // Crouch
    private bool crouched;                     // down or going down (IsCrouching)
    private bool crouchCancelled;              // jump stood up while the crouch key is still held
    private bool crouchToggled;                // toggle mode: crouching switched on
    private float eyeHeight;                   // current eye height above the feet
    private float crouchFrom;                  // eye height when the current transition started
    private float crouchTime = 100f;           // since the current transition started
    private float crouchDuration;              // of the current transition (without the settle)
    private float crouchFraction;              // share of the full height change the current transition covers
    private float crouchAmount;                // 0 standing .. 1 crouched, from the eye height
    private float crouchDepth;                 // same, unclamped at the bottom (the settle dip goes past 1)
    private float crouchVelocity;              // eye height change, m/s
    private float crouchNudgeSide = 1f;        // view roll side, alternates
    private float crouchNudgePitch, crouchNudgeRoll;
    private float crouchCarryPitch, crouchCarryRoll; // nudge when the current transition started (fades out)
    private float crouchWalk;                  // 0..1 weight of the crouch-walk cycle
    private float crouchWalkPhase;             // 0..1, left foot lifts off at CrouchStance, the right half a cycle later
    private float armsLag;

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
    private float deathStartEyeHeight;         // eye height when dying started (lower when crouched)
    private float deathKneelEyeHeight;         // eye height once on the knees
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
    private float deadEyeHeight = DeadEyeHeight; // DeadEyeHeight, or more with a wide view (SetDeathProbes)
    private float deathGroundY;                // floor under the feet when dying started
    private float deathAirDrop;                // how far above the ground the feet were (dying in mid-air)
    private Vector3 deathCamera;               // eyes, kept out of everything (MoveCamera)
    private SphereColliderShape cameraProbe, headProbe, chestProbe, torsoProbe;
    private readonly List<Entity> deathProxies = new();

    // Hand targets and palm directions (camera space), driven by UpdateArms (the death fall moves them).
    private Vector3 rightHandTarget, leftHandTarget;
    private Vector3 leftFingers, leftBack, rightLimpFingers, rightLimpBack;
    private float rightLimp;   // 0 = palm aimed with the flashlight grip, 1 = limp palm (rightLimpFingers/-Back)
    private float gripOpen;    // 0 = fingers curled around the flashlight, 1 = relaxed

    // Contact (hands and legs against walls and furniture)
    private SphereColliderShape lensProbe, knucklesProbe, leftHandProbe;
    private CapsuleColliderShape legsProbe;
    private readonly HandContact rightContact = new(), leftContact = new();
    private Quaternion rightBarrelTilt = Quaternion.Identity; // camera space
    private Spring legsBack;                                    // legs model distance behind the eyes (meters)
    private CameraComponent viewCamera;
    private Vector3 contactEyes;
    private Quaternion contactView;
    // Right palm, posed when the script updates (PoseRightPalm)
    private Matrix rightPalm = Matrix.Identity;               // model space rotation
    private Vector3 rightGripModel;                           // model space, without the clips' chest motion
    private Vector3 armsClipBob;                              // the clips' chest motion when the arms were last posed
    private bool armsPosed;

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

    private sealed class LegChain
    {
        public int Thigh, Shin, Ankle, Toe;
        public float Side;          // +1 left, -1 right (model space +X is the body's left)
        public Matrix FlatFoot;     // ankle rotation (model space) standing flat, facing straight forward
        public float AnkleHeight;   // ankle joint height when standing flat
        public Quaternion ToeRest;  // toe bone local rotation standing flat
    }

    /// <summary>A hand pushing against walls and furniture.</summary>
    private sealed class HandContact
    {
        public Spring Press;                        // how far the resting hand would be in (meters)
        public Spring Push;                         // how far the hand is pulled back along the arm (meters)
        public Vector3 Normal;                      // surface normal, camera space
        public Vector3 Direction = -Vector3.UnitZ;  // along the arm, towards the hand, camera space
    }

    /// <summary>Critically damped spring: eases a value towards a target without overshooting, independent of the frame rate.</summary>
    private struct Spring
    {
        public float Value, Velocity;

        public void Update(float target, float rate, float dt)
        {
            var x = rate * dt;
            var decay = 1f / (1f + x + 0.48f * x * x + 0.235f * x * x * x);
            var offset = Value - target;
            var change = (Velocity + rate * offset) * dt;
            Velocity = (Velocity - rate * change) * decay;
            Value = target + (offset + change) * decay;
        }

        public void AtLeast(float min)
        {
            if (Value >= min) return;
            Value = min;
            Velocity = Math.Max(Velocity, 0f);
        }

        public void AtMost(float max)
        {
            if (Value <= max) return;
            Value = max;
            Velocity = Math.Min(Velocity, 0f);
        }
    }

    // =====================================================================
    public override void Start()
    {
        var camera = viewCamera = Entity.Get<CameraComponent>();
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
        eyeHeight = EyeHeight;
        lastBodyPosition = body.Transform.Position;
    }

    private void BuildCharacter()
    {
        character = new CharacterComponent
        {
            FallSpeed = 20f,
            CollisionGroup = CollisionFilterGroups.CharacterFilter, // lets the dropped flashlight ignore the capsule
            JumpSpeed = JumpSpeed,
            Gravity = new Vector3(0f, -12f, 0f),
        };
        capsule = new CapsuleColliderShapeDesc { Radius = CapsuleRadius };
        SetCapsuleShape(StandingHeight);
        character.ColliderShapes.Add(capsule);
        headroomProbe = new SphereColliderShape(false, CapsuleRadius * 0.95f);
        lensProbe = new SphereColliderShape(false, LensProbeRadius);
        knucklesProbe = new SphereColliderShape(false, KnucklesProbeRadius);
        leftHandProbe = new SphereColliderShape(false, LeftHandProbeRadius);
        legsProbe = new CapsuleColliderShape(false, LegsProbeRadius, LegsProbeLength, ShapeOrientation.UpY);
        chestProbe = new SphereColliderShape(false, ChestProbeRadius);
        torsoProbe = new SphereColliderShape(false, TorsoProbeRadius);
        legsBack.Value = BodyBackOffset;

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
        leftLeg = FindLeg(BodyModel.Skeleton, "L", "left", 1f);
        rightLeg = FindLeg(BodyModel.Skeleton, "R", "right", -1f);
        if (leftLeg == null || rightLeg == null) leftLeg = rightLeg = null; // no crouch pose without both legs
        bodyModelSpace = new Matrix[BodyModel.Skeleton.Nodes.Length];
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
            if (Input.IsKeyDown(Key(GameAction.MoveForward))) move.Z -= 1f;
            if (Input.IsKeyDown(Key(GameAction.MoveBack))) move.Z += 1f;
            if (Input.IsKeyDown(Key(GameAction.MoveLeft))) move.X -= 1f;
            if (Input.IsKeyDown(Key(GameAction.MoveRight))) move.X += 1f;
        }
        if (move.LengthSquared() > 0f) move.Normalize();

        // Crouch first: resizing the capsule replaces the character controller, which forgets its walk velocity.
        UpdateCrouch(canMove, dt);

        // The run key runs only standing; crouching blends towards CrouchSpeed with the eye height.
        var running = canMove && Input.IsKeyDown(Key(GameAction.Run));
        var speed = MathUtil.Lerp(running ? RunSpeed : WalkSpeed, CrouchSpeed, crouchAmount);
        stepDirection = Vector3.Transform(move, yawRotation);
        character.SetVelocity(stepDirection * speed);
        character.Orientation = yawRotation;

        // No jumping from a crouch: the jump key stands up instead (UpdateCrouch), and only a fully upright body jumps.
        var grounded = character.IsGrounded;
        var jumped = false;
        if (canMove && grounded && !crouched && crouchAmount <= 0f && Input.IsKeyPressed(Key(GameAction.Jump)))
        {
            character.Jump();
            GameAudio.Jump(SurfaceUnderFeet());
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
                             + new Vector3(0f, eyeHeight, 0f)
                             + Vector3.Transform(new Vector3(0f, 0f, -CameraForwardOffset), yawRotation);
            viewRotation = Quaternion.RotationYawPitchRoll(yaw, pitch + crouchNudgePitch, crouchNudgeRoll);
        }
        Entity.Transform.Position = cameraPosition;
        Entity.Transform.Rotation = viewRotation;
        EyePosition = cameraPosition;
        ViewRotation = viewRotation;

        UpdateBody(yawRotation, move, grounded, jumped, horizontalSpeed, dt);
        UpdateArms(cameraPosition, viewRotation, grounded, horizontalSpeed, lookDelta, dt);
    }

    /// <summary>
    /// Puts the player back at <see cref="SpawnPosition"/>, standing still and facing <see cref="SpawnYaw"/> (also ends the
    /// death state).
    /// </summary>
    public void Respawn()
    {
        IsDead = false;
        IsDeathAnimationDone = false;
        HandReleased = false;
        RemoveDeathProxies();
        deathTime = 0f;
        deathProgress = 0f;
        deathImpactTime = -1f;
        crouched = false;
        crouchCancelled = false;
        crouchToggled = false;
        eyeHeight = EyeHeight;
        crouchTime = 100f;
        crouchFraction = 0f;
        crouchAmount = crouchDepth = crouchVelocity = 0f;
        crouchNudgePitch = crouchNudgeRoll = crouchCarryPitch = crouchCarryRoll = 0f;
        crouchWalk = 0f;
        armsLag = 0f;
        ResizeCapsule(StandingHeight);
        character.Teleport(SpawnPosition);
        character.SetVelocity(Vector3.Zero);
        body.Transform.Position = SpawnPosition;
        lastBodyPosition = SpawnPosition;
        measuredSpeed = 0f;
        speedWindowTime = 0f;
        yaw = MathUtil.DegreesToRadians(SpawnYaw);
        pitch = 0f;
        jumpPhase = JumpPhase.None;
        airTime = 0f;
        legsYaw = 0f;
        sway = Vector2.Zero;
        bobWeight = 0f;
        ignoreMouseFrames = 2;
        if (bodyModelComponent != null) bodyModelComponent.Enabled = true;

        EyePosition = SpawnPosition + new Vector3(0f, EyeHeight, 0f);
        ViewRotation = Quaternion.RotationY(yaw);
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
        // From a crouch the knees are nearly down already: only a short drop onto them, no rising first.
        deathStartEyeHeight = eyeHeight;
        deathKneelEyeHeight = Math.Min(KneelEyeHeight, eyeHeight - CrouchKneelDrop);
        deathStartPosition = body.Transform.Position;
        deathGroundY = GroundUnder(deathStartPosition);
        // Dying in mid-air (a jump, stepping off a crate): the body falls onto the ground first (DeathAirLift).
        deathAirDrop = deathStartPosition.Y - (deathGroundY + GroundedFeetOffset);
        deathAirDrop = deathAirDrop > 0.03f ? deathAirDrop : 0f;
        deathStartPosition.Y -= deathAirDrop;
        deathCamera = EyePosition;
        deathProgress = 0f;
        deathImpactTime = -1f;
        toppleAngle = ToppleLeanAngle;
        toppleSpeed = 2f * ToppleLeanAngle / (DeathToppleStart - DeathLeanStart); // where the lean leaves off
        toppleClock = 0f;
        swayPhase1 = MathUtil.TwoPi * Hash01(deathSeed, 1);
        swayPhase2 = MathUtil.TwoPi * Hash01(deathSeed, 2);
        swayPhase3 = MathUtil.TwoPi * Hash01(deathSeed, 3);
        swayPhase4 = MathUtil.TwoPi * Hash01(deathSeed, 4);
        SetDeathProbes();
        AddDeathProxies();
        PlanFall();
    }

    // =====================================================================
    // Crouch
    // =====================================================================
    private const float CapsuleRadius = 0.35f;
    private const float StandingHeight = 1.85f;    // capsule height standing (same as the mannequin)
    private const float CrouchDownTime = 0.22f;    // eyes down to the bottom of the settle dip
    private const float CrouchSettleTime = 0.16f;  // back up out of the dip
    private const float CrouchDip = 0.025f;        // the knees absorb the drop
    private const float CrouchUpTime = 0.28f;
    private const float CrouchPushTime = 0.08f;    // the eyes sink a little as the legs push off
    private const float CrouchPushDip = 0.015f;
    private const float CrouchKneelDrop = 0.06f;   // dying while crouched: from the feet onto the knees

    /// <summary>Crouched capsule height: the standing one, lowered as much as the eyes.</summary>
    private float CrouchHeight => StandingHeight - Math.Max(EyeHeight - CrouchEyeHeight, 0f);

    /// <summary>Key bound to <paramref name="action"/>, or its default without <see cref="Options"/>.</summary>
    private Keys Key(GameAction action) => Options?.Key(action) ?? Controls.Actions[(int)action].Default;

    /// <summary>
    /// The crouch key: held down crouches and releasing it stands up, or, with <see cref="GameOptions.ToggleCrouch"/>,
    /// each press switches crouching on or off. The jump key stands up too. Keys are only read while the player can
    /// move, so pausing keeps the current state. Standing up waits for headroom. Moves the eyes along the get-down /
    /// get-up curves and sets the view nudges.
    /// </summary>
    private void UpdateCrouch(bool canMove, float dt)
    {
        if (canMove)
        {
            var crouchKey = Key(GameAction.Crouch);
            var jumpPressed = Input.IsKeyPressed(Key(GameAction.Jump));
            bool wantDown;
            if (Options?.ToggleCrouch == true)
            {
                if (Input.IsKeyPressed(crouchKey)) crouchToggled = !crouchToggled;
                else if (crouched && jumpPressed) crouchToggled = false;
                wantDown = crouchToggled;
            }
            else
            {
                crouchToggled = false;
                var held = Input.IsKeyDown(crouchKey);
                if (!held) crouchCancelled = false;
                else if (crouched && jumpPressed) crouchCancelled = true;
                wantDown = held && !crouchCancelled;
            }
            if (wantDown && !crouched) BeginCrouchTransition(true);
            else if (!wantDown && crouched && HasHeadroom()) BeginCrouchTransition(false);
        }

        crouchTime += dt;
        var previous = eyeHeight;
        eyeHeight = CrouchEyeHeightAt(crouchTime);
        crouchVelocity = (eyeHeight - previous) / dt;
        var span = Math.Max(EyeHeight - CrouchEyeHeight, 0.01f);
        crouchDepth = MathUtil.Clamp((EyeHeight - eyeHeight) / span, 0f, 1.2f);
        crouchAmount = Math.Min(crouchDepth, 1f);

        // View: going down, a slight tilt and the head nods as the knees absorb the drop; getting up, it dips with
        // the push-off and lifts as the body rises. What is left of the previous transition's nudge fades out.
        var t = crouchTime;
        var carry = 1f - Ramp(t, 0f, 0.15f);
        if (crouched)
        {
            crouchNudgePitch = -0.035f * crouchFraction * Pulse(t - crouchDuration * 0.75f, 0.08f);
            crouchNudgeRoll = 0.012f * crouchNudgeSide * crouchFraction * Hump(t, 0f, 0.5f);
        }
        else
        {
            crouchNudgePitch = crouchFraction * (-0.012f * Hump(t, 0f, 0.12f) + 0.015f * Hump(t, 0.07f, 0.4f));
            crouchNudgeRoll = 0.008f * crouchNudgeSide * crouchFraction * Hump(t, 0f, 0.45f);
        }
        crouchNudgePitch += carry * crouchCarryPitch;
        crouchNudgeRoll += carry * crouchCarryRoll;
    }

    /// <summary>Starts getting down or up from the current eye height (a reversal half way takes less time).</summary>
    private void BeginCrouchTransition(bool down)
    {
        crouchCarryPitch = crouchNudgePitch;
        crouchCarryRoll = crouchNudgeRoll;
        crouched = down;
        crouchFrom = eyeHeight;
        crouchTime = 0f;
        var span = Math.Max(EyeHeight - CrouchEyeHeight, 0.01f);
        crouchFraction = MathUtil.Clamp(Math.Abs((down ? CrouchEyeHeight : EyeHeight) - eyeHeight) / span, 0f, 1f);
        crouchDuration = (down ? CrouchDownTime : CrouchUpTime) * MathUtil.Lerp(0.4f, 1f, crouchFraction);
        crouchNudgeSide = -crouchNudgeSide;
        ResizeCapsule(down ? CrouchHeight : StandingHeight);
        GameAudio.Crouch(down, crouchFraction, SurfaceUnderFeet());
    }

    /// <summary>
    /// Eye height <paramref name="t"/> seconds into the current transition. Down: ease in-out to a couple of
    /// centimeters below the crouch height (the knees absorb the weight), then settle back up. Up: a short sink
    /// as the legs push off, then ease in-out to standing.
    /// </summary>
    private float CrouchEyeHeightAt(float t)
    {
        if (crouched)
        {
            var bottom = CrouchEyeHeight - CrouchDip * crouchFraction;
            if (t < crouchDuration) return MathUtil.Lerp(crouchFrom, bottom, MathUtil.SmoothStep(t / crouchDuration));
            return MathUtil.Lerp(bottom, CrouchEyeHeight, MathUtil.SmoothStep(Math.Min((t - crouchDuration) / CrouchSettleTime, 1f)));
        }
        var push = Math.Max(CrouchPushTime * crouchFraction, 1e-3f);
        var delay = 0.6f * push;
        var rise = MathUtil.SmoothStep(MathUtil.Clamp((t - delay) / Math.Max(crouchDuration - delay, 1e-3f), 0f, 1f));
        return MathUtil.Lerp(crouchFrom, EyeHeight, rise)
               - CrouchPushDip * crouchFraction * (float)Math.Sin(MathUtil.Pi * Math.Min(t / push, 1f));
    }

    /// <summary>True when the capsule can grow back to standing height: nothing static or dynamic overhead (the player's own capsule is ignored).</summary>
    private bool HasHeadroom()
    {
        var simulation = this.GetSimulation();
        if (simulation == null) return true;
        var feet = body.Transform.Position;
        var from = Matrix.Translation(feet + new Vector3(0f, CrouchHeight * 0.5f, 0f));
        var to = Matrix.Translation(feet + new Vector3(0f, StandingHeight - CapsuleRadius + 0.02f, 0f));
        return !simulation.ShapeSweep(headroomProbe, from, to, CollisionFilterGroups.DefaultFilter,
            ~CollisionFilterGroupFlags.CharacterFilter).Succeeded;
    }

    /// <summary>Capsule of <paramref name="height"/> meters standing on the entity origin (the feet).</summary>
    private void SetCapsuleShape(float height)
    {
        capsule.Length = Math.Max(height - 2f * CapsuleRadius, 0.01f);
        capsule.LocalOffset = new Vector3(0f, capsule.Length * 0.5f + CapsuleRadius, 0f);
    }

    /// <summary>
    /// Changes the capsule height at runtime, keeping the feet in place: ComposeShape rebuilds the collider shape and
    /// the kinematic character controller (keeping its velocity), then the physics transform is re-derived from the
    /// entity because the shape's center moved.
    /// </summary>
    private void ResizeCapsule(float height)
    {
        if (Math.Abs(capsule.Length - Math.Max(height - 2f * CapsuleRadius, 0.01f)) < 1e-4f) return;
        SetCapsuleShape(height);
        character.ComposeShape();
        character.UpdatePhysicsTransformation();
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
    private const float KneeCompressionTime = 0.05f;
    /// <summary>The player's position (the character controller's) standing on something, relative to its top (measured).</summary>
    private const float GroundedFeetOffset = -0.04f;

    // Planning the fall (PlanFall) and keeping out of things
    private const int FallPathSteps = 10;          // sweeps along the topple
    private const float ChestFraction = 0.55f;     // chest between the hips (0) and the eyes (1)
    private const float ChestProbeRadius = 0.13f;
    private const float ChestSweepEnd = 0.75f;     // of the topple; further down the torso lies along the floor
    private const float TorsoProbeRadius = 0.08f;  // lying: swept along the floor 1 cm above it
    private const float GazeReach = 1.2f;          // free view along the floor that counts
    private const float MaxHeadDrop = 0.9f;        // dying on a crate or stool: the head may slump this far over the edge
    private const float HeadDropPenalty = 0.4f;    // per meter: lying flat on the knees' floor is preferred
    private const float CameraSkin = 0.004f;       // gap kept between the camera's sphere and what it touches
    /// <summary>Death proxies (<see cref="AddDeathProxies"/>): models this close to the player (horizontally, meters) get one.</summary>
    private const float DeathProxyRange = 3f;
    private const float DeathProxyMaxSize = 4f;    // bigger models are the room's shell, which has colliders
    private const float DeathProxyMinThickness = 0.01f;
    /// <summary>Physics group of the death proxies; the dropped flashlight (Flashlight: CustomFilter2) collides with it.</summary>
    private const CollisionFilterGroups ProxyGroup = CollisionFilterGroups.CustomFilter3;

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
    private static readonly float[] FallAngles = { 0.25f, -0.45f, 0.6f, 0.95f, -0.9f, 1.3f };
    private static readonly float[] FallPreference = { 0.05f, 0.03f, 0f, -0.05f, -0.08f, -0.1f };
    /// <summary>How far the head may land from the hips (meters), tried from stretched out to curled up.</summary>
    private static readonly float[] FallReaches = { MaxFallReach, 0.58f, 0.45f, 0.33f, 0.22f };

    // Hands while dying (camera space)
    private static readonly Vector3 LeftClutch = new Vector3(-0.06f, -0.3f, -0.24f);   // on the chest
    private static readonly Vector3 RightHang = new Vector3(0.22f, -0.5f, -0.15f);
    private static readonly Vector3 LeftHang = new Vector3(-0.24f, -0.5f, -0.15f);
    private static readonly Vector3 RightShoulder = new Vector3(0.17f, -0.2f, 0f);
    private static readonly Vector3 LeftShoulder = new Vector3(-0.17f, -0.2f, 0f);
    private static readonly Vector3 LeftFingersRest = new Vector3(0.35f, -0.1f, -0.93f);
    private static readonly Vector3 LeftBackRest = new Vector3(-0.2f, 0.95f, 0.1f);    // back of the hand: up

    /// <summary>
    /// Picks where the body falls: to the left or right, sideways, diagonally forward or backwards, as far as walls and
    /// furniture allow, preferring a sideways fall with plenty of room and a free view along the floor. The path of the
    /// head and the chest and the torso lying on the floor are swept as spheres through the colliders and the death
    /// proxies (<see cref="AddDeathProxies"/>), and the head has to come to rest on the floor (the one the knees are on;
    /// from a crate or a stool it may slump over the edge down to the floor below), so the body never falls through a
    /// table, between shelf boards or onto the books on the floor. The head turns so the eyes end up looking along the
    /// floor towards the dropped flashlight. With no room anywhere the body curls up where the view is the most open
    /// (<see cref="MoveCamera"/> still keeps the eyes out of everything).
    /// </summary>
    private void PlanFall()
    {
        var yawRotation = Quaternion.RotationY(yaw);
        var right = Vector3.Transform(Vector3.UnitX, yawRotation);
        var forward = Vector3.Transform(-Vector3.UnitZ, yawRotation);
        var pivot = deathStartPosition + forward * KneelForward;
        var simulation = this.GetSimulation();
        var bestScore = float.MinValue;
        var bestReach = MaxFallReach;
        var bestDrop = 0f;
        for (var s = 0; s < 2; s++)
        {
            var side = s == 0 ? 1f : -1f;
            for (var a = 0; a < FallAngles.Length; a++)
            {
                var angle = FallAngles[a];
                var direction = right * (side * MathF.Cos(angle)) + forward * MathF.Sin(angle);
                var reach = MaxFallReach;
                var drop = 0f;
                var clear = simulation == null;
                if (simulation != null)
                {
                    foreach (var candidate in FallReaches)
                    {
                        reach = candidate;
                        if (clear = FallPathClear(simulation, pivot, direction, candidate, out drop)) break;
                    }
                    if (!clear) drop = 0f;
                }

                // Turn the head towards the flashlight (positive yaw = left), most of the way.
                var toFlashlight = deathStartPosition + forward * DroppedFlashlightDistance - (pivot + direction * reach);
                var turn = 0.7f * MathF.Atan2(-Vector3.Dot(toFlashlight, right), Vector3.Dot(toFlashlight, forward));
                var score = (clear ? reach - HeadDropPenalty * drop : -10f) + FallPreference[a] + 0.06f * Hash01(deathSeed, 10 + s * FallAngles.Length + a);
                if (simulation != null)
                {
                    // Lying with the face against something hides everything.
                    var eyes = pivot + direction * reach + new Vector3(0f, deadEyeHeight - drop, 0f);
                    var gaze = Vector3.Transform(-Vector3.UnitZ, Quaternion.RotationY(yaw + turn));
                    var hit = simulation.Raycast(eyes, eyes + gaze * GazeReach, CollisionFilterGroups.DefaultFilter, ContactFilter);
                    score += 0.3f * (hit.Succeeded ? hit.HitFraction : 1f);
                }
                if (score <= bestScore) continue;
                bestScore = score;
                bestReach = reach;
                bestDrop = drop;
                deathSide = side;
                deathForwardness = MathF.Sin(angle);
                deathFallDirection = direction;
                deathYawTurn = turn;
            }
        }
        // The eyes end up bestDrop lower than on the knees' floor: past horizontal when slumping over an edge.
        deathFallAngle = MathF.Atan2(bestReach, deadEyeHeight - bestDrop - LyingHipsHeight);
        deathLyingRadius = new Vector2(bestReach, deadEyeHeight - bestDrop - LyingHipsHeight).Length();
    }

    /// <summary>
    /// True when the body can topple from its knees until the head lies <paramref name="reach"/> meters from the hips:
    /// the head rests on a floor there (the knees' one, or up to <see cref="MaxHeadDrop"/> lower: <paramref name="drop"/>),
    /// the head (with room for the camera) and the chest sweep through free space, and nothing lies on the floor under
    /// the torso.
    /// </summary>
    private bool FallPathClear(Simulation simulation, Vector3 pivot, Vector3 direction, float reach, out float drop)
    {
        drop = 0f;
        var up = Vector3.UnitY;
        var rest = pivot + direction * reach;
        var support = simulation.Raycast(new Vector3(rest.X, deathGroundY + 0.3f, rest.Z), new Vector3(rest.X, deathGroundY - MaxHeadDrop - 0.1f, rest.Z),
            CollisionFilterGroups.DefaultFilter, ContactFilter);
        if (!support.Succeeded) return false;
        drop = deathGroundY - support.Point.Y;
        if (drop < -0.03f || drop > MaxHeadDrop) return false; // on something (a book stack), or nothing near below
        if (drop < 0.03f) drop = 0f;                          // the same floor (a rug)

        // Lying along the floor from the hips to the head: nothing taller than a centimeter in the way (over an edge,
        // the part above the knees' floor).
        var low = new Vector3(0f, deathGroundY + TorsoProbeRadius + 0.01f, 0f);
        var hipsOnFloor = new Vector3(pivot.X, 0f, pivot.Z) + low;
        var headOnFloor = new Vector3(rest.X, 0f, rest.Z) + low;
        if (Swept(simulation, torsoProbe, hipsOnFloor - direction * 0.1f, headOnFloor + direction * 0.05f)) return false;

        var rise = deadEyeHeight - drop - LyingHipsHeight;
        var fallAngle = MathF.Atan2(reach, rise);
        var lyingRadius = new Vector2(reach, rise).Length();
        const float kneelRadius = KneelEyeHeight - KneelHipsHeight - SlumpDepth;
        Vector3 head = default, chest = default;
        for (var i = 0; i <= FallPathSteps; i++)
        {
            var q = (float)i / FallPathSteps;
            var angle = q * fallAngle;
            var hips = pivot + up * MathUtil.Lerp(KneelHipsHeight, LyingHipsHeight, q);
            var along = (up * MathF.Cos(angle) + direction * MathF.Sin(angle)) * MathUtil.Lerp(kneelRadius, lyingRadius, q);
            var nextHead = hips + along;
            var nextChest = hips + along * ChestFraction;
            if (i > 0)
            {
                if (Swept(simulation, headProbe, head, nextHead)) return false;
                // The chest only down to where the torso lies along the floor (checked below)
                if (q <= ChestSweepEnd && Swept(simulation, chestProbe, chest, nextChest)) return false;
            }
            head = nextHead;
            chest = nextChest;
        }
        return true;
    }

    private static bool Swept(Simulation simulation, ColliderShape probe, Vector3 from, Vector3 to)
        => simulation.ShapeSweep(probe, Matrix.Translation(from), Matrix.Translation(to), CollisionFilterGroups.DefaultFilter, ContactFilter).Succeeded;

    /// <summary>
    /// Moves the eyes towards <paramref name="target"/> from where they were last frame, sweeping a sphere a little wider
    /// than the near clip plane's corners: blocked by a wall or a prop, the eyes stop just short of it and slide along it,
    /// so the view never cuts into anything. Starts at the standing eyes, which are always clear.
    /// </summary>
    private Vector3 MoveCamera(Vector3 target)
    {
        var simulation = this.GetSimulation();
        return deathCamera = simulation == null || cameraProbe == null ? target : SweepSlide(simulation, cameraProbe, deathCamera, target);
    }

    /// <summary>
    /// Sweeps <paramref name="probe"/> from <paramref name="from"/> (free space) towards <paramref name="target"/>: where
    /// it meets something it stops just short and slides along the surface for the rest of the way. Returns where it ends.
    /// </summary>
    private static Vector3 SweepSlide(Simulation simulation, ColliderShape probe, Vector3 from, Vector3 target)
    {
        var position = from;
        for (var i = 0; i < 3; i++)
        {
            var move = target - position;
            var length = move.Length();
            if (length < 1e-5f) break;
            var hit = simulation.ShapeSweep(probe, Matrix.Translation(position), Matrix.Translation(target),
                CollisionFilterGroups.DefaultFilter, ContactFilter);
            if (!hit.Succeeded)
            {
                position = target;
                break;
            }
            var direction = move / length;
            var normal = hit.Normal;
            if (Vector3.Dot(normal, direction) > 0f) normal = -normal;
            position += direction * (hit.HitFraction * length) + normal * CameraSkin;
            // The rest of the way along the surface
            var rest = target - position;
            target = position + rest - normal * Math.Min(Vector3.Dot(rest, normal), 0f);
        }
        return position;
    }

    /// <summary>
    /// Most small props (books, bottles, boxes, bowls, coats, rugs...) have no colliders, so the falling head, the hands
    /// and the dropped flashlight would go right into them. While dying, every model within <see cref="DeathProxyRange"/>
    /// of the player without solid colliders of its own gets a static box collider around its model bounds, turned with
    /// it ("death proxies", in <see cref="ProxyGroup"/>: the fall's sweeps and the dropped flashlight hit them, the player's
    /// capsule never does). Models the player stands in (a coat he brushes against) get none, so the eyes never start
    /// inside one, and neither does the <see cref="FloatingEye"/>. Removed by <see cref="Respawn"/>.
    /// </summary>
    private void AddDeathProxies()
    {
        var scene = SceneSystem.SceneInstance?.RootScene;
        if (scene == null || this.GetSimulation() == null) return;
        AddDeathProxies(scene);
        foreach (var proxy in deathProxies) Entity.Scene.Entities.Add(proxy);
    }

    private void AddDeathProxies(Scene scene)
    {
        foreach (var entity in scene.Entities) AddDeathProxies(entity);
        foreach (var child in scene.Children) AddDeathProxies(child);
    }

    private void AddDeathProxies(Entity entity)
    {
        if (entity == bodyModelEntity || entity == armsEntity || entity == flashlightScript?.ModelRoot || entity.Get<FloatingEye>() != null) return;
        if (entity.Get<ModelComponent>() is { Enabled: true, Model: { } model } && !HasSolidCollider(entity))
            AddDeathProxy(entity, model.BoundingBox);
        foreach (var child in entity.Transform.Children) AddDeathProxies(child.Entity);
    }

    private static bool HasSolidCollider(Entity entity)
    {
        foreach (var component in entity.Components)
            if (component is PhysicsComponent and not PhysicsTriggerComponentBase { IsTrigger: true }) return true;
        return false;
    }

    private void AddDeathProxy(Entity entity, BoundingBox bounds)
    {
        var extent = bounds.Maximum - bounds.Minimum;
        if (!(extent.X >= 0f && extent.Y >= 0f && extent.Z >= 0f)) return; // no bounds
        entity.Transform.WorldMatrix.Decompose(out var scale, out Quaternion rotation, out var position);
        scale = new Vector3(Math.Abs(scale.X), Math.Abs(scale.Y), Math.Abs(scale.Z));
        var size = extent * scale;
        if (Math.Max(size.X, Math.Max(size.Y, size.Z)) > DeathProxyMaxSize) return; // room shell (has colliders)
        size = Vector3.Max(size, new Vector3(DeathProxyMinThickness));
        var offset = bounds.Center * scale;

        // World bounds of the turned box
        var center = position + Vector3.Transform(offset, rotation);
        var half = Abs(Vector3.Transform(new Vector3(size.X * 0.5f, 0f, 0f), rotation))
                   + Abs(Vector3.Transform(new Vector3(0f, size.Y * 0.5f, 0f), rotation))
                   + Abs(Vector3.Transform(new Vector3(0f, 0f, size.Z * 0.5f), rotation));
        var start = deathStartPosition;
        var dx = Math.Max(Math.Max(center.X - half.X - start.X, start.X - center.X - half.X), 0f);
        var dz = Math.Max(Math.Max(center.Z - half.Z - start.Z, start.Z - center.Z - half.Z), 0f);
        var distance = dx * dx + dz * dz;
        if (distance > DeathProxyRange * DeathProxyRange) return;
        // In the player's own space (above the feet, up to over the head)
        if (distance < CapsuleRadius * CapsuleRadius && center.Y + half.Y > start.Y + 0.08f && center.Y - half.Y < deathCamera.Y + 0.2f)
            return;

        var proxy = new Entity("Death Proxy") { Transform = { Position = position, Rotation = rotation } };
        var collider = new StaticColliderComponent
        {
            CollisionGroup = ProxyGroup,
            CanCollideWith = CollisionFilterGroupFlags.DefaultFilter | CollisionFilterGroupFlags.CustomFilter2, // queries, the dropped flashlight
        };
        collider.ColliderShapes.Add(new BoxColliderShapeDesc { Size = size, LocalOffset = offset });
        proxy.Add(collider);
        deathProxies.Add(proxy);
    }

    private void RemoveDeathProxies()
    {
        foreach (var proxy in deathProxies) proxy.Scene = null;
        deathProxies.Clear();
    }

    private static Vector3 Abs(Vector3 v) => new Vector3(Math.Abs(v.X), Math.Abs(v.Y), Math.Abs(v.Z));

    /// <summary>
    /// The death sweeps' shapes: the camera's (the near clip plane's corners plus a little; wider fields of view and
    /// screens need more) and, planning the fall, a little more room around the head, the chest and the torso.
    /// </summary>
    private void SetDeathProbes()
    {
        var near = viewCamera?.NearClipPlane ?? 0.05f;
        var tan = MathF.Tan(MathUtil.DegreesToRadians(viewCamera?.VerticalFieldOfView ?? FieldOfView) * 0.5f);
        var backBuffer = GraphicsDevice?.Presenter?.BackBuffer;
        var aspect = backBuffer != null && backBuffer.Height > 0 ? (float)backBuffer.Width / backBuffer.Height : 16f / 9f;
        var radius = near * MathF.Sqrt(1f + tan * tan * (1f + aspect * aspect)) + 0.012f;
        if (cameraProbe == null || Math.Abs(cameraProbe.Radius - radius) > 1e-4f)
        {
            cameraProbe?.Dispose();
            headProbe?.Dispose();
            cameraProbe = new SphereColliderShape(false, radius);
            headProbe = new SphereColliderShape(false, radius + 0.02f);
        }
        // Lying, the eyes stay clear of the floor with the head's sweep.
        deadEyeHeight = Math.Max(DeadEyeHeight, deathGroundY - deathStartPosition.Y + headProbe.Radius + 0.02f);
    }

    /// <summary>Height of the floor (or whatever the player stands on) under the feet.</summary>
    private float GroundUnder(Vector3 feet)
    {
        var simulation = this.GetSimulation();
        if (simulation == null) return feet.Y - GroundedFeetOffset;
        var hit = simulation.Raycast(feet + new Vector3(0f, 0.3f, 0f), feet - new Vector3(0f, 1.5f, 0f), CollisionFilterGroups.DefaultFilter, ContactFilter);
        return hit.Succeeded ? hit.Point.Y : feet.Y - GroundedFeetOffset;
    }

    /// <summary>How far above <see cref="deathStartPosition"/> the body still is at <paramref name="t"/> s after dying in mid-air (falling from rest).</summary>
    private float DeathAirLift(float t)
    {
        if (deathAirDrop <= 0f) return 0f;
        var fallTime = MathF.Sqrt(2f * deathAirDrop / -character.Gravity.Y);
        return t >= fallTime ? 0f : deathAirDrop * (1f - Square(t / fallTime));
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
        if (t - dt < DeathKneelTime && t >= DeathKneelTime)
            GameAudio.KneesHitFloor((deathStartEyeHeight - deathKneelEyeHeight) / (EyeHeight - KneelEyeHeight));
        if (t - dt < DeathLeanStart && t >= DeathLeanStart) GameAudio.BodyTopples();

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
                GameAudio.BodyHitsFloor();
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
        // the landing), then the torso swings down about the hips. From a crouch the knees barely sag and the drop
        // onto them is short.
        var sag = SagDepth * MathUtil.Clamp((deathStartEyeHeight - deathKneelEyeHeight) / (EyeHeight - KneelEyeHeight), 0f, 1f);
        var drop = deathStartEyeHeight - sag - deathKneelEyeHeight;
        float height, radius = 0f;
        if (t < DeathKneelTime)
        {
            var u = MathUtil.Clamp((t - DeathBuckleStart) / (DeathKneelTime - DeathBuckleStart), 0f, 1f);
            height = deathStartEyeHeight - 0.05f * Pulse(t, 0.07f) - sag * Ramp(t, 0.2f, DeathBuckleStart - 0.2f) - drop * u * u;
        }
        else
        {
            var kneelSpeed = 2f * drop / (DeathKneelTime - DeathBuckleStart);
            var compression = 0.7f * kneelSpeed * KneeCompressionTime / (float)Math.E; // keeps most of the landing speed
            radius = MathUtil.Lerp(deathKneelEyeHeight - KneelHipsHeight - SlumpDepth * Ramp(t, DeathKneelTime, 0.8f), deathLyingRadius, q);
            height = MathUtil.Lerp(KneelHipsHeight, LyingHipsHeight, q) + radius * (float)Math.Cos(angle)
                     - compression * Pulse(t - DeathKneelTime, KneeCompressionTime);
        }
        if (s >= 0f) height += -0.018f * Pulse(s, 0.03f) + 0.004f * breath;
        height += DeathAirLift(t);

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
        cameraPosition = MoveCamera(eyes);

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

    /// <summary>Smooth bump: 0 before <paramref name="start"/>, up to 1 half way through <paramref name="duration"/>, back to 0 at the end.</summary>
    private static float Hump(float t, float start, float duration)
    {
        var u = (t - start) / duration;
        return u <= 0f || u >= 1f ? 0f : Square((float)Math.Sin(MathUtil.Pi * u));
    }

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

        // The model faces +Z: turn it 180 degrees, then by the player's yaw. It stands behind the eyes, less with
        // something right behind the player.
        var back = Vector3.Transform(new Vector3(0f, 0f, UpdateLegsBack(yawRotation, dt)), yawRotation);
        bodyModelEntity.Transform.Position = (IsDead ? deathStartPosition + new Vector3(0f, DeathAirLift(deathTime), 0f) : body.Transform.Position) + back;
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

        // Crouch walk (posed in ApplyBodyPose): one cycle per CrouchStride meters, reversed walking backwards.
        var crouchMoving = crouchAmount > 0f && grounded && horizontalSpeed > 0.15f && !IsDead;
        crouchWalk = MathUtil.Lerp(crouchWalk, crouchMoving ? 1f : 0f, MathUtil.Clamp(dt * 8f, 0f, 1f));
        var crouchStep = Math.Floor(crouchWalkPhase * 2f); // a foot comes down at 0 and 0.5
        if (crouchMoving) crouchWalkPhase += direction * dt * horizontalSpeed / CrouchStride;
        var crouchStepNow = Math.Floor(crouchWalkPhase * 2f);
        if (crouchMoving && crouchAmount >= 0.5f && crouchStepNow != crouchStep)
            Step(horizontalSpeed, crouchStepNow % 2 != 0 ? 1f : -1f, CrouchFootSpread);
        crouchWalkPhase -= (float)Math.Floor(crouchWalkPhase);
    }

    private void EnterJumpPhase(JumpPhase phase)
    {
        jumpPhase = phase;
        jumpPhaseTime = 0f;
        if (phase == JumpPhase.Land) GameAudio.Land(SurfaceUnderFeet());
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

    // Where a foot comes down, from the middle of the body (meters). Kept inside the capsule, so it is never in a wall.
    private const float StepAhead = 0.2f;
    private const float StepSpread = 0.1f;
    /// <summary>The ground is looked for this far (meters) above and below the feet: enough for a foot further up or down the stairs, less than the height of a seat.</summary>
    private const float StepReach = 0.2f;

    /// <summary>The right (<paramref name="side"/> 1) or left (-1) foot comes down, <paramref name="spread"/> meters beside the middle.</summary>
    private void Step(float speed, float side, float spread)
    {
        var foot = stepDirection * StepAhead + Vector3.Transform(new Vector3(side * spread, 0f, 0f), character.Orientation);
        GameAudio.Footstep(speed, crouchAmount, SurfaceAt(foot), side);
    }

    /// <summary>What the player stands on with both feet.</summary>
    private FloorSurface SurfaceUnderFeet() => SurfaceAt(Vector3.Zero);

    /// <summary>
    /// The surface under a foot <paramref name="offset"/> from the middle of the body. A foot over an edge is in the air:
    /// then it is the surface the body rests on.
    /// </summary>
    private FloorSurface SurfaceAt(Vector3 offset)
    {
        var simulation = this.GetSimulation();
        var feet = body.Transform.Position;
        var foot = feet + offset;
        var reach = new Vector3(0f, StepReach, 0f);
        var hit = simulation.Raycast(foot + reach, foot - reach, CollisionFilterGroups.DefaultFilter, ContactFilter);
        if (!hit.Succeeded)
        {
            var middle = feet + new Vector3(0f, CapsuleRadius, 0f); // of the capsule's round lower end
            hit = simulation.ShapeSweep(headroomProbe, Matrix.Translation(middle + reach), Matrix.Translation(middle - reach),
                CollisionFilterGroups.DefaultFilter, ContactFilter);
        }
        return hit.Succeeded ? StepSurface.At(hit.Collider.Entity, hit.Point) : StepSurface.Default;
    }

    /// <summary>
    /// Runs after the leg animations were applied, before the bone matrices are computed. Keeps the hips at standing
    /// height during jumps, and poses the crouch blended in by the crouch amount: pelvis lowered and brought forward
    /// towards the eyes, knees bent forward and a little out, feet flat (two-bone IK per leg), with a procedural crouch-walk
    /// cycle whose swinging knee rises and falls in front.
    /// </summary>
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

        if (leftLeg == null) return;
        var nodes = skeleton.Nodes;
        var transforms = skeleton.NodeTransformations;
        var ms = bodyModelSpace;

        // Flat-foot reference from the idle pose, once its clip has been applied.
        if (!flatFeetKnown)
        {
            if (++bodyPoseFrames < 3 || (bodyLayers[BIdle].Playing?.Weight ?? 1f) < 0.999f) return;
            ComputeModelSpace(nodes, transforms, ms);
            CaptureFlatFoot(leftLeg, transforms, ms);
            CaptureFlatFoot(rightLeg, transforms, ms);
            flatFeetKnown = true;
        }
        var weight = crouchAmount;
        if (weight <= 0f) return;

        ComputeModelSpace(nodes, transforms, ms);

        // Pelvis: follows the eyes down (the settle dip included); walking, it drives forward under the eyes (the
        // swinging knee comes up in front) and rocks over the planted foot. Looking down bends the head and back
        // forward over the knees, which leaves the pelvis further behind the eyes (the legs never fill the view).
        var walk = crouchWalk;
        var cycle = MathUtil.TwoPi * crouchWalkPhase;
        var sin = (float)Math.Sin(cycle);
        var lookDown = Ramp(-pitch, 0.35f, 0.9f);
        var pelvis = new Vector3(
            0.012f * walk * sin,
            CrouchPelvisHeight - 0.015f * walk * (0.5f + 0.5f * (float)Math.Cos(2f * cycle)),
            BodyBackOffset / BodyScale - CrouchPelvisBack + CrouchWalkDrive * walk - CrouchLookDownBack * lookDown);
        hub.Transform.Position = Vector3.Lerp(hub.Transform.Position, pelvis, crouchDepth);
        var pelvisRotation = HubNeutral * Matrix.RotationX(CrouchPelvisTilt) * Matrix.RotationY(0.07f * walk * sin);
        hub.Transform.Rotation = Quaternion.Slerp(hub.Transform.Rotation, Quaternion.RotationMatrix(pelvisRotation), weight);
        ms[bodyHub] = LocalMatrix(hub.Transform) * ms[nodes[bodyHub].ParentIndex];

        PoseCrouchLeg(transforms, nodes, ms, leftLeg, crouchWalkPhase, weight, walk, pelvis.Z);
        PoseCrouchLeg(transforms, nodes, ms, rightLeg, crouchWalkPhase + 0.5f, weight, walk, pelvis.Z);
    }

    // Crouch pose of the legs, model space of the legs (+Z forward, +X the body's left), meters
    private const float CrouchPelvisHeight = 0.52f;
    private const float CrouchPelvisBack = 0.3f;    // pelvis behind the eyes: looking down shows the knees and thighs, not the hips
    private const float CrouchPelvisTilt = -0.55f;  // radians, negative tucks the pelvis under
    private const float CrouchWalkDrive = 0.15f;    // the pelvis moves forward this much while crouch-walking
    private const float CrouchLookDownBack = 0.11f; // and back this much looking straight down
    private const float CrouchFootForward = 0.18f;  // ankles ahead of the pelvis
    private const float CrouchFootSpread = 0.21f;   // ankles either side of the middle
    private const float CrouchToeOut = 0.25f;       // radians
    private const float CrouchKneeOut = 0.5f;       // the knees point forward and this much outward
    private const float CrouchStride = 1.2f;        // meters per crouch-walk cycle (two steps)
    private const float CrouchStance = 0.55f;       // share of the cycle a foot is planted
    private const float CrouchStepLift = 0.15f;
    private const float FootBallDistance = 0.1f;    // ankle to the ball of the foot (the heel rises around it)

    /// <summary>Pelvis rotation (model space) upright and facing forward: CAT hub +X up, +Y forward.</summary>
    private static readonly Matrix HubNeutral = Axes(Vector3.UnitY, Vector3.UnitZ, Vector3.UnitX);

    private static void CaptureFlatFoot(LegChain leg, ModelNodeTransformation[] transforms, Matrix[] ms)
    {
        var rotation = RotationOnly(ms[leg.Ankle]);
        var forward = Row(rotation, 1); // CAT foot: +Y runs along the foot
        leg.FlatFoot = rotation * Matrix.RotationY(-(float)Math.Atan2(forward.X, forward.Z));
        leg.AnkleHeight = ms[leg.Ankle].TranslationVector.Y;
        if (leg.Toe >= 0) leg.ToeRest = transforms[leg.Toe].Transform.Rotation;
    }

    /// <summary>
    /// One crouched leg at <paramref name="phase"/> of the crouch-walk cycle: planted and sliding back (the heel
    /// peeling off at the end), then swinging forward with the knee rising. Blended with the animated leg by
    /// <paramref name="weight"/>; the cycle fades in with <paramref name="walk"/>.
    /// </summary>
    private static void PoseCrouchLeg(ModelNodeTransformation[] transforms, ModelNodeDefinition[] nodes, Matrix[] ms, LegChain leg,
        float phase, float weight, float walk, float pelvisZ)
    {
        phase -= (float)Math.Floor(phase);
        var half = 0.5f * CrouchStance * CrouchStride;
        float step, lift, toeDown;
        if (phase < CrouchStance)
        {
            var s = phase / CrouchStance;
            step = half * (1f - 2f * s);
            toeDown = 0.45f * Ramp(s, 0.65f, 0.35f);
            lift = FootBallDistance * (float)Math.Sin(toeDown);
        }
        else
        {
            var s = (phase - CrouchStance) / (1f - CrouchStance);
            step = half * (2f * MathUtil.SmoothStep(s) - 1f);
            lift = CrouchStepLift * (float)Math.Sin(MathUtil.Pi * s);
            toeDown = 0.45f * Square(1f - s);
        }
        var ankle = new Vector3(leg.Side * CrouchFootSpread, leg.AnkleHeight + walk * lift, pelvisZ + CrouchFootForward + walk * step);
        var foot = leg.FlatFoot * Matrix.RotationX(walk * toeDown) * Matrix.RotationY(leg.Side * CrouchToeOut);
        var pole = Vector3.Normalize(new Vector3(leg.Side * CrouchKneeOut, 0f, 1f));

        if (weight < 1f)
        {
            // Blend from the animated leg: its ankle, foot rotation and knee direction.
            var hip = ms[leg.Thigh].TranslationVector;
            var animAnkle = ms[leg.Ankle].TranslationVector;
            var axis = Vector3.Normalize(animAnkle - hip);
            var bend = ms[leg.Shin].TranslationVector - hip;
            bend -= axis * Vector3.Dot(bend, axis);
            if (bend.LengthSquared() > 1e-6f) pole = Vector3.Normalize(Vector3.Lerp(Vector3.Normalize(bend), pole, weight));
            ankle = Vector3.Lerp(animAnkle, ankle, weight);
            foot = Matrix.RotationQuaternion(Quaternion.Slerp(Quaternion.RotationMatrix(RotationOnly(ms[leg.Ankle])), Quaternion.RotationMatrix(foot), weight));
        }
        if (leg.Toe >= 0) transforms[leg.Toe].Transform.Rotation = Quaternion.Slerp(transforms[leg.Toe].Transform.Rotation, leg.ToeRest, weight);
        SolveLeg(transforms, nodes, ms, leg, ankle, pole, foot);
    }

    /// <summary>
    /// Two-bone IK: hip -> knee -> ankle, the knee bending towards <paramref name="pole"/>, then the foot rotation.
    /// CAT rig leg bones point along local +X, local +Y towards the front of the knee, the knee hinge is local Z.
    /// Expects the pelvis model-space matrix to be up to date.
    /// </summary>
    private static void SolveLeg(ModelNodeTransformation[] transforms, ModelNodeDefinition[] nodes, Matrix[] ms, LegChain leg,
        Vector3 ankle, Vector3 pole, Matrix foot)
    {
        ms[leg.Thigh] = LocalMatrix(transforms[leg.Thigh].Transform) * ms[nodes[leg.Thigh].ParentIndex];
        transforms[leg.Shin].Transform.Position = nodes[leg.Shin].Transform.Position;
        transforms[leg.Ankle].Transform.Position = nodes[leg.Ankle].Transform.Position;
        var upperLength = nodes[leg.Shin].Transform.Position.Length();
        var lowerLength = nodes[leg.Ankle].Transform.Position.Length();
        var hip = ms[leg.Thigh].TranslationVector;

        var toAnkle = ankle - hip;
        var distance = toAnkle.Length();
        var reach = MathUtil.Clamp(distance, Math.Abs(upperLength - lowerLength) + 0.01f, (upperLength + lowerLength) * 0.999f);
        var along = distance > 1e-5f ? toAnkle / distance : -Vector3.UnitY;
        ankle = hip + along * reach;

        pole -= along * Vector3.Dot(pole, along);
        if (pole.LengthSquared() < 1e-8f) pole = Vector3.UnitZ;
        pole.Normalize();
        var cosA = MathUtil.Clamp((upperLength * upperLength + reach * reach - lowerLength * lowerLength) / (2f * upperLength * reach), -1f, 1f);
        var sinA = (float)Math.Sqrt(1f - cosA * cosA);
        var knee = hip + upperLength * (cosA * along + sinA * pole);

        var hinge = Vector3.Normalize(Vector3.Cross(along, pole));
        var thighX = Vector3.Normalize(knee - hip);
        SetWorldRotation(transforms, nodes, ms, leg.Thigh, Axes(thighX, Vector3.Cross(hinge, thighX), hinge));
        var shinX = Vector3.Normalize(ankle - knee);
        SetWorldRotation(transforms, nodes, ms, leg.Shin, Axes(shinX, Vector3.Cross(hinge, shinX), hinge));
        SetWorldRotation(transforms, nodes, ms, leg.Ankle, foot);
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

        // Procedural bob (steps) and sway (lags behind mouse look). Crouched: smaller, at the crouch-walk step rate.
        var crouch = crouchAmount;
        var bobTarget = moving ? MathUtil.Clamp(horizontalSpeed / WalkSpeed, 0f, 1.6f) * MathUtil.Lerp(1f, 0.7f, crouch) : 0f;
        bobWeight = MathUtil.Lerp(bobWeight, bobTarget, MathUtil.Clamp(dt * 6f, 0f, 1f));
        var stepRate = MathUtil.Lerp(MathUtil.Clamp(horizontalSpeed / 2.4f, 0.6f, 1.6f), horizontalSpeed / CrouchStride, crouch);
        var step = Math.Floor(bobPhase / MathUtil.Pi); // the bob is lowest, a foot comes down, at every multiple of pi
        bobPhase += dt * MathUtil.TwoPi * (moving ? stepRate : 1f);
        var stepNow = Math.Floor(bobPhase / MathUtil.Pi);
        if (moving && crouch < 0.5f && stepNow != step) // the body then swings over that foot: right after even multiples
            Step(horizontalSpeed, stepNow % 2 == 0 ? 1f : -1f, StepSpread);
        if (bobPhase > MathUtil.TwoPi * 100f) bobPhase -= MathUtil.TwoPi * 100f;
        breathTime += dt;

        var targetSway = new Vector2(MathUtil.Clamp(lookDelta.X * 0.6f, -0.03f, 0.03f), MathUtil.Clamp(lookDelta.Y * 0.6f, -0.03f, 0.03f));
        sway = Vector2.Lerp(sway, targetSway, MathUtil.Clamp(dt * 8f, 0f, 1f));

        // Weight: the hands lag behind as the body drops or rises, and sit a little lower and closer while crouched.
        armsLag = MathUtil.Lerp(armsLag, IsDead ? 0f : MathUtil.Clamp(-crouchVelocity * 0.01f, -0.03f, 0.03f), MathUtil.Clamp(dt * 12f, 0f, 1f));

        var bobAmount = bobWeight * ArmsBobAmount;
        var bob = new Vector3(
            (float)Math.Sin(bobPhase) * 0.012f * bobAmount - sway.X,
            -(float)Math.Abs(Math.Cos(bobPhase)) * 0.014f * bobAmount + (float)Math.Sin(breathTime * 1.7f) * 0.003f - sway.Y
            + armsLag - 0.012f * crouch,
            0.015f * crouch);

        // Hand targets: resting, or driven by the death fall
        rightHandTarget = RightHandPosition;
        leftHandTarget = LeftHandPosition;
        leftFingers = LeftFingersRest;
        leftBack = LeftBackRest;
        rightLimp = 0f;
        gripOpen = 0f;
        if (IsDead) UpdateDeathArms(cameraPosition, viewRotation);

        UpdateHandContacts(cameraPosition, viewRotation, bob, dt);

        armsBob = bob;
        PoseRightPalm();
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

        // Right hand: the palm posed in PoseRightPalm, holding the flashlight.
        var grip = rightGripModel + clipBob;
        var wrist = grip - GripPoint.X * Row(rightPalm, 0) - GripPoint.Y * Row(rightPalm, 1) - GripPoint.Z * Row(rightPalm, 2);
        SolveArm(transforms, nodes, ms, rightArm, wrist,
            ToModelDirection(new Vector3(0.65f, -0.35f, 0.9f)),     // elbow hint: down, out and back
            rightPalm);
        armsClipBob = clipBob;
        armsPosed = true;
        PoseRightFingers(transforms, nodes, ms);

        // Left hand: relaxed at the lower left, palm down (moved while dying, flat against walls and furniture).
        SolveArm(transforms, nodes, ms, leftArm,
            ToModel(leftHandTarget - ArmsOffset) + clipBob,
            ToModelDirection(new Vector3(-0.65f, -0.35f, 0.9f)),
            PalmRotation(ToModelDirection(leftFingers), ToModelDirection(leftBack)));

        ComputeModelSpace(nodes, transforms, ms);
    }

    /// <summary>
    /// Right hand: palm up under the flashlight. The barrel lies diagonally in the palm (GripDirection), the fingers
    /// curl up around it from below, the thumb rests along its side; lens in front of the fingers, tail cap towards
    /// the heel of the hand. The palm is turned so the barrel points at the aim point (tilted where the flashlight
    /// presses against something) and the back of the hand faces down and out. For both palms +X points along the
    /// fingers and +Y out of the back of the hand. Posed when the script updates, so
    /// <see cref="TryGetRightHandAnchorPose"/> has this frame's pose before the arms are drawn.
    /// </summary>
    private void PoseRightPalm()
    {
        var gripCam = rightHandTarget - ArmsOffset;
        var aimDistance = Math.Max(flashlightScript?.AimDistance ?? 4f, 0.5f);
        var aimCam = new Vector3(0f, 0f, -aimDistance) - ArmsOffset - armsBob;
        var barrel = ToModelDirection(Vector3.Transform(aimCam - gripCam, rightBarrelTilt));
        var backOfHand = ToModelDirection(RightHandBackDirection);
        backOfHand = Vector3.Normalize(backOfHand - barrel * Vector3.Dot(backOfHand, barrel));
        var side = Vector3.Cross(barrel, backOfHand);
        // Palm axes with cos(a) * X - sin(a) * Z = barrel (GripDirection in palm space) and Y = backOfHand.
        var cosA = GripDirection.X;
        var sinA = -GripDirection.Z;
        rightPalm = Axes(cosA * barrel + sinA * side, backOfHand, -sinA * barrel + cosA * side);
        if (rightLimp > 0f) // let go of the flashlight: the palm goes limp
            rightPalm = Matrix.RotationQuaternion(Quaternion.Slerp(Quaternion.RotationMatrix(rightPalm),
                Quaternion.RotationMatrix(PalmRotation(ToModelDirection(rightLimpFingers), ToModelDirection(rightLimpBack))), rightLimp));
        rightGripModel = ToModel(gripCam);
    }

    /// <summary>
    /// This frame's pose of <see cref="RightHandAnchor"/> relative to the arms entity (the anchor's own transform is
    /// only updated when the frame is drawn, a frame late for scripts). False until the arms have been posed once.
    /// </summary>
    internal bool TryGetRightHandAnchorPose(out Matrix pose)
    {
        if (!armsPosed)
        {
            pose = default;
            return false;
        }
        pose = Matrix.RotationQuaternion(palmLink.Transform.Rotation) * rightPalm;
        pose.TranslationVector = rightGripModel + armsClipBob;
        return true;
    }

    // =====================================================================
    // Contact: the hands and legs against walls and furniture
    // =====================================================================
    // The capsule keeps the eyes 0.35 m from walls while the hands rest ~0.4 m ahead and the lens ~0.5 m, so walking
    // up to something the hands meet it first. Each hand sweeps a sphere from inside the body (its side of the chest)
    // towards its resting pose: pressing in, the flashlight tilts along the surface and the left palm turns flat
    // against it, and the hands are pulled back along the arms (the IK bends the elbows) so they stop on it.
    private const float LensReach = 0.126f;            // grip -> front of the lens, along the barrel
    private const float LensProbeRadius = 0.026f;      // flashlight head
    private const float KnucklesProbeRadius = 0.045f;  // the fingers curled under the barrel
    private static readonly Vector3 KnucklesOffset = new Vector3(0f, -0.035f, 0f); // from the grip, camera space
    private const float LeftHandReach = 0.15f;         // wrist -> middle of the fingers, resting
    private const float LeftPalmReach = 0.07f;         // wrist -> middle of the palm, laid flat on a surface
    private const float LeftHandProbeRadius = 0.035f;
    // Where the sweeps start (camera space, inside the capsule): between the eyes and the shoulders, so a hand pulled
    // back comes up towards the eyes a little and stays in view.
    private static readonly Vector3 RightReachFrom = new Vector3(0.1f, -0.06f, 0.02f);
    private static readonly Vector3 LeftReachFrom = new Vector3(-0.1f, -0.08f, 0.02f);
    /// <summary>The hands start to give way this far before touching and follow the surface exactly from as far in (half each).</summary>
    private const float ContactGive = 0.04f;
    /// <summary>How far the smoothing may let a hand sink in while it catches up.</summary>
    private const float ContactSlack = 0.01f;
    private const float PressFull = 0.1f;               // resting pose this deep in: full tilt / flat palm
    private const float MaxBarrelTilt = 0.75f;          // radians
    private const float PushInRate = 30f, PushOutRate = 12f, PressRate = 24f; // spring rates (1/s)
    /// <summary>What the hands and legs touch: everything but the player's capsule, the dropped flashlight and its head sphere (Flashlight), and triggers.</summary>
    private const CollisionFilterGroupFlags ContactFilter = CollisionFilterGroupFlags.AllFilter
        & ~(CollisionFilterGroupFlags.CharacterFilter | CollisionFilterGroupFlags.CustomFilter1 | CollisionFilterGroupFlags.CustomFilter2);

    // Legs: the model stands BodyBackOffset behind the eyes, past the back of the capsule; backed up against something
    // it comes forward so the legs stay out of it, but never so far that the open top of the legs mesh (at the waist)
    // comes into view looking down.
    private const float LegsProbeRadius = 0.12f;
    private const float LegsProbeLength = 0.5f;         // cylinder part: the probe covers 0.18 .. 0.92 m above the feet
    private const float LegsProbeHeight = 0.55f;
    private const float LegsBackReach = 0.22f;          // how far the legs reach behind the model's origin standing (stepping back)
    private const float LegsCrouchBackReach = 0.05f;    // crouched (the pelvis comes forward)
    private const float WaistAbovePelvis = 0.1f;        // top of the legs mesh above the pelvis bone
    private const float WaistFrontReach = 0.13f;        // front of the waist ahead of the pelvis bone

    /// <summary>
    /// Moves the hand targets (camera space; <paramref name="bob"/> is added to them when posed) out of walls and
    /// furniture: tilts the flashlight and turns the left palm against the surface, then pulls each hand back along
    /// the arm. Smoothed. Once the hand has let go of the flashlight while dying: <see cref="DeathHandContacts"/>.
    /// </summary>
    private void UpdateHandContacts(Vector3 cameraPosition, Quaternion viewRotation, Vector3 bob, float dt)
    {
        var simulation = this.GetSimulation();
        contactEyes = cameraPosition;
        contactView = viewRotation;
        if (HandReleased)
        {
            DeathHandContacts(simulation, bob, dt);
            return;
        }

        // Right hand: the flashlight head (tilting along the surface, raised), then also the fingers under the barrel.
        var grip = rightHandTarget + bob;
        var aimDistance = Math.Max(flashlightScript?.AimDistance ?? 4f, 0.5f);
        var barrel = Vector3.Normalize(new Vector3(0f, 0f, -aimDistance) - grip);
        var depth = Depth(simulation, lensProbe, RightReachFrom, grip + barrel * LensReach, out var normal);
        var tilt = MaxBarrelTilt * Press(rightContact, depth, normal, dt);
        rightBarrelTilt = Quaternion.Identity;
        var along = AlongSurface(rightContact.Normal, barrel + new Vector3(0f, 0.5f, 0f));
        var axis = Vector3.Cross(barrel, along);
        if (tilt > 0f && axis.LengthSquared() > 1e-6f)
        {
            // No further than along the surface.
            tilt = Math.Min(tilt, (float)Math.Acos(MathUtil.Clamp(Vector3.Dot(barrel, along), -1f, 1f)) - 0.1f);
            if (tilt > 0f) rightBarrelTilt = Quaternion.RotationAxis(Vector3.Normalize(axis), tilt);
        }
        var lens = grip + Vector3.Transform(barrel, rightBarrelTilt) * LensReach;
        depth = Math.Max(Depth(simulation, lensProbe, RightReachFrom, lens, out _),
                         Depth(simulation, knucklesProbe, RightReachFrom, grip + KnucklesOffset, out _));
        rightHandTarget -= Push(rightContact, depth, lens - RightReachFrom, dt);

        // Left hand: the fingers; pressing in, the palm turns flat against the surface with the fingers up along it.
        var wrist = leftHandTarget + bob;
        var fingers = Vector3.Normalize(leftFingers);
        depth = Depth(simulation, leftHandProbe, LeftReachFrom, wrist + fingers * LeftHandReach, out normal);
        var flat = Press(leftContact, depth, normal, dt);
        along = AlongSurface(leftContact.Normal, fingers + new Vector3(0f, 0.6f, 0f));
        if (flat > 0f && along != Vector3.Zero)
        {
            leftFingers = Vector3.Lerp(fingers, along, flat);
            leftBack = Vector3.Lerp(Vector3.Normalize(leftBack), leftContact.Normal, flat);
            fingers = Vector3.Normalize(leftFingers);
        }
        var hand = wrist + fingers * MathUtil.Lerp(LeftHandReach, LeftPalmReach, flat);
        depth = Depth(simulation, leftHandProbe, LeftReachFrom, hand, out _);
        leftHandTarget -= Push(leftContact, depth, hand - LeftReachFrom, dt);
    }

    /// <summary>
    /// After letting go of the flashlight the hands only have to stay out of things (the fall lays them on the floor,
    /// under the body, against what is there): the middle of each hand is swept from the eyes, which are always clear
    /// (<see cref="MoveCamera"/>), to where the fall puts it, and slides along whatever it meets (a hand meant to be in
    /// the floor under the body ends up on the floor there, out of view). A tilt of the flashlight against a wall from
    /// before eases out.
    /// </summary>
    private void DeathHandContacts(Simulation simulation, Vector3 bob, float dt)
    {
        rightBarrelTilt = Quaternion.Slerp(rightBarrelTilt, Quaternion.Identity, MathUtil.Clamp(dt * 6f, 0f, 1f));
        if (simulation == null) return;
        var offset = bob + KnucklesOffset;
        rightHandTarget = OutOfThings(simulation, knucklesProbe, rightHandTarget + offset) - offset;
        offset = bob + Vector3.Normalize(leftFingers) * LeftPalmReach;
        leftHandTarget = OutOfThings(simulation, leftHandProbe, leftHandTarget + offset) - offset;
    }

    /// <summary>Where a sphere swept from the eyes to <paramref name="hand"/> (camera space) ends up (<see cref="SweepSlide"/>), camera space.</summary>
    private Vector3 OutOfThings(Simulation simulation, ColliderShape probe, Vector3 hand)
    {
        var end = SweepSlide(simulation, probe, contactEyes, contactEyes + Vector3.Transform(hand, contactView));
        return Vector3.Transform(end - contactEyes, Quaternion.Conjugate(contactView));
    }

    /// <summary>
    /// How far a sphere moved from <paramref name="from"/> to <paramref name="to"/> (camera space) would end up in
    /// walls or furniture, in meters along the way; negative: still that far from touching (looking ahead
    /// ContactGive / 2 at most). Also the surface normal (camera space), zero without a hit.
    /// </summary>
    private float Depth(Simulation simulation, SphereColliderShape probe, Vector3 from, Vector3 to, out Vector3 normal)
    {
        normal = Vector3.Zero;
        const float ahead = 0.5f * ContactGive;
        var path = to - from;
        var length = path.Length();
        if (simulation == null || length < 1e-4f) return -ahead;
        var reach = length + ahead;
        var start = contactEyes + Vector3.Transform(from, contactView);
        var end = start + Vector3.Transform(path * (reach / length), contactView);
        var hit = simulation.ShapeSweep(probe, Matrix.Translation(start), Matrix.Translation(end), CollisionFilterGroups.DefaultFilter, ContactFilter);
        if (!hit.Succeeded) return -ahead;
        normal = Vector3.Normalize(Vector3.Transform(hit.Normal, Quaternion.Conjugate(contactView)));
        return length - hit.HitFraction * reach;
    }

    /// <summary>
    /// Soft contact: how far to pull a pose back that would be <paramref name="depth"/> meters in. Nothing until it
    /// comes within ContactGive / 2 of the surface, then easing in (never less than the depth) to exactly the depth
    /// from ContactGive / 2 in.
    /// </summary>
    private static float Give(float depth)
    {
        const float half = 0.5f * ContactGive;
        if (depth >= half) return depth;
        if (depth <= -half) return 0f;
        return Square(depth + half) / (2f * ContactGive);
    }

    /// <summary>Smooths how far the resting hand would be in, and the surface normal; returns 0..1, how much the hand turns against the surface.</summary>
    private static float Press(HandContact contact, float depth, Vector3 normal, float dt)
    {
        contact.Press.Update(Give(depth), PressRate, dt);
        if (normal != Vector3.Zero)
            contact.Normal = contact.Press.Value < 0.002f ? normal
                : Vector3.Normalize(Vector3.Lerp(contact.Normal, normal, MathUtil.Clamp(dt * 12f, 0f, 1f)));
        return MathUtil.SmoothStep(MathUtil.Clamp(contact.Press.Value / PressFull, 0f, 1f));
    }

    /// <summary>
    /// Smooths how far the hand is pulled back for a pose <paramref name="depth"/> meters in (quickly in, slower back
    /// out, never lagging more than ContactSlack behind); returns the offset for the hand target, back along <paramref name="arm"/>.
    /// </summary>
    private static Vector3 Push(HandContact contact, float depth, Vector3 arm, float dt)
    {
        var target = Give(depth);
        contact.Push.Update(target, target > contact.Push.Value ? PushInRate : PushOutRate, dt);
        contact.Push.AtLeast(Math.Max(target - ContactSlack, 0f));
        var length = arm.Length();
        if (length > 1e-4f) contact.Direction = arm / length;
        return contact.Direction * contact.Push.Value;
    }

    /// <summary><paramref name="v"/> along the surface with the unit <paramref name="normal"/>, unit length; zero when (nearly) perpendicular to it.</summary>
    private static Vector3 AlongSurface(Vector3 normal, Vector3 v)
    {
        v -= normal * Vector3.Dot(v, normal);
        var length = v.Length();
        return length > 1e-3f ? v / length : Vector3.Zero;
    }

    /// <summary>
    /// How far the legs model stands behind the eyes: <see cref="BodyBackOffset"/>, less when the legs would reach
    /// into something behind the player (smoothed; kept while dying).
    /// </summary>
    private float UpdateLegsBack(Quaternion yawRotation, float dt)
    {
        if (IsDead) return legsBack.Value;
        var target = BodyBackOffset;
        var simulation = this.GetSimulation();
        if (simulation != null)
        {
            var reach = MathUtil.Lerp(LegsBackReach, LegsCrouchBackReach, crouchAmount);
            var distance = BodyBackOffset + reach - LegsProbeRadius;
            var start = body.Transform.Position + new Vector3(0f, LegsProbeHeight, 0f);
            var end = start + Vector3.Transform(new Vector3(0f, 0f, distance), yawRotation);
            var hit = simulation.ShapeSweep(legsProbe, Matrix.Translation(start), Matrix.Translation(end), CollisionFilterGroups.DefaultFilter, ContactFilter);
            if (hit.Succeeded) target = hit.HitFraction * distance + LegsProbeRadius - reach;

            // The view reaches past straight down by half the field of view minus what is left of the pitch; the front
            // of the waist (from the pelvis bone as posed last frame, model space: +Z forward) has to stay behind that.
            var transforms = bodyModelComponent.Skeleton?.NodeTransformations;
            if (transforms != null && bodyHub >= 0)
            {
                var pelvis = transforms[bodyHub].Transform.Position * BodyScale;
                var fov = MathUtil.DegreesToRadians(viewCamera?.VerticalFieldOfView ?? FieldOfView);
                var pastDown = MathUtil.Clamp(0.5f * fov - pitch - MathUtil.PiOverTwo + MathUtil.DegreesToRadians(4f), 0f, 1.2f);
                var waistDepth = Math.Max(eyeHeight - pelvis.Y - WaistAbovePelvis, 0f);
                target = Math.Max(target, pelvis.Z + WaistFrontReach + waistDepth * (float)Math.Tan(pastDown));
            }
            target = MathUtil.Clamp(target, 0f, BodyBackOffset);
        }
        legsBack.Update(target, target < legsBack.Value ? PushInRate : PushOutRate, dt);
        legsBack.AtMost(target + ContactSlack);
        return legsBack.Value;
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

    /// <summary>Leg bones of the body rig (the toe bone is optional); null when the rig does not have them.</summary>
    private static LegChain FindLeg(Skeleton skeleton, string side, string sideName, float sign)
    {
        var chain = new LegChain
        {
            Thigh = FindNode(skeleton, $"CATRig{side}Leg1"),
            Shin = FindNode(skeleton, $"CATRig{side}Leg2"),
            Ankle = FindNode(skeleton, $"CATRig{side}LegAnkle"),
            Toe = FindNode(skeleton, $"CATRigAnkle{sideName}"),
            Side = sign,
        };
        return chain.Thigh < 0 || chain.Shin < 0 || chain.Ankle < 0 ? null : chain;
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
