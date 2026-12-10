using System;
using System.Collections.Generic;
using System.Diagnostics;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Games;
using Stride.Graphics;
using Stride.Input;
using Stride.Physics;
using Stride.Rendering;
using Stride.Rendering.Lights;

namespace TooLate;

/// <summary>
/// Round flow. Put this on the Camera entity next to <see cref="PlayerController"/> and <see cref="Flashlight"/>.
///  - Each round hides the battery at a random scene entity named "Battery Spot ...".
///  - When the flashlight dies the player has <see cref="DarkTimeLimit"/> seconds in the dark to find it (no timer is
///    shown), then dies (<see cref="PlayerController.Die"/>) and gets the "TOO LATE" screen.
///  - Look at the battery up close and press E to win; R restarts after a win or loss.
/// </summary>
public class GameManager : SyncScript
{
    /// <summary>Model of the battery to find (origin at its bottom center).</summary>
    public Model BatteryModel { get; set; }
    /// <summary>Font for the HUD text.</summary>
    public SpriteFont Font { get; set; }
    /// <summary>Font for big titles (intro, countdown, end screens).</summary>
    public SpriteFont TitleFont { get; set; }
    /// <summary>Monospace font for the FPS counter.</summary>
    public SpriteFont FpsFont { get; set; }

    /// <summary>Seconds the player has in the dark after the flashlight dies.</summary>
    public float DarkTimeLimit { get; set; } = 15f;
    /// <summary>
    /// Seconds after the light dies when the dark-adjusted vision starts to fade: it gets harder and harder to see until
    /// nothing is left at <see cref="DarkTimeLimit"/>.
    /// </summary>
    public float VisionFadeStart { get; set; } = 5f;
    /// <summary>Max distance from the eyes to the battery to pick it up (meters).</summary>
    public float PickupDistance { get; set; } = 2.4f;
    /// <summary>How far off-center (degrees) the view may be, on top of the battery's pickup size, to pick it up.</summary>
    public float PickupAngle { get; set; } = 3f;
    /// <summary>
    /// Minimum edge length (meters) of the invisible box used to aim at and see the battery. A real AA battery is
    /// tiny, so this keeps it pickable when the player looks roughly at it without making it easier to spot.
    /// </summary>
    public float PickupBoxSize { get; set; } = 0.12f;
    /// <summary>Scene entities whose name starts with this are possible battery positions.</summary>
    public string BatterySpotPrefix { get; set; } = "Battery Spot";
    /// <summary>Seconds the intro text stays on screen at round start.</summary>
    public float IntroDuration { get; set; } = 6f;
    /// <summary>Brightness of the faint glint on the battery while the flashlight beam is on it.</summary>
    public float GlintIntensity { get; set; } = 0.6f;
    /// <summary>Reach (meters) of the glint light; kept tiny so it shines on the battery, not a pool of floor around it.</summary>
    public float GlintRadius { get; set; } = 0.06f;
    /// <summary>
    /// Dev-only mod menu (F1 during a round): battery spot, battery time left and battery ESP. Untick to turn it off.
    /// To remove it for good: delete ModMenu.cs and EspMarker.cs, the "Mod menu" region at the end of this class, and
    /// every line, block or member marked "Mod menu" (here and in Flashlight.cs).
    /// </summary>
    public bool ModMenuEnabled { get; set; } = true; // Mod menu

    private enum RoundState
    {
        MainMenu, Playing, Paused,
        ModMenu, // Mod menu
        Dying, Won, Lost,
    }

    private const float EndFadeTime = 1.2f; // the end screens fade in over this many seconds

    private PlayerController player;
    private Flashlight flashlight;
    private GameHud hud;
    private DeathEffects deathEffects;
    private GameMenu menu;
    private ModMenu modMenu; // Mod menu
    private GameOptions options;
    private readonly Random random = new();
    private readonly List<Entity> spots = new();
    private readonly List<HitResult> hits = new();

    private RoundState state;
    private float roundTime;
    private float darkTime;
    private float endTime;
    private float deathTime;
    private Entity lastSpot;

    private Entity battery;
    private StaticColliderComponent batteryCollider;
    private LightComponent glint;
    private Vector3 batteryCenter;
    private float batteryRadius;

