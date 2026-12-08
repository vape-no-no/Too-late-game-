using System;
using System.Linq;
using Stride.Animations;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Input;
using Stride.Physics;
using Stride.Rendering;
using Stride.Rendering.Lights;
using Stride.Rendering.Materials;
using Stride.Rendering.Materials.ComputeColors;
using Stride.Rendering.ProceduralModels;

namespace TooLate;

/// <summary>
/// First-person player. Put this on the Camera entity.
///  - Capsule character body with collisions (created at runtime).
///  - Mannequin legs and feet (visible when you look down) with Idle/Walk/Run animations.
///  - First-person arms rig with Gun_Idle/Gun_Run animations, holding a procedural flashlight with a spot light.
/// Controls: WASD move, mouse look, Shift run, Space jump, Esc release mouse, click to recapture.
/// </summary>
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
    public AnimationClip ArmsIdleAnimation { get; set; }
    public AnimationClip ArmsRunAnimation { get; set; }

    // ---------------- Tuning ----------------
    public float BodyScale { get; set; } = 1f;
    /// <summary>The mannequin FBX faces +Z, Stride's forward is -Z, so it is turned 180 degrees. Auto-corrected at startup.</summary>
    public float FacingYawOffsetDegrees { get; set; } = 180f;
    /// <summary>Offset of the first-person arms from the camera (camera space: +X right, +Y up, -Z forward).</summary>
    public Vector3 ArmsOffset { get; set; } = new Vector3(0f, 0.1f, 0f);
    public string FlashlightBoneName { get; set; } = "CATRigRArmPalm";
    /// <summary>Flashlight position relative to the right palm (aim space: -Z is forward).</summary>
    public Vector3 FlashlightOffset { get; set; } = new Vector3(0f, 0f, -0.08f);
    public float FlashlightIntensity { get; set; } = 40f;
    /// <summary>Vertical field of view in degrees.</summary>
    public float FieldOfView { get; set; } = 70f;
    /// <summary>Walk animation plays at normal speed when moving this fast (m/s).</summary>
    public float WalkAnimationReferenceSpeed { get; set; } = 1.4f;
    /// <summary>Run animation plays at normal speed when moving this fast (m/s).</summary>
    public float RunAnimationReferenceSpeed { get; set; } = 4.0f;

    private enum BodyState { Idle, Walk, Run }

    private Entity body;
    private CharacterComponent character;

    private Entity bodyModelEntity;
    private AnimationComponent bodyAnim;
    private PlayingAnimation bodyPlaying;
    private BodyState bodyState = BodyState.Idle;
    private float airTime;

    private Entity armsEntity;
    private AnimationComponent armsAnim;
    private PlayingAnimation armsPlaying;
    private string armsCurrent;
    private Entity palmLink;

    private Entity flashlight;

    private float yaw;
    private float pitch;
    private bool mouseCaptured;

    private float baseYaw;
    private float headFallbackOffset;
    private bool facingChecked;
    private float facingTimer;

    // =====================================================================
    public override void Start()
    {
        baseYaw = MathUtil.DegreesToRadians(FacingYawOffsetDegrees);

        var camera = Entity.Get<CameraComponent>();
        if (camera != null) camera.VerticalFieldOfView = FieldOfView;

        BuildCharacter();
        BuildBody();
        BuildArms();
        BuildFlashlight();

        yaw = 0f;
        pitch = 0f;
        SetMouseCapture(true);
    }

    private void BuildCharacter()
    {
        const float radius = 0.35f;
        const float length = 1.15f; // cylinder part; total height = length + 2 * radius = 1.85 m (same as the mannequin)

        character = new CharacterComponent
        {
            FallSpeed = 20f,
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

        // First person: only the legs of the body are drawn. The head, torso and arms are removed so they
        // can't block the view (the first-person arms rig draws the arms).
        // Meshes are matched by name; Stride may add the material name, so match "lower" anywhere in it.
        Log.Info("PlayerController: body meshes = " + string.Join(", ", BodyModel.Meshes.Select(m => m.Name ?? "<null>")));
        var legs = BodyModel.Meshes
            .Where(m => m.Name != null && m.Name.IndexOf("lower", StringComparison.OrdinalIgnoreCase) >= 0)
            .ToList();
        if (legs.Count > 0)
        {
            var hidden = BodyModel.Meshes.Where(m => !legs.Contains(m)).ToList();
            foreach (var mesh in hidden) BodyModel.Meshes.Remove(mesh);
            Log.Info($"PlayerController: kept {legs.Count} leg meshes, hid {hidden.Count} others.");
        }
        else
        {
            // Names did not match: stay outside the head instead so it is behind the camera.
            headFallbackOffset = 0.16f;
            Log.Warning("PlayerController: could not find the legs mesh by name, moving the camera in front of the head instead.");
        }

        bodyModelEntity = new Entity("Player Body Model");
        bodyModelEntity.Transform.Scale = new Vector3(BodyScale);
        bodyModelEntity.Add(new ModelComponent(BodyModel));

        bodyAnim = new AnimationComponent();
        AddClip(bodyAnim, "Idle", IdleAnimation);
        AddClip(bodyAnim, "Walk", WalkAnimation);
        AddClip(bodyAnim, "Run", RunAnimation);
        bodyModelEntity.Add(bodyAnim);

        Entity.Scene.Entities.Add(bodyModelEntity);

        if (bodyAnim.Animations.ContainsKey("Idle"))
        {
            bodyPlaying = bodyAnim.Play("Idle");
        }
    }

    private void BuildArms()
    {
        if (ArmsModel == null)
        {
            Log.Warning("PlayerController: ArmsModel is not set, no first-person arms will be shown.");
            return;
        }

        armsEntity = new Entity("First Person Arms");
        var armsModelComponent = new ModelComponent(ArmsModel);
        armsEntity.Add(armsModelComponent);

        armsAnim = new AnimationComponent();
        AddClip(armsAnim, "Idle", ArmsIdleAnimation);
        AddClip(armsAnim, "Run", ArmsRunAnimation);
        armsEntity.Add(armsAnim);

        // Follows the right palm bone so the flashlight can be placed in the hand.
        palmLink = new Entity("Right Palm Link");
        palmLink.Add(new ModelNodeLinkComponent { Target = armsModelComponent, NodeName = FlashlightBoneName });
        armsEntity.AddChild(palmLink);

        Entity.Scene.Entities.Add(armsEntity);

        if (armsAnim.Animations.ContainsKey("Idle"))
        {
            armsPlaying = armsAnim.Play("Idle");
            armsCurrent = "Idle";
        }
    }

    private void BuildFlashlight()
    {
        var dark = MakeMaterial(new Color4(0.08f, 0.08f, 0.09f, 1f));
        var metal = MakeMaterial(new Color4(0.35f, 0.35f, 0.38f, 1f));
        var lens = MakeMaterial(new Color4(1f, 0.95f, 0.75f, 1f));

        flashlight = new Entity("Flashlight");

        // Cylinders are built along Y, MakeCylinder turns them to point along -Z (the aim direction).
        flashlight.AddChild(MakeCylinder("Flashlight Handle", 0.022f, 0.16f, new Vector3(0f, 0f, 0f), dark));
        flashlight.AddChild(MakeCylinder("Flashlight Head", 0.034f, 0.05f, new Vector3(0f, 0f, -0.105f), metal));
        flashlight.AddChild(MakeCylinder("Flashlight Lens", 0.029f, 0.004f, new Vector3(0f, 0f, -0.131f), lens));

        flashlight.Add(new LightComponent
        {
            Type = new LightSpot { AngleInner = 15f, AngleOuter = 32f, Range = 15f },
            Intensity = FlashlightIntensity,
        });
        // The spot light points down the entity's forward (-Z) axis; the lens is at -Z too.

        Entity.Scene.Entities.Add(flashlight);
    }

    // =====================================================================
    public override void Update()
    {
        var dt = (float)Game.UpdateTime.Elapsed.TotalSeconds;

        if (Input.IsKeyPressed(Keys.Escape))
        {
            SetMouseCapture(false);
        }
        else if (!mouseCaptured && Input.IsMouseButtonPressed(MouseButton.Left))
        {
            SetMouseCapture(true);
        }

        if (mouseCaptured)
        {
            var delta = Input.AbsoluteMouseDelta; // pixels (MouseDelta is a 0..1 fraction of the window)
            yaw -= delta.X * MouseSensitivity;
            pitch = MathUtil.Clamp(pitch - delta.Y * MouseSensitivity, -1.4f, 1.4f);
        }

        var yawRotation = Quaternion.RotationY(yaw);
        var viewRotation = Quaternion.RotationYawPitchRoll(yaw, pitch, 0f);

        // Movement relative to where we face (flat on the ground)
        var move = Vector3.Zero;
        if (Input.IsKeyDown(Keys.W)) move.Z -= 1f;
        if (Input.IsKeyDown(Keys.S)) move.Z += 1f;
        if (Input.IsKeyDown(Keys.A)) move.X -= 1f;
        if (Input.IsKeyDown(Keys.D)) move.X += 1f;
        if (move.LengthSquared() > 0f) move.Normalize();

        var running = Input.IsKeyDown(Keys.LeftShift);
        var speed = running ? RunSpeed : WalkSpeed;
        var velocity = Vector3.Transform(move, yawRotation) * speed;
        character.SetVelocity(velocity);
        character.Orientation = yawRotation;

        var grounded = character.IsGrounded;
        if (Input.IsKeyPressed(Keys.Space) && grounded)
        {
            character.Jump();
        }

        var horizontalSpeed = velocity.Length();

        // Camera sits at the eyes of the body
        var cameraPosition = body.Transform.Position
                             + new Vector3(0f, EyeHeight, 0f)
                             + Vector3.Transform(new Vector3(0f, 0f, -(CameraForwardOffset + headFallbackOffset)), yawRotation);
        Entity.Transform.Position = cameraPosition;
        Entity.Transform.Rotation = viewRotation;

        UpdateBody(yawRotation, grounded, horizontalSpeed, running, dt);
        UpdateArms(cameraPosition, viewRotation, grounded, horizontalSpeed);
        UpdateFlashlight(cameraPosition, viewRotation);
        CheckFacing(cameraPosition, yawRotation, dt);
    }

    private void UpdateBody(Quaternion yawRotation, bool grounded, float horizontalSpeed, bool running, float dt)
    {
        if (bodyModelEntity == null) return;

        // Rotation order: turn the model by the facing offset first, then by the player's yaw.
        bodyModelEntity.Transform.Position = body.Transform.Position;
        bodyModelEntity.Transform.Rotation = Quaternion.RotationY(baseYaw) * yawRotation;

        if (grounded) airTime = 0f; else airTime += dt;

        // The Jump_* clips move the whole mannequin up and tuck the legs to chest height, which leaves the
        // camera view, and the character body already jumps by physics. So legs just stay neutral in the air.
        if (!grounded && airTime > 0.1f)
        {
            SetBodyState(BodyState.Idle);
        }
        else
        {
            SetBodyState(horizontalSpeed < 0.1f ? BodyState.Idle : (running ? BodyState.Run : BodyState.Walk));
        }

        // Keep the feet in step with the actual speed
        if (bodyPlaying != null)
        {
            if (bodyState == BodyState.Walk)
                bodyPlaying.TimeFactor = MathUtil.Clamp(horizontalSpeed / WalkAnimationReferenceSpeed, 0.5f, 2f);
            else if (bodyState == BodyState.Run)
                bodyPlaying.TimeFactor = MathUtil.Clamp(horizontalSpeed / RunAnimationReferenceSpeed, 0.5f, 2f);
            else
                bodyPlaying.TimeFactor = 1f;
        }
    }

    private void SetBodyState(BodyState state)
    {
        if (state == bodyState) return;
        bodyState = state;

        var name = state switch
        {
            BodyState.Walk => "Walk",
            BodyState.Run => "Run",
            _ => "Idle",
        };

        if (bodyAnim == null || !bodyAnim.Animations.ContainsKey(name)) return;
        bodyAnim.Crossfade(name, TimeSpan.FromSeconds(0.2));
        bodyPlaying = bodyAnim.PlayingAnimations.LastOrDefault(p => p.Name == name);
    }

    private void UpdateArms(Vector3 cameraPosition, Quaternion viewRotation, bool grounded, float horizontalSpeed)
    {
        if (armsEntity == null) return;

        armsEntity.Transform.Position = cameraPosition + Vector3.Transform(ArmsOffset, viewRotation);
        armsEntity.Transform.Rotation = Quaternion.RotationY(baseYaw) * viewRotation;

        var wanted = grounded && horizontalSpeed > 0.1f ? "Run" : "Idle";
        if (wanted != armsCurrent && armsAnim.Animations.ContainsKey(wanted))
        {
            armsCurrent = wanted;
            armsAnim.Crossfade(wanted, TimeSpan.FromSeconds(0.2));
            armsPlaying = armsAnim.PlayingAnimations.LastOrDefault(p => p.Name == wanted);
        }
    }

    private void UpdateFlashlight(Vector3 cameraPosition, Quaternion viewRotation)
    {
        if (flashlight == null) return;

        // In the right hand if the arms rig exists, otherwise a fixed spot lower right of the view.
        var handPosition = palmLink != null
            ? palmLink.Transform.WorldMatrix.TranslationVector
            : cameraPosition + Vector3.Transform(new Vector3(0.28f, -0.28f, -0.4f), viewRotation);

        // The flashlight always points where the player looks.
        flashlight.Transform.Position = handPosition + Vector3.Transform(FlashlightOffset, viewRotation);
        flashlight.Transform.Rotation = viewRotation;
    }

    /// <summary>
    /// The mannequin FBX axes are not guaranteed to match Stride, so a moment after start check that the
    /// arms really are in front of the camera. If not, turn both rigs by 180 degrees.
    /// </summary>
    private void CheckFacing(Vector3 cameraPosition, Quaternion yawRotation, float dt)
    {
        if (facingChecked || armsEntity == null || palmLink == null) return;

        facingTimer += dt;
        if (facingTimer < 0.6f) return;
        facingChecked = true;

        var toPalm = palmLink.Transform.WorldMatrix.TranslationVector - cameraPosition;
        toPalm.Y = 0f;
        var forward = Vector3.Transform(-Vector3.UnitZ, yawRotation);

        if (Vector3.Dot(toPalm, forward) < 0f)
        {
            baseYaw += MathUtil.Pi;
            Log.Info("PlayerController: arms were behind the camera, turned the models 180 degrees.");
        }
        else
        {
            Log.Info("PlayerController: model facing is correct.");
        }
    }

    // =====================================================================
    private static void AddClip(AnimationComponent component, string name, AnimationClip clip)
    {
        if (clip != null) component.Animations[name] = clip;
    }

    private Material MakeMaterial(Color4 color)
    {
        return Material.New(GraphicsDevice, new MaterialDescriptor
        {
            Attributes =
            {
                Diffuse = new MaterialDiffuseMapFeature(new ComputeColor(color)),
                DiffuseModel = new MaterialDiffuseLambertModelFeature(),
            }
        });
    }

    private Entity MakeCylinder(string name, float radius, float length, Vector3 localPosition, Material material)
    {
        var model = new Model();
        new ProceduralModelDescriptor(new CylinderProceduralModel
        {
            Radius = radius,
            Height = length,
            Tessellation = 24,
            MaterialInstance = { Material = material },
        }).GenerateModel(Services, model);

        var entity = new Entity(name);
        entity.Transform.Position = localPosition;
        entity.Transform.Rotation = Quaternion.RotationX(-MathUtil.PiOverTwo); // Y axis -> -Z axis
        entity.Add(new ModelComponent(model) { IsShadowCaster = false });
        return entity;
    }

    private void SetMouseCapture(bool capture)
    {
        mouseCaptured = capture;
        Game.IsMouseVisible = !capture;
        if (capture) Input.LockMousePosition(true);
        else Input.UnlockMousePosition();
    }
}
