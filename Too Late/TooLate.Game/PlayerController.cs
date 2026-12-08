using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Input;
using Stride.Physics;

namespace TooLate;

/// <summary>
/// First-person walking. Put this on the Camera entity (replaces BasicCameraController).
/// Creates a collidable capsule body at runtime; the camera follows it.
/// WASD = move, mouse = look, Shift = run, Space = jump, Esc = release mouse, click = recapture.
/// </summary>
public class PlayerController : SyncScript
{
    public float WalkSpeed { get; set; } = 3.5f;
    public float RunSpeed { get; set; } = 6f;
    public float JumpSpeed { get; set; } = 4.5f;
    public float MouseSensitivity { get; set; } = 0.003f;
    public float EyeHeight { get; set; } = 1.6f;

    /// <summary>Spawn point; defaults to the middle of the room built by RoomBuilder.</summary>
    public Vector3 SpawnPosition { get; set; } = new Vector3(100f, 0.1f, 0f);

    private Entity body;
    private CharacterComponent character;
    private float yaw;
    private float pitch;
    private bool mouseCaptured;

    public override void Start()
    {
        const float radius = 0.35f;
        const float length = 1.0f; // cylinder part; total height = length + 2 * radius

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

        // Start looking down -Z (Stride's forward)
        yaw = 0f;
        pitch = 0f;
        SetMouseCapture(true);
    }

    public override void Update()
    {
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
            var delta = Input.MouseDelta;
            yaw -= delta.X * MouseSensitivity;
            pitch = MathUtil.Clamp(pitch - delta.Y * MouseSensitivity, -1.4f, 1.4f);
        }

        var yawRotation = Quaternion.RotationY(yaw);

        // Movement relative to where we're facing (flat on the ground)
        var move = Vector3.Zero;
        if (Input.IsKeyDown(Keys.W)) move.Z -= 1f;
        if (Input.IsKeyDown(Keys.S)) move.Z += 1f;
        if (Input.IsKeyDown(Keys.A)) move.X -= 1f;
        if (Input.IsKeyDown(Keys.D)) move.X += 1f;
        if (move.LengthSquared() > 0f) move.Normalize();

        var speed = Input.IsKeyDown(Keys.LeftShift) ? RunSpeed : WalkSpeed;
        var velocity = Vector3.Transform(move, yawRotation) * speed;
        character.SetVelocity(velocity);
        character.Orientation = yawRotation;

        if (Input.IsKeyPressed(Keys.Space) && character.IsGrounded)
        {
            character.Jump();
        }

        // Camera follows the body
        Entity.Transform.Position = body.Transform.Position + new Vector3(0f, EyeHeight, 0f);
        Entity.Transform.Rotation = yawRotation * Quaternion.RotationX(pitch);
    }

    private void SetMouseCapture(bool capture)
    {
        mouseCaptured = capture;
        Game.IsMouseVisible = !capture;
        if (capture) Input.LockMousePosition(true);
        else Input.UnlockMousePosition();
    }
}