    // FPS counter: frames counted against a real-time clock, shown as the average over each half second.
    private readonly Stopwatch fpsClock = Stopwatch.StartNew();
    private int fpsFrames;

    public GameManager()
    {
        // Run after PlayerController (0) and Flashlight (10) so camera pose and battery charge are current.
        Priority = 20;
    }

    public override void Start()
    {
        player = Entity.Get<PlayerController>();
        flashlight = Entity.Get<Flashlight>();
        if (player == null || flashlight == null || BatteryModel == null || Font == null)
        {
            Log.Error("GameManager: needs PlayerController and Flashlight on the same entity, and BatteryModel and Font set.");
            return;
        }

        options = GameOptions.Load();
        options.Apply(this);

        hud = new GameHud(Font, TitleFont ?? Font, FpsFont ?? Font);
        menu = new GameMenu(Font, TitleFont ?? Font, options,
            onStart: BeginRound,
            onResume: Resume,
            onMainMenu: ShowMainMenu,
            onQuit: Quit,
            optionsChanged: () => options.Apply(this));
        hud.AddOverlay(menu.Root);
        if (ModMenuEnabled) // Mod menu
        {
            modMenu = new ModMenu(Font, TitleFont ?? Font, this, flashlight);
            hud.AddOverlay(modMenu.Root);
        }
        Entity.Scene.Entities.Add(hud.Entity);
        deathEffects = new DeathEffects(SceneSystem.GraphicsCompositor?.Game, Entity.Get<CameraComponent>());

        var rootScene = SceneSystem.SceneInstance.RootScene;
        CollectSpots(rootScene);
        spots.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        if (spots.Count == 0)
            Log.Error($"GameManager: no entities named \"{BatterySpotPrefix} ...\" in the scene, the battery spawns at the player.");

        // Nothing runs until Start is clicked in the main menu.
        ShowMainMenu();
    }

    public override void Cancel()
    {
        // Never leave the OS cursor confined after the game is gone.
        CursorClip.Release();
    }

    public override void Update()
    {
        if (hud == null) return;
        var dt = (float)Game.UpdateTime.Elapsed.TotalSeconds;
        var escape = Input.IsKeyPressed(Keys.Escape);

        switch (state)
        {
            case RoundState.MainMenu:
                if (escape) menu.CloseSettings();
                break;
            case RoundState.Paused:
                if (!escape) break;
                if (menu.Current == GameMenu.Screen.Settings) menu.CloseSettings();
                else Resume();
                break;
            case RoundState.Playing:
            {
                if (escape)
                {
                    Pause();
                    break;
                }
                if (modMenu != null && Input.IsKeyPressed(ModMenu.ToggleKey)) // Mod menu
                {
                    OpenModMenu();
                    break;
                }

                roundTime += dt;
                hud.IntroOpacity = IntroOpacity(roundTime);

                // The player is never shown how long is left: the light just dies, then the dark runs out.
                if (flashlight.IsDepleted)
                {
                    darkTime += dt;
                    if (darkTime >= DarkTimeLimit)
                    {
                        Lose();
                        break;
                    }
                }
                else darkTime = 0f; // the dark countdown restarts whenever the battery has charge again

                // No prompt: showing one would give the battery's position away. E just works when aimed at it.
                if (Input.IsKeyPressed(Keys.E) && CanTakeBattery()) Win();
                break;
            }
            case RoundState.ModMenu: // Mod menu
                if (escape || Input.IsKeyPressed(ModMenu.ToggleKey)) CloseModMenu();
                break;
            case RoundState.Dying:
                // Esc is ignored during the fall; the "TOO LATE" screen comes once the player has hit the floor.
                if (player.IsDeathAnimationDone)
                {
                    state = RoundState.Lost;
                    player.MouseCaptured = false;
                    hud.ShowEnd(won: false, "The flashlight died, and the dark found you first.");
                }
                break;
            default: // Won, Lost
                endTime += dt;
                hud.EndOpacity = MathUtil.Clamp(endTime / EndFadeTime, 0f, 1f);
                if (Input.IsKeyPressed(Keys.R)) BeginRound();
                else if (escape) ShowMainMenu();
                break;
        }

        menu.Update(Input);
        modMenu?.Update(Input, roundActive: state is RoundState.Playing or RoundState.ModMenu); // Mod menu
        UpdateFpsCounter();
        UpdateGlint();
        UpdateVision(dt);
        hud.SetBattery(flashlight.BatteryFraction, (float)Game.UpdateTime.Total.TotalSeconds);
    }

