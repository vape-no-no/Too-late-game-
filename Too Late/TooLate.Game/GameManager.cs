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
using Stride.Rendering.Colors;
using Stride.Rendering.Lights;

namespace TooLate;

/// <summary>
/// Round flow. Put this on the Camera entity next to <see cref="PlayerController"/> and <see cref="Flashlight"/>.
///  - Start Game asks for a difficulty: how long the flashlight lasts (<see cref="EasyBatteryTime"/>,
///    <see cref="MediumBatteryTime"/>, <see cref="HardBatteryTime"/>). On Easy the battery glows softly near the end.
///  - Two levels: 01 is the first room (rounds start at the player's spawn), 02 the Dining Room (rounds start at the
///    entity named <see cref="DiningRoomSpawnName"/>). Winning level 01 opens level 02; from then on Start Game (and
///    "Choose a level" after a won round) shows the level path, a photo card per level.
///  - Each round hides the battery at a random spot of its level: scene entities named "Battery Spot ..." in the first
///    room, "Dining Room Battery Spot ..." in the Dining Room, exactly as that entity's battery preview shows it in
///    Stride (see <see cref="BatterySpotPrefix"/>, <see cref="DiningRoomBatterySpotPrefix"/>).
///  - In the Dining Room the battery never glints or glows on Medium and Hard; Easy keeps the glint and the glow.
///  - Only the place the player is in is drawn: the scene's root entities <see cref="FirstRoomName"/> (also the menu
///    backdrop), <see cref="DiningRoomName"/> and <see cref="TutorialHallwayName"/> hold everything of each place, and
///    the models and lights of the other two are switched off (<see cref="ShowPlace"/>).
///  - When the flashlight dies the player has <see cref="DarkTimeLimit"/> seconds in the dark to find it (no timer is
///    shown), then dies (<see cref="PlayerController.Die"/>) and gets the "TOO LATE" screen.
///  - Look at the battery up close and press E to win. All menus and end screens work with their buttons alone; the only
///    key outside of play is Esc, which opens the pause menu (the mouse turns the view then, so no button can). After a
///    death one of the buttons shows where the battery was (<see cref="BatteryReveal"/>).
///  - How to Play sends the player down the scene's tutorial hallway instead: from the entity named
///    <see cref="TutorialSpawnName"/> to a battery standing at <see cref="TutorialBatterySpotName"/>.
///  - The main menu waits for the startup <see cref="LoadingScreen"/>; rounds and How to Play start behind a short
///    one too (<see cref="MinLoadingTime"/>), so play begins with every texture loaded and everything in the place drawn
///    once (<see cref="LoadingTour"/>): nothing is left that could stop the game for a moment later. A round's loading
///    screen ends with a volume icon on black, so the player has his sound up.
///  - Once in a while (1 in <see cref="TvStaticOdds"/> rounds) the old TVs (<see cref="TvStatic"/>) switch themselves
///    on to a dead channel for a while, at a random moment of the round.
///  - A few times in every round, fewer the shorter the light lasts, something crawls toward the player in the dark
///    (<see cref="Apparition"/>), or an eyeball hangs above or behind him (<see cref="FloatingEye"/>). Only the sounds and
///    the sudden cold give them away: the player sees his own breath (<see cref="ColdBreath"/>). The flashlight turns them
///    to dust; what isn't lit in time kills him. Quiet music plays under the round (<see cref="RoundAmbience"/>).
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
    /// <summary>
    /// Seconds of flashlight on each difficulty (picked when a round is started); then <see cref="DarkTimeLimit"/>
    /// seconds in the dark on all of them.
    /// </summary>
    public float EasyBatteryTime { get; set; } = 180f;
    public float MediumBatteryTime { get; set; } = 85f;
    public float HardBatteryTime { get; set; } = 70f;
    /// <summary>Easy only: the battery starts to glow softly this many seconds before the flashlight dies.</summary>
    public float EasyGlowTime { get; set; } = 25f;
    /// <summary>Brightness of the Easy glow at full strength (once the light is out).</summary>
    public float EasyGlowIntensity { get; set; } = 2f;
    /// <summary>Reach (meters) of the Easy glow around the battery.</summary>
    public float EasyGlowRadius { get; set; } = 1f;
    public Color3 EasyGlowColor { get; set; } = new Color3(1f, 0.82f, 0.55f);
    /// <summary>How much the flashlight flickers in the "How to play" hallway (it never runs down there), 0 to 1.</summary>
    public float TutorialFlicker { get; set; } = 0.3f;
    /// <summary>Max distance from the eyes to the battery to pick it up (meters).</summary>
    public float PickupDistance { get; set; } = 2.4f;
    /// <summary>How far off-center (degrees) the view may be, on top of the battery's pickup size, to pick it up.</summary>
    public float PickupAngle { get; set; } = 3f;
    /// <summary>
    /// Minimum edge length (meters) of the invisible box used to aim at and see the battery. A real AA battery is
    /// tiny, so this keeps it pickable when the player looks roughly at it without making it easier to spot.
    /// </summary>
    public float PickupBoxSize { get; set; } = 0.12f;
    /// <summary>
    /// Scene entities whose name starts with this are possible battery positions. Each one shows the battery model in
    /// Stride (a preview, removed when the game starts), and the round's battery appears exactly like it: the model's
    /// origin at the entity, turned by its rotation. Scale is ignored, so keep it at 1 or the preview is the wrong size.
    /// </summary>
    public string BatterySpotPrefix { get; set; } = "Battery Spot";
    /// <summary>Scene entity where "How to play" puts the player's feet (looking along -Z).</summary>
    public string TutorialSpawnName { get; set; } = "Tutorial Spawn";
    /// <summary>
    /// Scene entity where the "How to play" battery stands, placed like the battery spots (it shows the same preview in
    /// Stride; a quarter turn about Z stands the battery upright). Its name must not start with <see cref="BatterySpotPrefix"/>.
    /// </summary>
    public string TutorialBatterySpotName { get; set; } = "Tutorial Battery Spot";
    /// <summary>
    /// Root entities of the three places. Everything of a place (models, lights, TVs, markers) sits under its root; only
    /// the place the player is in is drawn.
    /// </summary>
    public string FirstRoomName { get; set; } = "First Room";
    public string DiningRoomName { get; set; } = "Dining Room";
    public string TutorialHallwayName { get; set; } = "Tutorial Hallway";
    /// <summary>Level 02: scene entities whose name starts with this are the Dining Room's battery spots.</summary>
    public string DiningRoomBatterySpotPrefix { get; set; } = "Dining Room Battery Spot";
    /// <summary>Level 02: scene entity where its rounds put the player's feet (looking along the entity's -Z).</summary>
    public string DiningRoomSpawnName { get; set; } = "Dining Room Spawn";
    /// <summary>Seconds the intro text stays on screen at round start.</summary>
    public float IntroDuration { get; set; } = 6f;
    /// <summary>
    /// Shortest time (seconds) the loading screen stays up when a round or How to Play starts, even when everything
    /// is already loaded.
    /// </summary>
    public float MinLoadingTime { get; set; } = 0.6f;
    /// <summary>
    /// Longest wait (seconds) for the textures behind a loading screen; play starts anyway after it. The time shaders
    /// compile (the first start on a PC) doesn't count.
    /// </summary>
    public float LoadingTimeout { get; set; } = 15f;
    /// <summary>Brightness of the faint glint on the battery while the flashlight beam is on it.</summary>
    public float GlintIntensity { get; set; } = 0.6f;
    /// <summary>Reach (meters) of the glint light; kept tiny so it shines on the battery, not a pool of floor around it.</summary>
    public float GlintRadius { get; set; } = 0.06f;
    /// <summary>
    /// The TVs (scene entities with a <see cref="TvStatic"/>) switch on by themselves in 1 of this many rounds: rolled
    /// once when a round starts (both levels, never in How to Play). They come on at a random moment from 10 seconds
    /// after the intro text until the dark runs out, all together. 0 = never.
    /// </summary>
    public int TvStaticOdds { get; set; } = 25;
    /// <summary>Shortest time (seconds) the TVs stay on.</summary>
    public float TvStaticMinDuration { get; set; } = 8f;
    /// <summary>Longest time (seconds) the TVs stay on.</summary>
    public float TvStaticMaxDuration { get; set; } = 15f;

    /// <summary>Main menu backdrop: where the camera lies on the floor (the eyes, world position).</summary>
    public Vector3 MenuCameraPosition { get; set; } = new Vector3(100f, 0.13f, -1f);
    /// <summary>
    /// Main menu backdrop camera angles in degrees: turn (X, yaw), look up/down (Y, pitch; negative looks down) and the
    /// tilt of the view (Z, roll; positive leans the view to the left, like a head lying on the floor).
    /// </summary>
    public Vector3 MenuCameraAngles { get; set; } = new Vector3(0f, -3f, 14f);
    /// <summary>Main menu backdrop: where the flashlight lies on the floor (its center, world position).</summary>
    public Vector3 MenuFlashlightPosition { get; set; } = new Vector3(100.28f, 0.02f, -1.55f);
    /// <summary>Main menu backdrop: turn of the flashlight on the floor in degrees (0 shines away from the camera, negative to the right).</summary>
    public float MenuFlashlightYaw { get; set; } = -45f;
    /// <summary>Plain text next to the main menu title (e.g. "DEMO" for the build sent to investors); empty hides it.</summary>
    public string TitleTag { get; set; } = "";
    /// <summary>Small text always shown in the bottom right corner of the screen (menus and rounds); empty hides it.</summary>
    public string VersionText { get; set; } = "Release Version 1.1";
    /// <summary>
    /// Dev-only mod menu (F1 during a round): battery spot, battery time left and battery ESP. Untick to turn it off.
    /// Release builds (the ones handed out) never have it. To remove it for good: delete ModMenu.cs and EspMarker.cs,
    /// the "Mod menu" region at the end of this class, and every line, block or member marked "Mod menu" (here and in
    /// Flashlight.cs).
    /// </summary>
    public bool ModMenuEnabled { get; set; } = true; // Mod menu