    // =====================================================================
    private void BeginRound()
    {
        player.Respawn();
        player.InputEnabled = true;
        player.MouseCaptured = true;
        flashlight.Recharge();
        flashlight.Draining = true;

        state = RoundState.Playing;
        roundTime = 0f;
        darkTime = 0f;
        endTime = 0f;

        SpawnBattery();

        menu.Show(GameMenu.Screen.None);
        hud.HideEnd();
        hud.BatteryVisible = true;
        hud.CrosshairVisible = true;
        hud.IntroOpacity = 1f;
    }

    /// <summary>Main menu: abandons any round; nothing drains or counts and the cursor is free.</summary>
    private void ShowMainMenu()
    {
        state = RoundState.MainMenu;
        flashlight.Draining = false;
        flashlight.Recharge();
        player.InputEnabled = false;
        player.MouseCaptured = false;
        RemoveBattery();

        hud.HideEnd();
        hud.BatteryVisible = false;
        HideRoundHud();
        menu.Show(GameMenu.Screen.Main);
    }

    private void Pause()
    {
        state = RoundState.Paused;
        flashlight.Draining = false;
        player.InputEnabled = false;
        player.MouseCaptured = false;
        hud.CrosshairVisible = false;
        hud.IntroOpacity = 0f; // fades back in place on resume
        menu.Show(GameMenu.Screen.Pause);
    }

    private void Resume()
    {
        state = RoundState.Playing;
        flashlight.Draining = true;
        player.InputEnabled = true;
        player.MouseCaptured = true;
        hud.CrosshairVisible = true;
        menu.Show(GameMenu.Screen.None);
    }

    private void Quit()
    {
        CursorClip.Release();
        ((GameBase)Game).Exit();
    }

    private void Win()
    {
        state = RoundState.Won;
        flashlight.Draining = false;
        flashlight.Recharge();
        player.InputEnabled = false;
        player.MouseCaptured = false;
        HideRoundHud();

        // The battery is in the player's pocket now.
        RemoveBattery();
        var time = GameHud.FormatTime(roundTime);
        hud.ShowEnd(won: true, darkTime > 0f ? $"Found in the dark, after {time}." : $"Found in {time}.");
    }

    private void Lose()
    {
        state = RoundState.Dying;
        deathTime = 0f;
        flashlight.Draining = false;
        player.InputEnabled = false;
        player.Die();
        HideRoundHud();
    }

    /// <summary>
    /// In the dark the vision fades (the dark-adjusted light dims) while a heartbeat slowly shows up; dying gives the
    /// heartbeat's last hit (see <see cref="DeathEffects"/>). Menus and the win screen show the normal view.
    /// </summary>
    private void UpdateVision(float dt)
    {
        switch (state)
        {
            case RoundState.Playing:
            {
                var loss = flashlight.IsDepleted ? VisionLoss() : 0f;
                flashlight.VisionScale = 1f - loss;
                deathEffects.Update(dt, loss, -1f, 0f);
                break;
            }
            case RoundState.Dying:
            case RoundState.Lost:
                deathTime += dt;
                flashlight.VisionScale = 0f;
                deathEffects.Update(dt, 1f, deathTime, state == RoundState.Lost ? MathUtil.Clamp(endTime / EndFadeTime, 0f, 1f) : 0f);
                break;
            default:
                // The vision value is kept for when a paused round resumes.
                deathEffects.Update(dt, 0f, -1f, 0f);
                break;
        }
    }

    /// <summary>0 while the eyes still see in the dark, rising to 1 (nothing visible) when the dark time runs out.</summary>
    private float VisionLoss()
    {
        var span = DarkTimeLimit - VisionFadeStart;
        var t = span > 0f ? (darkTime - VisionFadeStart) / span : darkTime >= DarkTimeLimit ? 1f : 0f;
        return MathUtil.SmoothStep(MathUtil.Clamp(t, 0f, 1f));
    }

    /// <summary>Average FPS over the last half second (real time); the HUD text only changes twice a second.</summary>
    private void UpdateFpsCounter()
    {
        hud.FpsVisible = options.ShowFps;
        fpsFrames++;
        var elapsed = fpsClock.Elapsed.TotalSeconds;
        if (elapsed < 0.5) return;
        if (options.ShowFps) hud.SetFps((int)Math.Round(fpsFrames / elapsed));
        fpsFrames = 0;
        fpsClock.Restart();
    }

    private void HideRoundHud()
    {
        hud.CrosshairVisible = false;
        hud.IntroOpacity = 0f;
    }

    private float IntroOpacity(float t)
    {
        const float fadeIn = 0.6f, fadeOut = 1.8f;
        if (t >= IntroDuration) return 0f;
        return Math.Min(MathUtil.Clamp(t / fadeIn, 0f, 1f), MathUtil.Clamp((IntroDuration - t) / fadeOut, 0f, 1f));
    }

    // =====================================================================
    private void CollectSpots(Scene scene)
    {
        foreach (var entity in scene.Entities) CollectSpots(entity);
        foreach (var child in scene.Children) CollectSpots(child);
    }

    private void CollectSpots(Entity entity)
    {
        if (entity.Name != null && entity.Name.StartsWith(BatterySpotPrefix, StringComparison.OrdinalIgnoreCase))
            spots.Add(entity);
        foreach (var child in entity.Transform.Children) CollectSpots(child.Entity);
    }

    private void SpawnBattery()
    {
        RemoveBattery();

        Vector3 position;
        var rotation = Quaternion.Identity;
        if (spots.Count > 0)
        {
            Entity spot = null;
            spot = ForcedSpot; // Mod menu
            if (spot == null)
            {
                // Never the same spot twice in a row.
                do spot = spots[random.Next(spots.Count)];
                while (spots.Count > 1 && spot == lastSpot);
            }
            lastSpot = spot;

            spot.Transform.UpdateWorldMatrix();
            spot.Transform.WorldMatrix.Decompose(out _, out rotation, out position);
            Log.Info($"GameManager: battery hidden at \"{spot.Name}\".");
        }
        else
        {
            position = player.SpawnPosition;
        }

        battery = new Entity("Battery");
        battery.Transform.Position = position;
        battery.Transform.Rotation = Quaternion.RotationY((float)random.NextDouble() * MathUtil.TwoPi) * rotation;
        battery.Add(new ModelComponent(BatteryModel));

        // Invisible trigger box (not smaller than PickupBoxSize) used to aim at the battery and test line of sight.
        // A trigger so it never blocks the player.
        var bounds = BatteryModel.BoundingBox;
        var size = bounds.Maximum - bounds.Minimum;
        var localCenter = bounds.Center;
        var boxSize = Vector3.Max(size, new Vector3(PickupBoxSize));
        batteryRadius = boxSize.Length() * 0.5f;
        batteryCollider = new StaticColliderComponent { IsTrigger = true };
        batteryCollider.ColliderShapes.Add(new BoxColliderShapeDesc { Size = boxSize, LocalOffset = localCenter });
        battery.Add(batteryCollider);

        // Faint glint: a tiny short-range light only switched on while the flashlight beam is on the battery.
        var glintEntity = new Entity("Battery Glint") { Transform = { Position = localCenter + new Vector3(0f, size.Y * 0.5f + 0.02f, 0f) } };
        glint = new LightComponent { Type = new LightPoint { Radius = GlintRadius }, Intensity = 0f, Enabled = false };
        glintEntity.Add(glint);
        battery.AddChild(glintEntity);

        Entity.Scene.Entities.Add(battery);
        battery.Transform.UpdateWorldMatrix();
        batteryCenter = Vector3.TransformCoordinate(localCenter, battery.Transform.WorldMatrix);
    }

    private void RemoveBattery()
    {
        if (battery == null) return;
        battery.Scene = null;
        battery = null;
        batteryCollider = null;
        glint = null;
    }