#if DEBUG
    private const bool DevBuild = true; // Mod menu
#else
    private const bool DevBuild = false; // Mod menu
#endif

    private enum RoundState
    {
        MainMenu, Loading, Playing, Paused,
        ModMenu, // Mod menu
        Dying, Won, Lost,
        Reveal, // after a loss: the camera shows where the battery was
        Tutorial, TutorialDone,
    }

    private const float EndFadeTime = 1.2f; // the end screens fade in over this many seconds
    private const float TvStaticDelay = 10f; // the TVs never switch on earlier than this many seconds after the intro
    private const int LevelCount = 2;

    /// <summary>The places under the root entities <see cref="FirstRoomName"/>, <see cref="DiningRoomName"/>, <see cref="TutorialHallwayName"/>.</summary>
    private enum Place { FirstRoom, DiningRoom, TutorialHallway }
    private const int PlaceCount = 3;
    private readonly List<ModelComponent>[] placeModels = { new(), new(), new() };
    private readonly List<LightComponent>[] placeLights = { new(), new(), new() };
    private readonly List<TvStatic>[] placeTvs = { new(), new(), new() };
    private Place? shownPlace; // null until the first ShowPlace: everything is drawn

    private PlayerController player;
    private Flashlight flashlight;
    private GameHud hud;
    private DeathEffects deathEffects;
    private GameMenu menu;
    private ModMenu modMenu; // Mod menu
    private GameOptions options;
    private LoadingScreen loadingScreen;
    private TextureStreamer textures;
    private readonly Random random = new();
    private readonly List<Entity> spots = new(); // level 01, the first room
    private readonly List<Entity> diningSpots = new(); // level 02, the Dining Room
    private Entity diningSpawn;
    /// <summary>The level of the current (or last) round: 1 = the first room, 2 = the Dining Room.</summary>
    private int level = 1;
    private readonly List<HitResult> hits = new();

    private RoundState state;
    private float roundTime;
    private float darkTime;
    private float endTime;
    private float deathTime;
    private string deathText;
    private Entity lastSpot;
    private Difficulty difficulty;

    // Loading screen (BeginLoading): what to do once it covers the screen, and once everything is loaded.
    private Action loadingPlace;
    private Action loadingStart;
    private bool volumeIconDue;
    private float loadingTime;
    private int loadedFrames;
    /// <summary>The camera lies on the floor for the main menu backdrop (<see cref="PlaceMenuView"/>).</summary>
    private bool menuBackdrop;

    // "How to play": the player is sent to the scene's tutorial hallway instead of the room.
    private Entity tutorialSpawn;
    private Entity tutorialBatterySpot;
    private readonly List<LedSign> signs = new();
    private readonly List<TvStatic> tvs = new();
    private Apparition apparition;
    private FloatingEye floatingEye;
    private RoundAmbience ambience;
    private ColdBreath coldBreath;
    private BatteryReveal reveal;
    private LoadingTour tour;
    /// <summary>Round time (seconds) when this round's TVs switch on; negative when they don't.</summary>
    private float tvStaticAt = -1f;
    private Vector3 roomSpawn;
    private float roomSpawnYaw;
    private bool inTutorial;

    private Entity battery;
    private StaticColliderComponent batteryCollider;
    private LightComponent glint;
    private LightComponent easyGlow;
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

        loadingScreen = Services.GetService<LoadingScreen>();
        textures = Services.GetService<TextureStreamer>();
        options = GameOptions.Load();
        options.Apply(this);

        // Root assets of the package (not referenced by the scene): the main menu and game over titles.
        var endTitleLayers = Content.Load<Texture>(EndTitleUrl);
        var deathTitle = new FilamentTitle(GraphicsDevice, Game.GraphicsContext, endTitleLayers);
        Content.Unload(endTitleLayers);
        hud = new GameHud(Font, TitleFont ?? Font, deathTitle, FpsFont ?? Font);
        var titleMask = Content.Load<Texture>(MenuTitleUrl);
        var menuTitle = new MenuTitle(GraphicsDevice, Game.GraphicsContext, titleMask);
        Content.Unload(titleMask);
        var levelCards = new Texture[LevelCount];
        for (var i = 0; i < LevelCount; i++) levelCards[i] = Content.Load<Texture>($"{LevelCardUrl}{i + 1:00}");
        menu = new GameMenu(Font, TitleFont ?? Font, menuTitle, Content.Load<Texture>(LevelPathUrl), levelCards, options,
            onStart: StartRound,
            onPlayAgain: BeginRound,
            onChooseLevel: () => ShowMainMenu(levelPath: true),
            onHowToPlay: StartTutorial,
            onResume: Resume,
            onMainMenu: ShowMainMenu,
            onQuit: Quit,
            onShowBattery: ShowBattery,
            onHideBattery: HideBatteryReveal,
            optionsChanged: OptionsChanged,
            titleTag: TitleTag,
            version: VersionText);
        hud.AddOverlay(menu.Root);
        if (ModMenuEnabled && DevBuild) // Mod menu
        {
            modMenu = new ModMenu(Font, TitleFont ?? Font, this, flashlight);
            hud.AddOverlay(modMenu.Root);
        }
        Entity.Scene.Entities.Add(hud.Entity);
        deathEffects = new DeathEffects(SceneSystem.GraphicsCompositor?.Game, Entity.Get<CameraComponent>());
        Entity.GetOrCreate<GameAudio>();
        ambience = Entity.GetOrCreate<RoundAmbience>();
        coldBreath = Entity.GetOrCreate<ColdBreath>();
        reveal = Entity.GetOrCreate<BatteryReveal>();
        tour = new LoadingTour(Entity, flashlight);

        roomSpawn = player.SpawnPosition;
        roomSpawnYaw = player.SpawnYaw;

        var rootScene = SceneSystem.SceneInstance.RootScene;
        CollectSceneParts(rootScene);
        spots.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        diningSpots.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        if (spots.Count == 0)
            Log.Error($"GameManager: no entities named \"{BatterySpotPrefix} ...\" in the scene, the battery spawns at the player.");
        CollectPlaces(rootScene);
        if (diningSpots.Count == 0 || diningSpawn == null)
            Log.Error($"GameManager: no entities named \"{DiningRoomBatterySpotPrefix} ...\" and \"{DiningRoomSpawnName}\" in the scene, level 02 starts in the first room.");
        if (tutorialSpawn == null || tutorialBatterySpot == null)
            Log.Error($"GameManager: no entities named \"{TutorialSpawnName}\" and \"{TutorialBatterySpotName}\" in the scene, How to Play does nothing.");
        if (apparition == null)
            Log.Error("GameManager: no entity with an Apparition in the scene, nothing crawls in the dark.");
        else if (floatingEye == null)
            Log.Error("GameManager: no entity with a FloatingEye in the scene, only the crawling creature comes.");
        else apparition.Eye = floatingEye;
        ShowControls();

        // Nothing runs until Start is clicked in the main menu, which shows once the startup loading screen is done.
        // The creatures and the whole first room are drawn behind that screen, so their textures and shaders are ready for
        // the menu's flickering light. The first round looks around once more, quickly: then its battery is there too.
        BeginLoading(null, () =>
        {
            ResetToMenuBackdrop();
            apparition?.ShowForLoading(Entity, placeModels[(int)Place.FirstRoom]);
            tour.Begin("Main menu", placeTvs[(int)Place.FirstRoom]);
        }, ShowMainMenu);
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
            case RoundState.Loading:
                UpdateLoading(dt);
                break;
            case RoundState.Playing:
            {
                if (escape)
                {
                    Pause();
                    break;
                }
                if (modMenu != null && Input.IsKeyPressed(options.Key(GameAction.ModMenu))) // Mod menu
                {
                    OpenModMenu();
                    break;
                }

                roundTime += dt;
                hud.IntroOpacity = IntroOpacity(roundTime);
                if (tvStaticAt >= 0f && roundTime >= tvStaticAt)
                {
                    tvStaticAt = -1f;
                    TurnTvsOn();
                }

                if (apparition is { HasCaughtPlayer: true })
                {
                    Lose(apparition.CaughtByEye ? StaredText : CaughtText);
                    break;
                }

                // The player is never shown how long is left: the light just dies, then the dark runs out.
                if (flashlight.IsDepleted)
                {
                    darkTime += dt;
                    if (darkTime >= DarkTimeLimit)
                    {
                        apparition?.EndRound();
                        Lose(DarkText);
                        break;
                    }
                }
                else darkTime = 0f; // the dark countdown restarts whenever the battery has charge again

                // No prompt: showing one would give the battery's position away. The key just works when aimed at it.
                // After the quiet start of the round the creature comes first: reaching for the battery before it has been
                // here brings it at once.
                if (Input.IsKeyPressed(options.Key(GameAction.PickUp)) && CanTakeBattery())
                {
                    if (apparition is { IsDue: true }) apparition.Hurry();
                    else Win();
                }
                break;
            }
            case RoundState.ModMenu: // Mod menu
                if (Input.IsKeyPressed(options.Key(GameAction.ModMenu))) CloseModMenu();
                break;
            case RoundState.Dying:
                // Esc is ignored during the fall; the "TOO LATE" screen comes once the player has hit the floor.
                if (player.IsDeathAnimationDone)
                {
                    state = RoundState.Lost;
                    player.MouseCaptured = false;
                    apparition?.EndRound(); // it stays with the body during the fall
                    hud.ShowEnd(won: false, deathText);
                }
                break;
            case RoundState.Tutorial:
                if (escape)
                {
                    Pause();
                    break;
                }
                roundTime += dt;
                hud.IntroOpacity = IntroOpacity(roundTime);
                if (Input.IsKeyPressed(options.Key(GameAction.PickUp)) && CanTakeBattery()) FinishTutorial();
                break;
            case RoundState.Won:
            case RoundState.Lost:
                endTime += dt;
                hud.UpdateEnd(MathUtil.Clamp(endTime / EndFadeTime, 0f, 1f), dt);
                // The buttons come once the screen is fully there, so a click from the round doesn't hit one.
                var buttons = state == RoundState.Won ? GameMenu.Screen.Won : GameMenu.Screen.Lost;
                if (endTime >= EndFadeTime && menu.Current != buttons) menu.Show(buttons);
                break;
        }

        if (menuBackdrop && !tour.IsRunning) PlaceMenuView((float)Game.UpdateTime.Total.TotalSeconds);
        menu.Update(Input, dt);
        modMenu?.Update(Input, roundActive: state is RoundState.Playing or RoundState.ModMenu); // Mod menu
        UpdateFpsCounter();
        UpdateGlint();
        UpdateEasyGlow();
        UpdateVision(dt);
        hud.SetBattery(flashlight.BatteryFraction, (float)Game.UpdateTime.Total.TotalSeconds);
        GameAudio.Paused = state is RoundState.Paused or RoundState.ModMenu;
        var inRound = !inTutorial && state is RoundState.Playing or RoundState.Paused or RoundState.ModMenu;
        ambience.Active = inRound;
        ambience.Hushed = apparition is { IsNear: true };
        coldBreath.Active = inRound && apparition is { IsHunting: true };
    }

    // =====================================================================
    /// <summary>Starts a round of <paramref name="newLevel"/> (1 = the first room), picked in the menus.</summary>
    private void StartRound(int newLevel)
    {
        level = Math.Clamp(newLevel, 1, LevelCount);
        BeginRound();
    }

    /// <summary>
    /// A round of the current level at the difficulty picked in the menu (also "Play again" after a round), after a short
    /// loading screen and the volume icon: the battery time only starts after them.
    /// </summary>
    private void BeginRound()
    {
        difficulty = options.Difficulty;
        BeginLoading(LoadingText, () =>
        {
            flashlight.BatteryDuration = BatteryTime(difficulty);
            if (DiningRoomPlayable)
            {
                var (spawnAt, yaw) = MarkerPose(diningSpawn);
                PlaceLevel(tutorial: false, spawnAt, yaw);
            }
            else PlaceLevel(tutorial: false, roomSpawn, roomSpawnYaw);
            HideBattery();
            var place = (int)shownPlace.Value;
            apparition?.ShowForLoading(Entity, placeModels[place]);
            reveal.ShowForLoading(battery, batteryCenter, placeModels[place], placeLights[place]);
            tour.Begin(placeModels[place], placeTvs[place]);
        }, () =>
        {
            StartLevel(RoundState.Playing, RoundIntro);
            flashlight.Draining = true;
            RollTvStatic();
            apparition?.BeginRound(player, flashlight, () => battery != null ? batteryCenter : null, placeModels[(int)shownPlace.Value], difficulty);
        }, volumeIcon: true);
    }

    /// <summary>
    /// "How to play": the player walks down the tutorial hallway to the battery on the table under the LED sign. The
    /// flashlight flickers a little but never runs down, so there is no dark and no death; taking the battery ends it.
    /// </summary>
    private void StartTutorial()
    {
        if (tutorialSpawn == null || tutorialBatterySpot == null) return;
        BeginLoading(LoadingText, () =>
        {
            // The marker's position and facing, so turning the hallway's root in Stride turns the start too.
            var (spawnAt, yaw) = MarkerPose(tutorialSpawn);
            PlaceLevel(tutorial: true, spawnAt, yaw);

            tutorialBatterySpot.Transform.UpdateWorldMatrix();
            tutorialBatterySpot.Transform.WorldMatrix.Decompose(out _, out Quaternion rotation, out var position);
            SpawnBattery(position, rotation);
            tour.Begin(placeModels[(int)Place.TutorialHallway], placeTvs[(int)Place.TutorialHallway]);
        }, () =>
        {
            StartLevel(RoundState.Tutorial, TutorialIntro);
            flashlight.ExtraFlicker = TutorialFlicker;
        });
    }

    /// <summary>
    /// The loading screen: it covers the screen, then <paramref name="place"/> sets the world up behind it (the camera
    /// already shows the new view, so its textures and shaders load), and once every texture is in (or after
    /// <see cref="LoadingTimeout"/>) <paramref name="start"/> begins play while the screen fades out.
    /// <paramref name="text"/> is the screen's caption; null keeps the startup screen that is already up.
    /// <paramref name="volumeIcon"/> shows the volume icon for a second in between.
    /// </summary>
    private void BeginLoading(string text, Action place, Action start, bool volumeIcon = false)
    {
        if (loadingScreen == null) // launched without it (e.g. from a tool): nothing to wait for
        {
            place();
            start();
            return;
        }
        if (text != null) loadingScreen.Show(text);
        state = RoundState.Loading;
        loadingPlace = place;
        loadingStart = start;
        volumeIconDue = volumeIcon;
        loadingTime = 0f;
        loadedFrames = 0;
        flashlight.Draining = false;
        player.InputEnabled = false;
        player.MouseCaptured = false;
        menu.Show(GameMenu.Screen.None);
    }

    private void UpdateLoading(float dt)
    {
        if (loadingPlace != null)
        {
            if (!loadingScreen.IsCovering) return; // still fading in over the old view
            var place = loadingPlace;
            loadingPlace = null;
            place();
            return;
        }
        if (loadingScreen.IsShowingVolumeIcon) return;

        // The frames drawn behind the screen request the shaders: the battery camera's view, then a look all around the
        // place. Once nothing is loading or compiling any more, a few more frames of the player's own view.
        var compiling = loadingScreen.CompilingShaders;
        var idle = (textures?.IsSettled ?? true) && !compiling && !reveal.IsRunning;
        if (!compiling) loadingTime += dt;
        if (!reveal.IsRunning) tour.Update(idle);
        loadedFrames = idle && !tour.IsRunning ? loadedFrames + 1 : 0;
        var loaded = loadedFrames >= 3 && loadingTime >= MinLoadingTime;
        if (!loaded && loadingTime < LoadingTimeout) return;

        tour.End();
        if (volumeIconDue)
        {
            volumeIconDue = false;
            loadingScreen.ShowVolumeIcon();
            return;
        }
        if (!loaded) Log.Warning($"GameManager: still loading after {LoadingTimeout} s, starting anyway.");
        var start = loadingStart;
        loadingStart = null;
        loadingScreen.Hide();
        start();
    }

    /// <summary>Where a marker entity puts the player: its world position, and the yaw facing along its -Z axis.</summary>
    private static (Vector3 Position, float Yaw) MarkerPose(Entity marker)
    {
        marker.Transform.UpdateWorldMatrix();
        marker.Transform.WorldMatrix.Decompose(out _, out Quaternion rotation, out var position);
        var facing = Vector3.Transform(-Vector3.UnitZ, rotation);
        return (position, MathUtil.RadiansToDegrees(MathF.Atan2(-facing.X, -facing.Z)));
    }

    /// <summary>
    /// Puts the player at <paramref name="spawn"/> facing <paramref name="yaw"/> (degrees, see
    /// <see cref="PlayerController.SpawnYaw"/>) with a full flashlight in hand, still and without HUD until
    /// <see cref="StartLevel"/>.
    /// </summary>
    private void PlaceLevel(bool tutorial, Vector3 spawn, float yaw)
    {
        reveal.End();
        inTutorial = tutorial;
        menuBackdrop = false;
        ShowPlace(tutorial ? Place.TutorialHallway : DiningRoomPlayable ? Place.DiningRoom : Place.FirstRoom);
        player.SpawnPosition = spawn;
        player.SpawnYaw = yaw;
        player.Respawn();
        flashlight.ExtraFlicker = 0f;
        flashlight.TakeFromFloor();
        flashlight.Recharge();
        StopTvStatic();
        apparition?.EndRound();

        hud.HideEnd();
        hud.BatteryVisible = false;
        HideRoundHud();
    }

    /// <summary>Starts play where <see cref="PlaceLevel"/> put the player: input, timers and the round HUD.</summary>
    private void StartLevel(RoundState newState, string intro)
    {
        player.InputEnabled = true;
        player.MouseCaptured = true;

        state = newState;
        roundTime = 0f;
        darkTime = 0f;
        endTime = 0f;

        menu.Show(GameMenu.Screen.None);
        hud.BatteryVisible = true;
        hud.CrosshairVisible = true;
        hud.IntroTitle = intro;
        hud.IntroOpacity = 1f;
    }

    /// <summary>The tutorial's battery was taken: the "Nice job" screen, with the way back to the main menu.</summary>
    private void FinishTutorial()
    {
        state = RoundState.TutorialDone;
        RemoveBattery();
        player.InputEnabled = false;
        player.MouseCaptured = false;
        HideRoundHud();
        hud.BatteryVisible = false;
        menu.Show(GameMenu.Screen.TutorialDone);
    }

    private float BatteryTime(Difficulty level) => level switch
    {
        Difficulty.Easy => EasyBatteryTime,
        Difficulty.Hard => HardBatteryTime,
        _ => MediumBatteryTime,
    };

    /// <summary>A setting changed in the menus: apply it, and show the current keys where the game names them.</summary>
    private void OptionsChanged()
    {
        options.Apply(this);
        ShowControls();
    }

    /// <summary>The current keys in the HUD hints and on the LED signs.</summary>
    private void ShowControls()
    {
        hud.IntroControls = Controls.HintLine(options);
        foreach (var sign in signs) sign.SetKeyNames(action => Controls.KeyName(options.Key(action)));
    }

    /// <summary>
    /// Main menu: abandons any round; nothing drains or counts and the cursor is free. Behind it the camera lies on the
    /// floor in the middle of the room, looking at the flashlight flickering on the floor (<see cref="PlaceMenuView"/>).
    /// <paramref name="levelPath"/> opens it on the level path (after a won round) instead of the main column.
    /// </summary>
    private void ShowMainMenu() => ShowMainMenu(levelPath: false);

    private void ShowMainMenu(bool levelPath)
    {
        ResetToMenuBackdrop();
        state = RoundState.MainMenu;
        menu.Show(levelPath ? GameMenu.Screen.Levels : GameMenu.Screen.Main);
    }

    /// <summary>The world behind the main menu: no round, the camera on the floor next to the flashlight.</summary>
    private void ResetToMenuBackdrop()
    {
        reveal.End();
        ShowPlace(Place.FirstRoom);
        menuBackdrop = true;
        inTutorial = false;
        flashlight.ExtraFlicker = 0f;
        player.SpawnPosition = roomSpawn;
        player.SpawnYaw = roomSpawnYaw;
        player.Respawn(); // up again and out of the backdrop's view (behind the camera)
        player.InputEnabled = false;
        player.MouseCaptured = false;
        flashlight.Draining = false;
        flashlight.Recharge();
        RemoveBattery();
        StopTvStatic();
        apparition?.EndRound();

        hud.HideEnd();
        hud.BatteryVisible = false;
        HideRoundHud();
        PlaceMenuView((float)Game.UpdateTime.Total.TotalSeconds);
    }

    private const string EndTitleUrl = "UI/EndTitle";
    private const string MenuTitleUrl = "UI/MenuTitle";
    private const string LevelPathUrl = "UI/LevelPath";
    private const string LevelCardUrl = "UI/LevelCard"; // + the level number, 01, 02, ...
    private const string RoundIntro = "Find a hidden battery around the room before your flashlight goes out";
    private const string TutorialIntro = "How to play: walk to the end of the hallway and grab the battery";
    private const string LoadingText = "Loading";
    private const string DarkText = "The flashlight died, and the dark found you first.";
    private const string CaughtText = "You heard it coming. You never saw it.";
    private const string StaredText = "You felt it watching. You never found it.";

    /// <summary>
    /// The main menu backdrop: the flashlight on the floor and the camera lying next to it, tilted, breathing slowly.
    /// Runs after PlayerController has placed the camera this frame, so this pose wins.
    /// </summary>
    private void PlaceMenuView(float time)
    {
        if (!flashlight.IsOnFloor)
            flashlight.LayOnFloor(MenuFlashlightPosition, Quaternion.RotationY(MathUtil.DegreesToRadians(MenuFlashlightYaw)));

        var breath = MathF.Sin(time * 1.3f);
        var angles = MenuCameraAngles;
        Entity.Transform.Position = MenuCameraPosition + new Vector3(0f, 0.004f * breath, 0f);
        Entity.Transform.Rotation = Quaternion.RotationYawPitchRoll(
            MathUtil.DegreesToRadians(angles.X),
            MathUtil.DegreesToRadians(angles.Y + 0.4f * breath),
            MathUtil.DegreesToRadians(angles.Z));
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
        state = inTutorial ? RoundState.Tutorial : RoundState.Playing;
        flashlight.Draining = !inTutorial;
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
        StopTvStatic();
        apparition?.EndRound();
        flashlight.Draining = false;
        flashlight.Recharge();
        player.InputEnabled = false;
        player.MouseCaptured = false;
        HideRoundHud();

        // The battery is in the player's pocket now.
        RemoveBattery();
        var time = GameHud.FormatTime(roundTime);
        var subtitle = darkTime > 0f ? $"Found in the dark, after {time}." : $"Found in {time}.";
        if (level < LevelCount && options.UnlockedLevel <= level)
        {
            options.UnlockedLevel = level + 1;
            options.Save();
            subtitle += " A new room has opened.";
        }
        hud.ShowEnd(won: true, subtitle);
    }

    /// <summary>The player dies; <paramref name="reason"/> is the line under "TOO LATE".</summary>
    private void Lose(string reason)
    {
        state = RoundState.Dying;
        deathText = reason;
        StopTvStatic();
        deathTime = 0f;
        flashlight.Draining = false;
        player.InputEnabled = false;
        player.Die();
        HideRoundHud();
    }

    /// <summary>After a death: the end screen makes way for the room and the camera goes to where the battery was.</summary>
    private void ShowBattery()
    {
        if (state != RoundState.Lost || battery == null) return;
        state = RoundState.Reveal;
        hud.HideEnd();
        hud.BatteryVisible = false;
        menu.Show(GameMenu.Screen.Reveal);
        var place = (int)shownPlace.Value;
        reveal.Begin(battery, batteryCenter, placeModels[place], placeLights[place]);
    }

    /// <summary>Back from <see cref="ShowBattery"/> to the "TOO LATE" screen.</summary>
    private void HideBatteryReveal()
    {
        reveal.End();
        state = RoundState.Lost;
        hud.ReturnToEnd();
        menu.Show(GameMenu.Screen.Lost);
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
            case RoundState.Reveal:
                deathTime += dt;
                flashlight.VisionScale = 0f;
                deathEffects.Update(dt, 1f, deathTime, state == RoundState.Dying ? 0f : MathUtil.Clamp(endTime / EndFadeTime, 0f, 1f));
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
    /// <summary>
    /// The round's roll for the TVs (1 in <see cref="TvStaticOdds"/>): on a hit they switch on at a random moment from
    /// <see cref="TvStaticDelay"/> seconds after the intro until shortly before the dark runs out.
    /// </summary>
    private void RollTvStatic()
    {
        tvStaticAt = -1f;
        if (ShownTvs.Count == 0) return;
        if (TvStaticOdds <= 0 || random.Next(TvStaticOdds) != 0)
        {
            Log.Info($"GameManager: TV static roll (1 in {TvStaticOdds}): no.");
            return;
        }
        var earliest = IntroDuration + TvStaticDelay;
        var latest = Math.Max(earliest, flashlight.BatteryDuration + DarkTimeLimit - 2f);
        tvStaticAt = earliest + (latest - earliest) * (float)random.NextDouble();
        Log.Info($"GameManager: TV static roll (1 in {TvStaticOdds}): hit, the TVs switch on at {tvStaticAt:0.0} s.");
    }

    /// <summary>The TVs of the place the player is in (the other places are not drawn, and their TVs stay off).</summary>
    private List<TvStatic> ShownTvs => shownPlace is { } place ? placeTvs[(int)place] : tvs;

    /// <summary>
    /// Every TV of the player's place on together, for a random <see cref="TvStaticMinDuration"/>..<see cref="TvStaticMaxDuration"/> seconds.
    /// </summary>
    private void TurnTvsOn()
    {
        var min = Math.Min(TvStaticMinDuration, TvStaticMaxDuration);
        var duration = min + (Math.Max(TvStaticMinDuration, TvStaticMaxDuration) - min) * (float)random.NextDouble();
        var shown = ShownTvs;
        foreach (var tv in shown) tv.TurnOn(duration);
        Log.Info($"GameManager: {shown.Count} TVs on for {duration:0.0} s.");
    }

    /// <summary>The round is over (or never started): every TV dark now, and none due later.</summary>
    private void StopTvStatic()
    {
        tvStaticAt = -1f;
        foreach (var tv in tvs) tv.TurnOff(immediate: true);
    }

    // =====================================================================
    /// <summary>
    /// Finds the battery spots, the tutorial's spawn and battery spot, the LED signs (they show keys), the TVs that can
    /// show static and the two creatures.
    /// </summary>
    private void CollectSceneParts(Scene scene)
    {
        foreach (var entity in scene.Entities) CollectSceneParts(entity);
        foreach (var child in scene.Children) CollectSceneParts(child);
    }

    private void CollectSceneParts(Entity entity)
    {
        if (entity.Name != null && entity.Name.StartsWith(BatterySpotPrefix, StringComparison.OrdinalIgnoreCase))
        {
            spots.Add(entity);
            entity.Remove<ModelComponent>(); // the battery preview for Stride; the real one is spawned when needed
        }
        else if (entity.Name == TutorialSpawnName)
            tutorialSpawn = entity;
        else if (entity.Name == TutorialBatterySpotName)
        {
            tutorialBatterySpot = entity;
            entity.Remove<ModelComponent>();
        }
        else if (entity.Name != null && entity.Name.StartsWith(DiningRoomBatterySpotPrefix, StringComparison.OrdinalIgnoreCase)
                 && entity.Get<ModelComponent>() != null) // not the folder "Dining Room Battery Spots" they are in
        {
            diningSpots.Add(entity);
            entity.Remove<ModelComponent>();
        }
        else if (entity.Name == DiningRoomSpawnName)
            diningSpawn = entity;
        if (entity.Get<LedSign>() is { } sign) signs.Add(sign);
        if (entity.Get<TvStatic>() is { } tv) tvs.Add(tv);
        if (entity.Get<Apparition>() is { } creature) apparition = creature;
        if (entity.Get<FloatingEye>() is { } eye) floatingEye = eye;
        foreach (var child in entity.Transform.Children) CollectSceneParts(child.Entity);
    }

    /// <summary>The current level is the Dining Room and its spawn and spots are in the scene.</summary>
    private bool DiningRoomPlayable => level == 2 && diningSpawn != null && diningSpots.Count > 0;

    /// <summary>The battery spots of the current level.</summary>
    private List<Entity> LevelSpots => DiningRoomPlayable ? diningSpots : spots;

    /// <summary>
    /// Sorts the models, lights and TVs under the three place roots by place, for <see cref="ShowPlace"/>. The TV screens'
    /// models are left to their <see cref="TvStatic"/> (hidden while the TV is off).
    /// </summary>
    private void CollectPlaces(Scene scene)
    {
        var found = 0;
        foreach (var root in scene.Entities)
        {
            Place place;
            if (root.Name == FirstRoomName) place = Place.FirstRoom;
            else if (root.Name == DiningRoomName) place = Place.DiningRoom;
            else if (root.Name == TutorialHallwayName) place = Place.TutorialHallway;
            else continue;
            CollectPlace(root, (int)place);
            found++;
        }
        if (found < PlaceCount)
            Log.Error($"GameManager: the root entities \"{FirstRoomName}\", \"{DiningRoomName}\" and \"{TutorialHallwayName}\" are not all in the scene, every other place stays drawn.");
    }

    private void CollectPlace(Entity entity, int place)
    {
        if (entity.Get<TvStatic>() is { } tv) placeTvs[place].Add(tv);
        else placeModels[place].AddRange(entity.GetAll<ModelComponent>());
        placeLights[place].AddRange(entity.GetAll<LightComponent>());
        foreach (var child in entity.Transform.Children) CollectPlace(child.Entity, place);
    }

    /// <summary>
    /// Draws only <paramref name="place"/>: the models and lights of the other places are switched off, so looking toward
    /// them costs nothing (the engine has no occlusion culling, so walls don't hide them otherwise). Their colliders stay.
    /// </summary>
    private void ShowPlace(Place place)
    {
        if (shownPlace == place) return;
        shownPlace = place;
        for (var p = 0; p < PlaceCount; p++)
        {
            var shown = p == (int)place;
            foreach (var model in placeModels[p]) model.Enabled = shown;
            foreach (var light in placeLights[p]) light.Enabled = shown;
        }
    }

    /// <summary>Hides the round's battery at a random spot of the current level, never the same one twice in a row.</summary>
    private void HideBattery()
    {
        Vector3 position;
        var rotation = Quaternion.Identity;
        var levelSpots = LevelSpots;
        if (levelSpots.Count > 0)
        {
            Entity spot = null;
            if (ForcedSpot != null && levelSpots.Contains(ForcedSpot)) spot = ForcedSpot; // Mod menu
            if (spot == null)
            {
                // Never the same spot twice in a row.
                do spot = levelSpots[random.Next(levelSpots.Count)];
                while (levelSpots.Count > 1 && spot == lastSpot);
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
        SpawnBattery(position, rotation);
    }

    /// <summary>Puts the battery at <paramref name="position"/> (its bottom center), replacing the current one.</summary>
    private void SpawnBattery(Vector3 position, Quaternion rotation)
    {
        RemoveBattery();
        battery = new Entity("Battery");
        battery.Transform.Position = position;
        battery.Transform.Rotation = rotation;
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

        // Faint glint: a tiny short-range light only switched on while the flashlight beam is on the battery. The Dining
        // Room gives nothing away on Medium and Hard: no glint there.
        if (inTutorial || level == 1 || difficulty == Difficulty.Easy)
        {
            var glintEntity = new Entity("Battery Glint") { Transform = { Position = localCenter + new Vector3(0f, size.Y * 0.5f + 0.02f, 0f) } };
            glint = new LightComponent { Type = new LightPoint { Radius = GlintRadius }, Intensity = 0f, Enabled = false };
            glintEntity.Add(glint);
            battery.AddChild(glintEntity);
        }

        // Easy: a soft glow around the battery as the light runs out (UpdateEasyGlow), to help find it in time. Just
        // above it (world up, whichever way the battery lies), so the battery itself catches the light too.
        if (!inTutorial && difficulty == Difficulty.Easy)
        {
            var above = Vector3.Transform(new Vector3(0f, 0.08f, 0f), Quaternion.Invert(rotation));
            var glowEntity = new Entity("Battery Easy Glow") { Transform = { Position = localCenter + above } };
            easyGlow = new LightComponent
            {
                Type = new LightPoint { Radius = EasyGlowRadius, Color = new ColorRgbProvider(EasyGlowColor) },
                Intensity = 0f,
                Enabled = false,
            };
            glowEntity.Add(easyGlow);
            battery.AddChild(glowEntity);
        }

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
        easyGlow = null;
    }

    #region Mod menu (dev only)
    /// <summary>Every possible battery position of the current level, sorted by name.</summary>
    internal IReadOnlyList<Entity> BatterySpots => LevelSpots;
    /// <summary>When set, every battery spawns at this spot instead of a random one.</summary>
    internal Entity ForcedSpot { get; set; }
    /// <summary>The spot the current battery is at; null when there is no battery (or no spots, so it is at the player).</summary>
    internal Entity CurrentSpot => battery != null ? lastSpot : null;
    /// <summary>World position of the battery's center, or null when there is no battery.</summary>
    internal Vector3? BatteryPosition => battery != null ? batteryCenter : null;

    /// <summary>Hides the current battery again: at <see cref="ForcedSpot"/>, or at a new random spot when unset.</summary>
    internal void RespawnBattery()
    {
        if (battery != null) HideBattery();
    }

    /// <summary>Starts the dying process over: the battery dies right now and the round resumes, so the whole death can be watched.</summary>
    internal void StartDying()
    {
        flashlight.Recharge(); // restarts the eyes' adjustment to the dark too
        flashlight.BatteryRemaining = 0f;
        darkTime = 0f;
        CloseModMenu();
    }

    /// <summary>The TVs switch on right now for one random duration (pressed again while on: that time starts over), and the round resumes.</summary>
    internal void TvStaticNow()
    {
        TurnTvsOn();
        CloseModMenu();
    }

    /// <summary>The crawling creature comes for the player right now (even if it already did this round), and the round resumes.</summary>
    internal void ApparitionNow()
    {
        apparition?.AppearNow();
        CloseModMenu();
    }

    /// <summary>The same with the eyeball.</summary>
    internal void FloatingEyeNow()
    {
        apparition?.AppearNow(eye: true);
        CloseModMenu();
    }

    /// <summary>Pauses the round like Esc, but shows the mod panel instead of the pause panel.</summary>
    private void OpenModMenu()
    {
        Pause();
        menu.Show(GameMenu.Screen.None);
        state = RoundState.ModMenu;
        modMenu.Open(options.Key(GameAction.ModMenu));
    }

    internal void CloseModMenu()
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
        if (state is RoundState.Playing or RoundState.Tutorial && !flashlight.IsDepleted) // the battery is lit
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

    /// <summary>
    /// Easy: from <see cref="EasyGlowTime"/> seconds before the light dies the battery glows, faint at first and slowly
    /// breathing, at full strength once the light is out.
    /// </summary>
    private void UpdateEasyGlow()
    {
        if (easyGlow == null) return;
        if (state == RoundState.Reveal) // it glows by itself there
        {
            easyGlow.Enabled = false;
            return;
        }
        var t = EasyGlowTime > 0f ? 1f - flashlight.BatteryRemaining / EasyGlowTime : 1f;
        var strength = MathUtil.SmoothStep(MathUtil.Clamp(t, 0f, 1f));
        var breath = 0.75f + 0.25f * MathF.Sin((float)Game.UpdateTime.Total.TotalSeconds * 2.2f);
        easyGlow.Enabled = strength > 0.001f;
        easyGlow.Intensity = EasyGlowIntensity * strength * breath;
    }
}