    #region Mod menu (dev only)
    /// <summary>Every possible battery position in the scene, sorted by name.</summary>
    internal IReadOnlyList<Entity> BatterySpots => spots;
    /// <summary>When set, every battery spawns at this spot instead of a random one.</summary>
    internal Entity ForcedSpot { get; set; }
    /// <summary>The spot the current battery is at; null when there is no battery (or no spots, so it is at the player).</summary>
    internal Entity CurrentSpot => battery != null ? lastSpot : null;
    /// <summary>World position of the battery's center, or null when there is no battery.</summary>
    internal Vector3? BatteryPosition => battery != null ? batteryCenter : null;

    /// <summary>Hides the current battery again: at <see cref="ForcedSpot"/>, or at a new random spot when unset.</summary>
    internal void RespawnBattery()
    {
        if (battery != null) SpawnBattery();
    }

    /// <summary>Starts the dying process over: the battery dies right now and the round resumes, so the whole death can be watched.</summary>
    internal void StartDying()
    {
        flashlight.Recharge(); // restarts the eyes' adjustment to the dark too
        flashlight.BatteryRemaining = 0f;
        darkTime = 0f;
        CloseModMenu();
    }

    /// <summary>Pauses the round like Esc, but shows the mod panel instead of the pause panel.</summary>
    private void OpenModMenu()
    {
        Pause();
        menu.Show(GameMenu.Screen.None);
        state = RoundState.ModMenu;
        modMenu.Open();
    }

    private void CloseModMenu()
    {
        modMenu.Close();
        Resume();
    }
    #endregion

    // =====================================================================
    private Vector3 ViewForward => Vector3.Transform(-Vector3.UnitZ, player.ViewRotation);

    /// <summary>True when the battery is close, in front of the view and not hidden behind something.</summary>
    private bool CanTakeBattery()
    {
        if (battery == null) return false;

        var eye = player.EyePosition;
        var toBattery = batteryCenter - eye;
        var distance = toBattery.Length();
        if (distance > PickupDistance || distance < 1e-3f) return false;

        var cos = Vector3.Dot(ViewForward, toBattery / distance);
        var angle = MathUtil.RadiansToDegrees(MathF.Acos(MathUtil.Clamp(cos, -1f, 1f)));
        var allowed = PickupAngle + MathUtil.RadiansToDegrees(MathF.Atan(batteryRadius / distance));
        if (angle > allowed) return false;

        return HasLineOfSight(eye, batteryCenter);
    }

    private bool HasLineOfSight(Vector3 from, Vector3 to)
    {
        hits.Clear();
        this.GetSimulation().RaycastPenetrating(from, to, hits, hitTriggers: true);
        hits.Sort((a, b) => a.HitFraction.CompareTo(b.HitFraction));
        foreach (var hit in hits)
        {
            if (hit.Collider == batteryCollider) return true;
            // The player's own capsule and other triggers don't hide anything.
            if (hit.Collider is CharacterComponent || hit.Collider is PhysicsTriggerComponentBase { IsTrigger: true }) continue;
            // Something the battery is tucked against (inside its pickup box) does not hide it.
            return Vector3.Distance(hit.Point, to) <= batteryRadius;
        }
        return true;
    }

    private void UpdateGlint()
    {
        if (glint == null) return;

        var strength = 0f;
        if (state == RoundState.Playing && !flashlight.IsDepleted)
        {
            var toBattery = batteryCenter - player.EyePosition;
            var distance = toBattery.Length();
            if (distance > 1e-3f)
            {
                var cos = Vector3.Dot(ViewForward, toBattery / distance);
                // Only inside the bright inner cone of the beam (AngleInner is the full cone angle), strongest at its
                // center, so the battery never shines outside the light.
                var edge = MathF.Cos(MathUtil.DegreesToRadians(flashlight.AngleInner * 0.5f));
                var center = MathF.Cos(MathUtil.DegreesToRadians(flashlight.AngleInner * 0.25f));
                var inBeam = MathUtil.Clamp((cos - edge) / (center - edge), 0f, 1f);
                strength = inBeam * MathUtil.Clamp(1f - distance / 10f, 0f, 1f);
            }
        }
        glint.Enabled = strength > 0.01f;
        glint.Intensity = GlintIntensity * strength;
    }
}
