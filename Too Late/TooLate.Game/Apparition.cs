using System;
using System.Collections.Generic;
using Stride.Animations;
using Stride.Audio;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Media;
using Stride.Physics;

namespace TooLate;

/// <summary>
/// The creature: once in every round it starts somewhere behind or beside the player and crawls toward him over the floor.
/// It is never shown or announced; he only hears it (breathing, hands and body on the floor, in 3D) and has
/// <see cref="TimeToLight"/> seconds to put the flashlight on it, and to keep it there for a moment
/// (<see cref="LitTime"/>). Lit in time it flinches and turns to dust (<see cref="DustDissolve"/>); otherwise it reaches
/// him and <see cref="HasCaughtPlayer"/> turns true.
/// Put it on the creature's own root entity in the scene, next to its model, its <see cref="AnimationComponent"/> with a
/// clip named <see cref="CrawlClip"/> and the <see cref="DustDissolve"/>. It hides itself until it is needed.
/// It comes several times in a round, always as a surprise: how often, when and from where is rolled anew.
/// <see cref="GameManager"/> starts and ends it with the rounds.
/// Some of its visits are made by the other creature instead (<see cref="Eye"/>, <see cref="EyeShare"/>), so there is
/// never more than one of them at a time, and always some quiet in between.
/// </summary>
/// <remarks>
///  - When: not in the first 20 seconds or so. Then at a random moment, or as soon as the player comes near the battery,
///    so from then on he can't take it before it has been here once. After every visit it stays away for a random quiet
///    stretch, and it never comes with less than <see cref="MinimumLight"/> seconds of light left: a visit that doesn't
///    fit any more is left out.
///  - Where: on free floor the player can walk to, out of his view and his beam, with a clear line to his eyes, and not
///    where it came from the last few times, nor from the direction of the last one. <see cref="CrawlMap"/> knows the
///    free floor and the way to the player.
///  - Its speed follows from the way and the time that are left, in irregular bursts, so it arrives when the time is up.
///  - Time, sound and movement stand still while the game is paused (<see cref="GameAudio.Paused"/>).
/// </remarks>
public class Apparition : SyncScript
{
    /// <summary>Name of the looped clip in the entity's <see cref="AnimationComponent"/>.</summary>
    private const string CrawlClip = "Crawl";
    // Variations of its sounds: Assets/Audio/Crawl1..10 and so on (root assets of the package).
    private const int CrawlSounds = 10;
    private const int AttackSounds = 3;
    private const int VanishSounds = 4;
    /// <summary>Seconds between two sounds of its hands and body on the floor while it moves, far away and at arm's reach.</summary>
    private const float CrawlSoundFar = 0.9f, CrawlSoundNear = 0.6f;
    /// <summary>Seconds the breathing takes to break off.</summary>
    private const float BreathingFade = 0.1f;

    /// <summary>The beam counts as "on the creature" from this share of its full brightness (a flicker's dark gaps don't).</summary>
    private const float MinimumBeam = 0.15f;
    /// <summary>How far around the head, the back and the hips the beam still touches the body (meters).</summary>
    private const float BodyGirth = 0.2f;
    /// <summary>It comes at the latest when the player is this much farther (meters) from the battery than he can reach.</summary>
    private const float PickupMargin = 0.5f;
    /// <summary>When the player is about to take the battery, or the mod menu calls it, it looks this long (seconds) for a good place before it takes any.</summary>
    private const float Patience = 0.5f;
    /// <summary>
    /// It keeps this far (meters, and degrees as the player sees it) from where it came from the last time in the round.
    /// When it finds nothing for long (he sits in a corner with one way in), down to <see cref="LeastOther"/> of that.
    /// </summary>
    private const float OtherPlace = 2.5f, OtherDirection = 50f, LeastOther = 0.4f;
    /// <summary>Only what is this much (meters) closer than the flashlight's range counts as within reach of the light.</summary>
    private const float RangeMargin = 1f;
    /// <summary>The flashlight is held about this far (meters) below the eyes.</summary>
    private const float HandDrop = 0.25f;
    /// <summary>Longest time (seconds) the battery can't be taken because the creature is due and finds no place to start from.</summary>
    private const float LongestDelay = 3f;
    /// <summary>Seconds between two looks at the way to the player.</summary>
    private const float PathInterval = 0.2f;
    /// <summary>For this long before the end it doesn't stop any more.</summary>
    private const float FinalRush = 1.3f;
    /// <summary>Share of the time it moves; the rest it lies still and breathes.</summary>
    private const float MovingShare = 0.75f;
    private const float Acceleration = 9f;
    /// <summary>How deep (meters) its limbs may go into furniture when it swings around.</summary>
    private const float DeepestTouch = 0.15f;
    /// <summary>How fast it swings its body around (radians per second).</summary>
    private const float TurnSpeed = 4.7f;
    /// <summary>The flinch: for a moment the clip runs backward and the body moves back with it, so the hands stay planted.</summary>
    private const float FlinchTime = 0.15f, FlinchClipSpeed = -1.3f;
    /// <summary>Clip speed after the flinch and when it has the player (it trembles), and the least while it lies still between two bursts.</summary>
    private const float TrembleClipSpeed = 0.1f, RestClipSpeed = 0.05f;
    /// <summary>
    /// The crawling body seen from above: how far (meters) ahead of the model's origin, and how far it reaches to each side
    /// there with a little air (hands, elbows, waist, knees, feet).
    /// </summary>
    private static readonly (float Ahead, float Width)[] Girth = { (0.7f, 0.53f), (0.35f, 0.6f), (0f, 0.54f), (-0.3f, 0.56f), (-0.6f, 0.42f) };
    /// <summary>
    /// Share of <see cref="TimeToLight"/> that the player could light it: if furniture hid it or it was out of the light's
    /// reach for longer, the end waits (at most for <see cref="TimeToLight"/> again), so he always had his chance.
    /// </summary>
    private const float FairShare = 0.7f;
    /// <summary>Places of the last appearances it keeps away from.</summary>
    private const int RememberedPlaces = 6;

    /// <summary>Everything that blocks light and movement: not the player's capsule, the dropped flashlight or its head sphere, and no triggers.</summary>
    private const CollisionFilterGroupFlags Solid = CollisionFilterGroupFlags.AllFilter
        & ~(CollisionFilterGroupFlags.CharacterFilter | CollisionFilterGroupFlags.CustomFilter1 | CollisionFilterGroupFlags.CustomFilter2);

    // ---------------- When ----------------
    /// <summary>Seconds the player has from the first sound to put the light on it.</summary>
    public float TimeToLight { get; set; } = 10f;
    /// <summary>
    /// How often it wants to come in a round on each difficulty; every round it is this number, one less or one more.
    /// Fewer come when the light doesn't last for that many visits with the quiet in between.
    /// </summary>
    public int VisitsEasy { get; set; } = 5;
    public int VisitsMedium { get; set; } = 5;
    public int VisitsHard { get; set; } = 4;
    /// <summary>Nothing brings it earlier than this many seconds into the round: a random time between the two, rolled every round.</summary>
    public float FirstVisitMin { get; set; } = 16f;
    public float FirstVisitMax { get; set; } = 25f;
    /// <summary>After that time the first visit comes within this share of the flashlight's time, if the battery doesn't bring it sooner.</summary>
    public float FirstVisitSpread { get; set; } = 0.05f;
    /// <summary>
    /// Seconds of quiet from the moment its last dust is gone until it may come again: a random time between the two,
    /// rolled after every visit. Easy has light enough for longer ones.
    /// </summary>
    public float QuietMin { get; set; } = 7f;
    public float QuietMax { get; set; } = 14f;
    public float QuietMinEasy { get; set; } = 9f;
    public float QuietMaxEasy { get; set; } = 40f;
    /// <summary>
    /// The first visit comes at once when the player is this close (meters) to the battery: a random distance between the
    /// two, rolled every round.
    /// </summary>
    public float NearBatteryMin { get; set; } = 3.5f;
    public float NearBatteryMax { get; set; } = 6f;
    /// <summary>It never comes with less than this many seconds of light left.</summary>
    public float MinimumLight { get; set; } = 12f;
    /// <summary>Share (0 to 1) of the visits that the <see cref="FloatingEye"/> makes; neither of the two comes more than twice in a row.</summary>
    public float EyeShare { get; set; } = 0.5f;

    // ---------------- Where ----------------
    /// <summary>Distance (meters) from the player it starts at; closer or farther only when there is no other free floor.</summary>
    public float StartMin { get; set; } = 4f;
    public float StartMax { get; set; } = 7f;
    /// <summary>How close (meters, from its head to the player's middle) it is when it has reached him; its hands reach farther.</summary>
    public float ArmsReach { get; set; } = 0.9f;
    /// <summary>Fastest it can crawl (m/s), when the player runs away from it.</summary>
    public float MaxSpeed { get; set; } = 3f;

    // ---------------- Body ----------------
    /// <summary>Turn (degrees) that makes the model look along +Z.</summary>
    public float ModelYaw { get; set; }
    /// <summary>How far (meters) its head is ahead of the model's origin.</summary>
    public float HeadForward { get; set; } = 0.6f;
    /// <summary>Height (meters) of its head and back above the floor.</summary>
    public float HeadHeight { get; set; } = 0.42f;
    /// <summary>Length (meters) of the body on the floor, from the head to the feet that drag behind.</summary>
    public float BodyLength { get; set; } = 1.35f;
    /// <summary>Speed (m/s) over the floor at which the crawl clip plays at normal speed; the clip follows the real speed, so the hands don't slide.</summary>
    public float CrawlReferenceSpeed { get; set; } = 0.6f;

    // ---------------- Lit ----------------
    /// <summary>
    /// The beam has to be on it for this long (seconds, all moments added up) while it goes on crawling; then the countdown
    /// is over for good. It doesn't get the player as long as the beam is on it.
    /// </summary>
    public float LitTime { get; set; } = 0.5f;
    /// <summary>Lit, it flinches and holds still for a random time (seconds) between the two before it turns to dust.</summary>
    public float HoldMin { get; set; } = 0.35f;
    public float HoldMax { get; set; } = 0.6f;

    // ---------------- Sound ----------------
    /// <summary>Volume (0 to 1) of the breathing far away; right behind the player it is at full volume.</summary>
    public float BreathingVolume { get; set; } = 0.75f;
    /// <summary>Volume (0 to 1) of the hands and the body on the floor far away; full right behind the player.</summary>
    public float CrawlVolume { get; set; } = 0.6f;
    /// <summary>Volume (0 to 1) of its last breath as it turns to dust.</summary>
    public float VanishVolume { get; set; } = 1f;
    /// <summary>Volume (0 to 1) of the attack when it gets the player (the loudest of its recordings).</summary>
    public float AttackVolume { get; set; } = 0.9f;
    /// <summary>
    /// The sounds come from the creature's direction but carry through the room as if it were only this share of its
    /// distance away. Lower is louder from afar.
    /// </summary>
    public float SoundDistanceScale { get; set; } = 0.5f;
    /// <summary>Volume (0 to 1) of its breathing and crawling when it is right behind the player, next to in front of him.</summary>
    public float BehindVolume { get; set; } = 0.55f;

    /// <summary>The creature that takes some of the visits, or null.</summary>
    internal FloatingEye Eye { get; set; }

    /// <summary>
    /// Turns true once, when the time is up and the light never found it (or the <see cref="Eye"/>); until
    /// <see cref="EndRound"/> or the next start.
    /// </summary>
    internal bool HasCaughtPlayer => phase == Phase.Caught || CaughtByEye;
    internal bool CaughtByEye => Eye is { HasCaughtPlayer: true };
    /// <summary>
    /// True while the player could take the battery but the creature has not come yet, though it could have by now (there
    /// is no place it could start from because he sees everything): he can't take it until it has.
    /// </summary>
    internal bool IsDue => phase == Phase.Waiting && firstVisit && visitsLeft > 0 && roundTime >= earliest && dueTime < LongestDelay
        && HasLight && (dueTime > 0f || FromBattery() <= reachDistance);
    /// <summary>The player reached for the battery while it <see cref="IsDue"/>: it takes the next best place.</summary>
    internal void Hurry() => dueTime = Math.Max(dueTime, Patience);

    /// <summary>True from the first sound of either creature until the light has caught it or it has caught the player.</summary>
    internal bool IsHunting => phase == Phase.Crawling || Eye is { IsHunting: true };
    /// <summary>True from the first sound of either creature until it has crumbled to dust or the round ends.</summary>
    internal bool IsNear => phase is Phase.Crawling or Phase.Lit or Phase.Caught || phase == Phase.Dust && phaseTime < dissolve.Duration || Eye is { IsNear: true };

    private enum Phase
    {
        Off,
        Shown,    // behind the loading screen (ShowForLoading)
        Waiting,  // in the round, it is not here but will come (again)
        Crawling,
        Lit,
        Dust,
        Caught,
        EyesVisit, // the other creature is here instead
        Over,     // in the round, it has been here and won't come again
    }

    private ModelComponent model;
    private DustDissolve dissolve;
    private PlayingAnimation crawl;
    private AudioEmitterComponent voice; // on an entity of its own that follows the head; off while it isn't here
    private AudioEmitterSoundController breathing;
    private AudioEmitterSoundController[] crawlSounds, attackSounds, vanishSounds;
    private bool soundPaused;
    private int lastCrawlSound = -1;
    private readonly Random random = new();

    // The round
    private PlayerController player;
    private CameraComponent camera;
    private Flashlight flashlight;
    private Func<Vector3?> batteryPosition;
    private IReadOnlyList<ModelComponent> placeModels;
    private readonly Dictionary<IReadOnlyList<ModelComponent>, CrawlMap> maps = new();
    private CrawlMap map;
    private Phase phase;
    private float phaseTime;
    private float roundTime;
    private (float Min, float Max) quiet; // seconds between two visits
    private int visitsLeft;
    private bool firstVisit;     // it has not come yet (visits from the mod menu don't count)
    private float earliest;      // round time before that nothing but the mod menu brings it
    private float startAt;       // round time it comes at
    private float nearDistance;  // or the distance from the battery, the first time
    private float reachDistance; // the player can take the battery from here
    private bool called;         // the mod menu wants it now
    private bool eyesTurn;       // the next visit is the other creature's
    private bool lastWasEye;     // and the last one was
    private int sameInARow;      // visits of the same creature, also over the rounds
    private float dueTime;       // seconds it has been looking for a place to start from
    private float nextTry;

    // The creature: its head goes first and the rest of the body is dragged behind it, so it stays on the way it took.
    private Vector3 front, rear;
    private float speed;
    private bool moving;
    private float burstTime, burstPace;
    /// <summary>The side it swings around over (1 or -1) until it faces the way, 0 when it doesn't.</summary>
    private int swingSide;
    private float pathAge;
    private bool climbs;         // it has to take the stairs: the player has changed floors
    private float nextCrawlSound;
    private float litTime;
    private bool inTheOpen;      // the player could light it: nothing is in between, and it isn't too far away
    private float openTime;      // for how many seconds
    private float holdTime;
    private float breathingLevel;

    private readonly Vector3[] recent = new Vector3[RememberedPlaces];
    private int recentCount;
    private Vector3? lastDirection; // from the player to where the last visit of the round started

    // Places to start from that passed the quick tests (FindStart).
    private const int QuickTests = 64, MorePlaces = 4;
    private readonly (int Cell, float Score)[] places = new (int, float)[QuickTests * MorePlaces];

    public Apparition()
    {
        // After PlayerController (0), Flashlight (10) and GameManager (20): the view, the beam and the pause are this frame's.
        Priority = 25;
    }

    public override void Start()
    {
        model = Entity.Get<ModelComponent>();
        dissolve = Entity.Get<DustDissolve>();
        if (model == null || dissolve == null)
        {
            Log.Error($"Apparition on \"{Entity.Name}\": needs a ModelComponent and a DustDissolve on the same entity.");
            return;
        }
        model.Enabled = false;

        if (Entity.Get<AnimationComponent>() is { } animation && animation.Animations.ContainsKey(CrawlClip))
        {
            crawl = animation.Play(CrawlClip);
            crawl.RepeatMode = AnimationRepeatMode.LoopInfinite;
            crawl.TimeFactor = 0f;
        }
        else Log.Error($"Apparition on \"{Entity.Name}\": no clip \"{CrawlClip}\" in its AnimationComponent, it slides over the floor.");

        voice = new AudioEmitterComponent { Enabled = false };
        Entity.Scene.Entities.Add(new Entity("Apparition Voice") { voice });
        breathing = voice.AttachSound(Content.Load<Sound>("Audio/Breathing"));
        breathing.IsLooping = true;
        crawlSounds = LoadSounds("Crawl", CrawlSounds);
        attackSounds = LoadSounds("CreatureAttack", AttackSounds);
        vanishSounds = LoadSounds("BreathVanish", VanishSounds);
    }

    private AudioEmitterSoundController[] LoadSounds(string name, int variations)
    {
        var sounds = new AudioEmitterSoundController[variations];
        for (var i = 0; i < variations; i++) sounds[i] = voice.AttachSound(Content.Load<Sound>($"Audio/{name}{i + 1}"));
        return sounds;
    }

    // =====================================================================
    // For GameManager
    // =====================================================================

    /// <summary>
    /// Behind a loading screen: shows both creatures in front of <paramref name="view"/> (the camera entity), so their
    /// textures load and their shaders compile, and looks at the floor of the place, so the round starts without a hitch.
    /// <see cref="BeginRound"/> or <see cref="EndRound"/> hides it again.
    /// </summary>
    internal void ShowForLoading(Entity view, IReadOnlyList<ModelComponent> placeModels)
    {
        if (dissolve == null) return;
        MapOf(placeModels);
        phase = Phase.Shown;
        model.Enabled = true;
        Entity.Transform.Position = view.Transform.Position + Vector3.Transform(new Vector3(0f, -HeadHeight, -2.5f), view.Transform.Rotation);
        Eye?.ShowForLoading(view);
    }

    /// <summary>
    /// A round starts now: the creature will come a few times in it. <paramref name="batteryPosition"/> is asked every frame
    /// (the battery can move); <paramref name="placeModels"/> are the models of the place the player is in.
    /// </summary>
    internal void BeginRound(PlayerController player, Flashlight flashlight, Func<Vector3?> batteryPosition, IReadOnlyList<ModelComponent> placeModels, Difficulty difficulty)
    {
        EndRound();
        if (dissolve == null) return;
        this.player = player;
        this.flashlight = flashlight;
        this.batteryPosition = batteryPosition;
        this.placeModels = placeModels;
        camera = player.Entity.Get<CameraComponent>();
        map = MapOf(placeModels);

        visitsLeft = ApparitionRules.Visits(difficulty switch { Difficulty.Easy => VisitsEasy, Difficulty.Medium => VisitsMedium, _ => VisitsHard }, random.NextSingle());
        quiet = difficulty == Difficulty.Easy ? (QuietMinEasy, QuietMaxEasy) : (QuietMin, QuietMax);
        firstVisit = true;
        earliest = MathUtil.Lerp(FirstVisitMin, FirstVisitMax, random.NextSingle());
        startAt = earliest + FirstVisitSpread * flashlight.BatteryDuration * random.NextSingle();
        reachDistance = player.Entity.Get<GameManager>().PickupDistance;
        nearDistance = Math.Max(MathUtil.Lerp(NearBatteryMin, NearBatteryMax, random.NextSingle()), reachDistance + PickupMargin);
        lastDirection = null;
        roundTime = 0f;
        eyesTurn = RollTurn();
        Wait(called: false);
    }

    /// <summary>The round is over, or none is running: gone and silent at once.</summary>
    internal void EndRound()
    {
        if (phase == Phase.Off) return;
        phase = Phase.Off;
        Hide();
    }

    /// <summary>Mod menu: it (or the <see cref="Eye"/>) comes right now, on top of the visits planned for the round.</summary>
    internal void AppearNow(bool eye = false)
    {
        if (phase is Phase.Off or Phase.Shown) return;
        Hide();
        eyesTurn = eye && Eye != null;
        Wait(called: true);
    }

    private bool RollTurn() => Eye != null && ApparitionRules.IsEyesTurn(EyeShare, sameInARow, lastWasEye, random.NextSingle());

    private void Wait(bool called)
    {
        phase = Phase.Waiting;
        this.called = called;
        dueTime = nextTry = 0f;
    }

    /// <summary>A visit is over and nothing of it is left: now it is quiet for a while.</summary>
    private void Leave()
    {
        Hide();
        earliest = roundTime + MathUtil.Lerp(quiet.Min, quiet.Max, random.NextSingle());
        startAt = Math.Max(startAt, earliest);
        eyesTurn = RollTurn();
        if (visitsLeft > 0) Wait(called: false);
        else phase = Phase.Over;
    }

    private void Hide()
    {
        model.Enabled = false;
        dissolve.Restore();
        if (crawl != null) crawl.TimeFactor = 0f;
        StopSounds();
        Eye?.Vanish();
    }

    private CrawlMap MapOf(IReadOnlyList<ModelComponent> placeModels)
    {
        if (maps.TryGetValue(placeModels, out var known)) return known;
        return maps[placeModels] = new CrawlMap(placeModels, this.GetSimulation(), Solid);
    }

    // =====================================================================
    // Every frame
    // =====================================================================
    public override void Update()
    {
        if (phase is Phase.Off or Phase.Shown) return;
        PauseSounds(GameAudio.Paused);
        if (GameAudio.Paused)
        {
            if (crawl != null) crawl.TimeFactor = 0f;
            return;
        }

        var dt = (float)Game.UpdateTime.Elapsed.TotalSeconds;
        roundTime += dt;
        phaseTime += dt;
        switch (phase)
        {
            case Phase.Waiting:
                UpdateWaiting(dt);
                break;
            case Phase.Crawling:
                UpdateCrawling(dt);
                break;
            case Phase.Lit:
                Flinch(phaseTime);
                if (phaseTime >= holdTime) TurnToDust();
                break;
            case Phase.Caught:
                SetClipSpeed(TrembleClipSpeed);
                break;
            case Phase.Dust:
                Flinch(holdTime + phaseTime);
                if (dissolve.IsDone) Leave();
                break;
            case Phase.EyesVisit:
                if (Eye.IsGone) Leave();
                break;
        }
        if (phase is not (Phase.Waiting or Phase.EyesVisit or Phase.Over)) UpdateBreathing(dt);
    }

    /// <summary>Distance from the player's eyes to the battery; endless when there is none.</summary>
    private float FromBattery() => batteryPosition() is { } battery ? Vector3.Distance(player.EyePosition, battery) : float.MaxValue;

    /// <summary>There is enough light left to give the player his chance.</summary>
    private bool HasLight => !flashlight.IsDepleted && (called || flashlight.BatteryRemaining >= MinimumLight);

    /// <summary>Not here yet: watches the time and the battery, and starts as soon as there is a place to start from.</summary>
    private void UpdateWaiting(float dt)
    {
        var fromBattery = FromBattery();
        var near = firstVisit && fromBattery <= nearDistance;
        if (!called && roundTime < (near ? earliest : startAt) || !HasLight)
        {
            dueTime = nextTry = 0f;
            return;
        }

        // With time to spare it waits for a good place; near the battery it takes what there is, right now.
        dueTime += dt;
        if (!called && !near && dueTime < nextTry) return;
        nextTry = dueTime + PathInterval;
        if (eyesTurn)
        {
            if (Eye.TryAppear(player, flashlight, placeModels))
            {
                phase = Phase.EyesVisit;
                CountVisit();
            }
            else if (dueTime > LongestDelay * 0.5f) eyesTurn = false; // no room in the air: this one comes after all
            return;
        }
        var urgent = called || near && fromBattery <= reachDistance + PickupMargin;
        var relaxed = urgent && dueTime > Patience || dueTime > LongestDelay ? 4 : urgent ? 3 : near || dueTime > 1.5f ? 2 : dueTime > 0.6f ? 1 : 0;
        if (!FindStart(relaxed)) return;
        Appear(called ? "mod menu" : near ? $"near the battery, {fromBattery:0.0} m" : "timer");
    }

    /// <summary>A jolt back, then it only trembles: the player sees what it is. <paramref name="time"/> is since the light caught it.</summary>
    private void Flinch(float time)
    {
        var after = Math.Max(time - FlinchTime, 0f);
        SetClipSpeed(after > 0f ? TrembleClipSpeed : FlinchClipSpeed);
        PlaceBody(CrawlReferenceSpeed * (FlinchClipSpeed * Math.Min(time, FlinchTime) + TrembleClipSpeed * after));
    }

    private void SetClipSpeed(float factor)
    {
        if (crawl != null) crawl.TimeFactor = factor;
    }

    private void Appear(string reason)
    {
        phase = Phase.Crawling;
        phaseTime = 0f;
        litTime = openTime = 0f;
        inTheOpen = true;
        speed = 0f;
        moving = false;
        burstTime = 0f;
        swingSide = 0;
        pathAge = 0f;
        climbs = false;
        nextCrawlSound = 0f;
        recent[recentCount++ % RememberedPlaces] = front;
        lastDirection = Vector3.Normalize(Flat(front - player.EyePosition));
        CountVisit();
        PlaceBody(0f);
        model.Enabled = true;
        breathingLevel = 1f;
        voice.Enabled = true; // from off to on, so the jump to its new place doesn't bend the pitch (Doppler)
        breathing.Stop();
        breathing.Play();
        Log.Info($"Apparition: starts at {Text(front)}, {Flat(front - player.EyePosition).Length():0.0} m from the player, {roundTime:0.0} s into the round ({reason}).");
    }

    /// <summary>A visit has started, of either creature; the mod menu's don't count.</summary>
    private void CountVisit()
    {
        if (called) return;
        visitsLeft--;
        firstVisit = false;
        sameInARow = eyesTurn == lastWasEye ? sameInARow + 1 : 1;
        lastWasEye = eyesTurn;
    }

    private void UpdateCrawling(float dt)
    {
        if (flashlight.IsDepleted)
        {
            // Furniture held it up for so long that the light died (or the mod menu did it): nothing could stop it any more.
            Log.Info("Apparition: leaves, the light is dead.");
            Leave();
            return;
        }

        pathAge += dt;
        if (pathAge >= PathInterval)
        {
            pathAge = 0f;
            var eyes = player.EyePosition - new Vector3(0f, HandDrop, 0f);
            var feet = FloorUnder(player.EyePosition);
            map.Flood(eyes, feet, float.MaxValue, front, climbs);
            if (!climbs && !map.HasWay(front))
            {
                climbs = true;
                map.Flood(eyes, feet, float.MaxValue, front, climbs);
            }
        }
        Crawl(dt);

        var inBeam = IsInBeam();
        if (inBeam && flashlight.BeamBrightness >= MinimumBeam) litTime += dt;
        inTheOpen = IsInTheOpen();
        if (inTheOpen) openTime += dt;
        if (litTime >= LitTime)
        {
            Log.Info($"Apparition: lit at {Text(front)}, {Flat(front - player.EyePosition).Length():0.0} m from the player, after {phaseTime:0.0} s.");
            phase = Phase.Lit;
            phaseTime = 0f;
            holdTime = MathUtil.Lerp(HoldMin, HoldMax, random.NextSingle());
        }
        else if (TimeLeft <= 0f && !inBeam)
        {
            Log.Info($"Apparition: caught the player from {Text(front)}, {Flat(front - player.EyePosition).Length():0.0} m away, after {phaseTime:0.0} s.");
            phase = Phase.Caught;
            phaseTime = 0f;
            breathingLevel = 0f;
            breathing.Stop();
            Play(attackSounds[random.Next(AttackSounds)], AttackVolume);
        }
    }

    /// <summary>Seconds until it has the player.</summary>
    private float TimeLeft => Math.Max(TimeToLight - phaseTime, Math.Min(FairShare * TimeToLight - openTime, 2f * TimeToLight - phaseTime));

    /// <summary>Moves the head along the way to the player, in bursts, so that it reaches him when the time is up.</summary>
    private void Crawl(float dt)
    {
        var timeLeft = TimeLeft;
        var onTheWay = map.NextStep(front, inTheOpen, out var waypoint, out var way);
        way = onTheWay ? Math.Max(way - ArmsReach, 0f) : 0f;

        burstTime -= dt;
        if (timeLeft < FinalRush)
        {
            moving = true;
            burstPace = MovingShare;
        }
        else if (burstTime <= 0f)
        {
            moving = !moving;
            burstTime = moving ? MathUtil.Lerp(0.6f, 1.6f, random.NextSingle()) : MathUtil.Lerp(0.2f, 0.55f, random.NextSingle());
            burstPace = MathUtil.Lerp(0.85f, 1.2f, random.NextSingle());
        }

        var target = moving ? ApparitionRules.CrawlSpeed(way, timeLeft, MovingShare, burstPace, MaxSpeed) : 0f;
        speed += MathUtil.Clamp(target - speed, -Acceleration * dt, Acceleration * dt);
        var step = Math.Min(speed * dt, way);
        nextCrawlSound -= dt;
        SetClipSpeed(Math.Max(dt > 0f ? step / dt / Math.Max(CrawlReferenceSpeed, 0.01f) : 0f, RestClipSpeed));
        if (step <= 0f) return;

        var direction = Flat(waypoint - front);
        var distance = direction.Length();
        if (distance < 1e-4f) return;
        direction /= distance;
        var heading = Vector3.Normalize(Flat(front - rear));
        if (Vector3.Dot(heading, direction) < (swingSide == 0 ? -0.3f : 0f))
        {
            // The player got past it: it swings around on the spot first, over the side with more room.
            var middle = front - heading * HeadForward;
            if (swingSide == 0)
            {
                var angle = MathF.Atan2(heading.Z * direction.X - heading.X * direction.Z, Vector3.Dot(heading, direction));
                var otherWay = angle > 0f ? angle - MathUtil.TwoPi : angle + MathUtil.TwoPi;
                swingSide = Math.Sign(RoomToSwing(middle, heading, otherWay) > RoomToSwing(middle, heading, angle) + 0.05f ? otherWay : angle);
            }
            var turned = Turned(heading, swingSide * TurnSpeed * dt);
            var head = middle + turned * HeadForward;
            var room = Room(head, turned);
            if (inTheOpen && room < -DeepestTouch && room < Room(front, heading))
            {
                // No room to turn: it waits there, where the light can find it, until the player has moved on.
                speed = 0f;
                swingSide = 0;
                SetClipSpeed(RestClipSpeed);
                return;
            }
            heading = turned;
            front = head;
        }
        else
        {
            swingSide = 0;
            front += direction * Math.Min(step, distance);
            heading = AroundCorners(heading, Vector3.Normalize(Flat(front - rear)), TurnSpeed * dt);
        }
        var follow = 1f - MathF.Exp(-14f * dt); // over the edges of the steps and rugs
        var behind = front - heading * BodyLength;
        front.Y = MathUtil.Lerp(front.Y, map.Height(front, front.Y), follow);
        rear = new Vector3(behind.X, MathUtil.Lerp(rear.Y, map.Height(behind, rear.Y), follow), behind.Z);
        PlaceBody(0f);

        if (nextCrawlSound > 0f) return;
        nextCrawlSound = MathUtil.Lerp(CrawlSoundFar, CrawlSoundNear, Closeness()) * MathUtil.Lerp(0.9f, 1.1f, random.NextSingle());
        var sound = random.Next(CrawlSounds - 1);
        if (sound >= lastCrawlSound && lastCrawlSound >= 0) sound++;
        lastCrawlSound = sound;
        Play(crawlSounds[sound], MathUtil.Lerp(CrawlVolume, 1f, Closeness()) * Facing() * MathUtil.Lerp(0.85f, 1f, random.NextSingle()),
            MathUtil.Lerp(0.94f, 1.06f, random.NextSingle()));
    }

    /// <summary>
    /// The direction the body lies in when it is dragged behind the head toward <paramref name="wanted"/>: swung to the
    /// side where its limbs would go through furniture. Turns no more than <paramref name="most"/> radians.
    /// </summary>
    private Vector3 AroundCorners(Vector3 heading, Vector3 wanted, float most)
    {
        wanted = MostRoom(front, wanted);
        var turn = MathF.Atan2(heading.Z * wanted.X - heading.X * wanted.Z, Vector3.Dot(heading, wanted));
        return Turned(heading, MathUtil.Clamp(turn, -most, most));
    }

    /// <summary>The direction close to <paramref name="wanted"/> the body lies in best, with its head at <paramref name="head"/>.</summary>
    private Vector3 MostRoom(Vector3 head, Vector3 wanted)
    {
        const float step = MathUtil.Pi / 18f;
        var best = wanted;
        var least = float.MaxValue;
        for (var i = 0; i <= 14; i++) // 0, then left and right in turn, up to 70 degrees
        {
            var angle = ((i & 1) == 0 ? step : -step) * ((i + 1) / 2);
            var turned = Turned(wanted, angle);
            var cost = Math.Max(-Room(head, turned), 0f) + 0.03f * Math.Abs(angle);
            if (cost >= least) continue;
            least = cost;
            best = turned;
        }
        return best;
    }

    /// <summary>
    /// Space (meters) between the body and the closest thing beside it, lying with its head at <paramref name="head"/>;
    /// negative is how far a limb goes into it.
    /// </summary>
    private float Room(Vector3 head, Vector3 heading)
    {
        var room = float.MaxValue;
        foreach (var (ahead, width) in Girth) room = Math.Min(room, map.SpaceAt(head + heading * (ahead - HeadForward)) - width);
        return room;
    }

    /// <summary>The least <see cref="Room"/> while it swings around <paramref name="middle"/>.</summary>
    private float RoomToSwing(Vector3 middle, Vector3 heading, float angle)
    {
        var room = float.MaxValue;
        for (var i = 1; i <= 8; i++)
        {
            var turned = Turned(heading, angle * i / 8f);
            room = Math.Min(room, Room(middle + turned * HeadForward, turned));
        }
        return room;
    }

    private static Vector3 Turned(Vector3 heading, float angle) => Vector3.Transform(heading, Quaternion.RotationY(angle));

    /// <summary>Puts the model where the body is, <paramref name="offset"/> meters ahead of it, lying along the floor.</summary>
    private void PlaceBody(float offset)
    {
        var ahead = Vector3.Normalize(front - rear);
        var side = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, ahead));
        var turn = Matrix.Identity;
        turn.Right = side;
        turn.Up = Vector3.Cross(ahead, side);
        turn.Backward = ahead;
        Entity.Transform.Position = front + ahead * (offset - HeadForward);
        Entity.Transform.Rotation = Quaternion.RotationMatrix(Matrix.RotationY(MathUtil.DegreesToRadians(ModelYaw)) * turn);
    }

    /// <summary>
    /// The flashlight points at its head, its back or its hips, also in the dark gaps of a flicker, and the player sees that
    /// part. All of the beam counts, not only its bright middle: it lies on the floor, and a player who turns with the light
    /// held level only brushes it. What is only in front of the hand with the flashlight (the back of a chair, a railing)
    /// doesn't count: he aims right at it.
    /// </summary>
    private bool IsInBeam()
    {
        var simulation = this.GetSimulation();
        for (var i = 0; i < 3; i++)
        {
            var point = BodyPoint(front, rear, i);
            if (ApparitionRules.InBeam(flashlight.BeamOrigin, flashlight.BeamDirection, flashlight.AngleOuter, flashlight.Range, point, BodyGirth)
                && IsClear(simulation, player.EyePosition, point)) return true;
        }
        return false;
    }

    /// <summary>The head (0), the back (1) and the hips (2) of a body lying from <paramref name="front"/> to <paramref name="rear"/>.</summary>
    private Vector3 BodyPoint(Vector3 front, Vector3 rear, int index) => Vector3.Lerp(front, rear, 0.3f * index) + new Vector3(0f, HeadHeight, 0f);

    /// <summary>The player can light some part of it from where he stands: nothing is in between, and his light reaches that far.</summary>
    private bool IsInTheOpen()
    {
        if (Vector3.Distance(front, player.EyePosition) > flashlight.Range - RangeMargin) return false;
        var simulation = this.GetSimulation();
        for (var i = 0; i < 3; i++)
            if (IsExposed(simulation, BodyPoint(front, rear, i))) return true;
        return false;
    }

    /// <summary>Nothing is between <paramref name="point"/> and the player's eyes, nor the hand with the flashlight, whichever way he turns.</summary>
    private bool IsExposed(Simulation simulation, Vector3 point) =>
        IsClear(simulation, player.EyePosition - new Vector3(0f, HandDrop, 0f), point) && IsClear(simulation, player.EyePosition, point);

    private static bool IsClear(Simulation simulation, Vector3 from, Vector3 to) =>
        !simulation.Raycast(from, to, CollisionFilterGroups.DefaultFilter, Solid).Succeeded;

    private void TurnToDust()
    {
        phase = Phase.Dust;
        phaseTime = 0f;
        dissolve.Begin(ApparitionRules.Wind(Flat(front - player.EyePosition), random.Next(2) == 0));
        Play(vanishSounds[random.Next(VanishSounds)], VanishVolume);
        Log.Info($"Apparition: turns to dust at {Text(front)}.");
    }

    // =====================================================================
    // Where it starts
    // =====================================================================

    /// <summary>
    /// Finds a place to start from and puts the body there. <paramref name="relaxed"/> is how far the rules may be
    /// relaxed: 0 keeps all of them, 1 comes closer to old places and the edge of the view, 2 takes any floor in the
    /// open that is out of view, 3 also the dark at the edge of the view, far off and well away from the beam, where the
    /// player can't make it out, 4 a place behind furniture, that it has to come out from before it can be lit (or one that
    /// only the map takes for hidden, if he doesn't look there). False when there is none right now (the next frame may
    /// have one: he turns and walks).
    /// </summary>
    private bool FindStart(int relaxed)
    {
        var eyes = player.EyePosition;
        if (!map.Flood(eyes - new Vector3(0f, HandDrop, 0f), FloorUnder(eyes), StartMax + 1.5f, null, stairs: false)) return false;
        var simulation = this.GetSimulation();
        // In a second go it also squeezes in where its limbs don't fit.
        for (var level = 0; level <= (relaxed < 3 ? relaxed : 2 * relaxed - 1); level++)
        {
            var squeeze = level > relaxed;
            var rules = squeeze ? level - relaxed + 1 : level; // the second go starts with 2
            var tests = level >= 2 ? places.Length : QuickTests;
            var count = 0;
            for (var i = 0; i < tests; i++)
            {
                var cell = map.RandomCell(random);
                if (Fits(cell, rules, squeeze, eyes, out var score)) places[count++] = (cell, score);
            }

            // The best ones have to stand the real test: is there anything between them and the player?
            for (var probes = Math.Min(count, 6); probes > 0; probes--)
            {
                var best = 0;
                for (var i = 1; i < count; i++)
                    if (places[i].Score > places[best].Score) best = i;
                LieDown(places[best].Cell, out var head, out var feet);
                places[best].Score = float.MinValue;
                var good = 0;
                for (var i = 0; i < 3; i++)
                    if (rules == 4 ? !IsClear(simulation, eyes, BodyPoint(head, feet, i)) : IsExposed(simulation, BodyPoint(head, feet, i))) good++;
                // Where he stands close to something big, the map takes places for hidden that are not: then he must be looking elsewhere.
                var unseen = rules == 4 && IsOutOfView(head, feet, eyes, 2f) && !IsInGlow(head, feet, flashlight.AngleOuter);
                if (good < (rules is 2 or 3 ? 1 : 3) && !unseen) continue;
                front = head;
                rear = feet;
                return true;
            }
        }
        return false;
    }

    /// <summary>The quick tests of a place, and how good it is.</summary>
    private bool Fits(int cell, int level, bool squeeze, Vector3 eyes, out float score)
    {
        score = 0f;
        var head = map.Center(cell);
        var distance = Flat(head - eyes).Length();
        var slack = level switch { 0 => 0f, 1 => 0.5f, _ => 1.5f };
        if (distance < StartMin - slack || distance > StartMax + slack) return false;
        // All of the way in the open, so the light can reach it the whole time, and no long way around that it had to rush.
        if (level < 2 ? !map.IsWayClear(cell) || map.Way(cell) > StartMax + 0.5f : map.IsInSight(cell) != level < 4) return false;
        if (!squeeze && !map.IsWayWide(cell)) return false;
        if (!LieDown(cell, out head, out var feet)) return false;
        var room = Room(head, Vector3.Normalize(Flat(head - feet)));
        if (room < (squeeze ? -0.25f : 0f)) return false;

        if (level < 4)
        {
            if (level < 3 ? !IsOutOfView(head, feet, eyes, level switch { 0 => 8f, 1 => 4f, _ => 2f }) : distance < StartMin) return false;
            if (IsInGlow(head, feet, level < 3 ? flashlight.AngleOuter : flashlight.AngleOuter + 15f)) return false;
        }

        // Not in front of the battery, and not in a doorway.
        if (batteryPosition() is { } battery)
        {
            if (Flat(battery - head).Length() < (level == 0 ? 1.5f : 1.1f)) return false;
            if (level < 4 && ApparitionRules.DistanceToLine(head, eyes, battery) < 0.7f) return false;
        }
        if (level < 2 && map.IsAtDoor(head)) return false;

        // Never twice in a row from the same place or direction. (Only the mod menu gets it anyway when there is no other.)
        if (lastDirection is { } last && !(called && dueTime > 1f))
        {
            var other = MathUtil.Clamp(1f - (dueTime - LongestDelay) / LongestDelay, LeastOther, 1f);
            if (Vector3.Distance(recent[(recentCount - 1) % RememberedPlaces], head) < OtherPlace * other
                || Vector3.Dot(Vector3.Normalize(Flat(head - eyes)), last) > MathF.Cos(MathUtil.DegreesToRadians(OtherDirection * other))) return false;
        }

        var fresh = float.MaxValue;
        for (var i = 0; i < Math.Min(recentCount, RememberedPlaces); i++) fresh = Math.Min(fresh, Vector3.Distance(recent[i], head));
        if (fresh < level switch { 0 => 2.5f, 1 => 1.2f, _ => 0f }) return false;
        score = ApparitionRules.Score(fresh, random.NextSingle()) + 10f * Math.Min(room, 0f);
        return true;
    }

    /// <summary>No part of a body lying there is on the screen, nor closer than <paramref name="margin"/> degrees to its edges.</summary>
    private bool IsOutOfView(Vector3 head, Vector3 feet, Vector3 eyes, float margin)
    {
        var halfHeight = MathUtil.DegreesToRadians(camera.VerticalFieldOfView * 0.5f);
        var halfWidth = MathF.Atan(MathF.Tan(halfHeight) * camera.ActuallyUsedAspectRatio);
        margin = MathUtil.DegreesToRadians(margin);
        return ApparitionRules.OutOfView(head, feet, 0.5f, eyes, player.ViewRotation, halfWidth + margin, halfHeight + margin);
    }

    /// <summary>Some part of a body lying there is inside the flashlight's cone, <paramref name="angle"/> degrees wide.</summary>
    private bool IsInGlow(Vector3 head, Vector3 feet, float angle)
    {
        for (var i = 0; i < 3; i++)
            if (ApparitionRules.InBeam(flashlight.BeamOrigin, flashlight.BeamDirection, angle, float.MaxValue, BodyPoint(head, feet, i), 0.5f)) return true;
        return false;
    }

    /// <summary>The body at a place, its head about where the way goes. False when there is no floor for it.</summary>
    private bool LieDown(int cell, out Vector3 head, out Vector3 feet)
    {
        head = map.Center(cell);
        var ahead = MostRoom(head, Vector3.Normalize(Flat(map.Ahead(cell) - head)));
        feet = head - ahead * BodyLength;
        feet.Y = map.Height(feet, head.Y);
        return map.IsStraightWayFree(head, feet);
    }

    private Vector3 FloorUnder(Vector3 eyes)
    {
        var hit = this.GetSimulation().Raycast(eyes, eyes - new Vector3(0f, 3f, 0f), CollisionFilterGroups.DefaultFilter, Solid);
        return hit.Succeeded ? hit.Point : eyes - new Vector3(0f, player.EyeHeight, 0f);
    }

    // =====================================================================
    // Sound
    // =====================================================================

    /// <summary>The breathing: there from the first moment, louder as it comes closer; it stops short when the creature is gone.</summary>
    private void UpdateBreathing(float dt)
    {
        // In its direction, but nearer, so it carries through the room; the attack is right at the player.
        var eyes = player.EyePosition;
        var toHead = BodyPoint(front, rear, 0) - eyes;
        voice.Entity.Transform.Position = eyes + toHead * (phase == Phase.Caught ? Math.Min(SoundDistanceScale, 1f / Math.Max(toHead.Length(), 0.1f)) : SoundDistanceScale);
        if (breathingLevel <= 0f) return;
        if (phase is Phase.Dust or Phase.Over) breathingLevel -= dt / BreathingFade;
        breathing.Volume = MathUtil.Lerp(BreathingVolume, 1f, Closeness()) * Facing() * MathUtil.Clamp(breathingLevel, 0f, 1f);
        if (breathingLevel <= 0f) breathing.Stop();
    }

    /// <summary>
    /// 1 when the player looks its way, down to <see cref="BehindVolume"/> when it is behind him. The speakers' left and
    /// right alone sound the same in front and behind, so this tells him where to turn: it gets louder as he faces it.
    /// </summary>
    private float Facing()
    {
        var toHead = Vector3.Normalize(Flat(front - player.EyePosition));
        var view = Vector3.Normalize(Flat(Vector3.Transform(-Vector3.UnitZ, player.ViewRotation)));
        return MathUtil.Lerp(BehindVolume, 1f, 0.5f + 0.5f * Vector3.Dot(toHead, view));
    }

    /// <summary>0 far away (or farther than it starts) to 1 at arm's reach.</summary>
    private float Closeness() =>
        1f - MathUtil.Clamp((Flat(front - player.EyePosition).Length() - ArmsReach) / Math.Max(StartMax - ArmsReach, 0.1f), 0f, 1f);

    private static void Play(AudioEmitterSoundController sound, float volume, float pitch = 1f)
    {
        sound.Stop();
        sound.Volume = MathUtil.Clamp(volume, 0f, 1f);
        sound.Pitch = pitch;
        sound.Play();
    }

    private void PauseSounds(bool pause)
    {
        if (pause == soundPaused) return;
        soundPaused = pause;
        PauseSound(breathing, pause);
        foreach (var sound in crawlSounds) PauseSound(sound, pause);
        foreach (var sound in attackSounds) PauseSound(sound, pause);
        foreach (var sound in vanishSounds) PauseSound(sound, pause);
    }

    private static void PauseSound(AudioEmitterSoundController sound, bool pause)
    {
        if (pause) sound.Pause(); // does nothing when it isn't playing
        else if (sound.PlayState == PlayState.Paused) sound.Play();
    }

    private void StopSounds()
    {
        soundPaused = false;
        breathingLevel = 0f;
        voice.Enabled = false;
        breathing.Stop();
        foreach (var sound in crawlSounds) sound.Stop();
        foreach (var sound in attackSounds) sound.Stop();
        foreach (var sound in vanishSounds) sound.Stop();
    }

    private static Vector3 Flat(Vector3 v) => new(v.X, 0f, v.Z);

    private static string Text(Vector3 position) => FormattableString.Invariant($"({position.X:0.0}, {position.Y:0.0}, {position.Z:0.0})");
}

/// <summary>The decisions of the <see cref="Apparition"/> that need nothing but numbers.</summary>
internal static class ApparitionRules
{
    /// <summary>
    /// How often it wants to come in a round: mostly <paramref name="wished"/> times, in one round of five one less and in
    /// one of five one more. <paramref name="roll"/> is 0 to 1, as below.
    /// </summary>
    public static int Visits(int wished, float roll) =>
        wished <= 0 ? 0 : Math.Max(wished + (roll < 0.2f ? -1 : roll < 0.8f ? 0 : 1), 1);

    /// <summary>
    /// The next visit is the floating eye's: by chance, <paramref name="share"/> of the time, but after two visits in a row
    /// of the same creature it is the other one's turn.
    /// </summary>
    public static bool IsEyesTurn(float share, int sameInARow, bool lastWasEye, float roll) =>
        share > 0f && (share >= 1f || (sameInARow >= 2 ? !lastWasEye : roll < share));

    /// <summary>
    /// Speed of a burst so that, with <paramref name="movingShare"/> of the time spent moving, the <paramref name="way"/>
    /// that is left takes the time that is left. <paramref name="pace"/> makes the bursts differ.
    /// </summary>
    public static float CrawlSpeed(float way, float timeLeft, float movingShare, float pace, float maxSpeed) =>
        Math.Min(way / Math.Max(timeLeft, 0.1f) / movingShare * pace, maxSpeed);

    /// <summary>
    /// <paramref name="point"/> is inside a cone of light of <paramref name="angle"/> degrees (the full angle), or no more
    /// than <paramref name="radius"/> outside it.
    /// </summary>
    public static bool InBeam(Vector3 origin, Vector3 direction, float angle, float range, Vector3 point, float radius)
    {
        var to = point - origin;
        var distance = to.Length();
        if (distance > range) return false;
        if (distance <= radius) return true;
        var off = MathF.Acos(MathUtil.Clamp(Vector3.Dot(to, direction) / distance, -1f, 1f));
        return off <= MathUtil.DegreesToRadians(angle * 0.5f) + MathF.Asin(radius / distance);
    }

    /// <summary>
    /// No part of a body from <paramref name="front"/> to <paramref name="rear"/>, <paramref name="radius"/> thick, can be
    /// on the screen: all of it is on the outer side of one edge of the view. The half angles are in radians.
    /// </summary>
    public static bool OutOfView(Vector3 front, Vector3 rear, float radius, Vector3 eyes, Quaternion view, float halfWidth, float halfHeight)
    {
        var toView = Quaternion.Invert(view);
        var a = Vector3.Transform(front - eyes, toView);
        var b = Vector3.Transform(rear - eyes, toView);
        var (sin, cos) = MathF.SinCos(Math.Min(halfWidth, 1.55f));
        if (Math.Min(a.X * cos + a.Z * sin, b.X * cos + b.Z * sin) > radius) return true;
        if (Math.Min(-a.X * cos + a.Z * sin, -b.X * cos + b.Z * sin) > radius) return true;
        (sin, cos) = MathF.SinCos(Math.Min(halfHeight, 1.55f));
        if (Math.Min(a.Y * cos + a.Z * sin, b.Y * cos + b.Z * sin) > radius) return true;
        return Math.Min(-a.Y * cos + a.Z * sin, -b.Y * cos + b.Z * sin) > radius;
    }

    /// <summary>Distance on the floor from <paramref name="point"/> to the line between two points.</summary>
    public static float DistanceToLine(Vector3 point, Vector3 from, Vector3 to)
    {
        var line = new Vector2(to.X - from.X, to.Z - from.Z);
        var offset = new Vector2(point.X - from.X, point.Z - from.Z);
        var length = line.LengthSquared();
        var t = length > 1e-6f ? MathUtil.Clamp(Vector2.Dot(offset, line) / length, 0f, 1f) : 0f;
        return (offset - line * t).Length();
    }

    /// <summary>How good a place to start is: mostly chance, better the farther it is from the last places.</summary>
    public static float Score(float fromLastPlaces, float roll) => roll + 0.15f * Math.Min(fromLastPlaces, 6f);

    /// <summary>
    /// The wind that carries the dust off: mostly to one side as the player sees it, a little away from him.
    /// </summary>
    public static Vector3 Wind(Vector3 away, bool left)
    {
        away.Normalize();
        var side = Vector3.Cross(Vector3.UnitY, away) * (left ? 1f : -1f);
        return Vector3.Normalize(side + 0.35f * away + new Vector3(0f, 0.12f, 0f));
    }
}

/// <summary>
/// The free floor of a place as a grid, for something that crawls: where it fits, how high the floor is, the way to the
/// player from everywhere (<see cref="Flood"/>), and what is in the player's sight.
/// </summary>
/// <remarks>
/// Built once per place from the models' boxes (many props have no collider) and the colliders of the floor. Furniture is
/// taken as solid from the floor to its top. Steps up to <see cref="MaxStep"/> between two cells can be crawled over, but
/// the stairs of the Dining Room only when <see cref="Flood"/> is told so.
/// </remarks>
internal sealed class CrawlMap
{
    private const float CellSize = 0.2f;
    /// <summary>
    /// Free space (meters) it needs to each side for its elbows and knees, and what it likes to have. Where there is only
    /// <see cref="NarrowRadius"/> its limbs go through things: only when there is no other way.
    /// </summary>
    private const float BodyRadius = 0.6f, RoomyRadius = 0.7f, NarrowRadius = 0.3f;
    /// <summary>The space (meters) its limbs can't do without.</summary>
    private const float WideEnough = 0.55f;
    /// <summary>Space is measured up to this many meters.</summary>
    private const float MostSpace = 0.9f;
    /// <summary>Things that start higher than this above the floor (meters) are no obstacle.</summary>
    private const float BodyHeight = 0.75f;
    /// <summary>Things flatter than this (rugs, papers) are crawled over.</summary>
    private const float FlatHeight = 0.06f;
    private const float MaxStep = 0.13f;
    private const float StairsSlope = 0.65f; // the steepest
    /// <summary>The floor is looked for from this height down; what hangs higher doesn't matter.</summary>
    private const float SearchHeight = 2.2f;
    /// <summary>Height above the floor that has to be in the player's sight.</summary>
    private const float SightHeight = 0.4f;
    /// <summary>Things that start this high above the floor don't hide it from a standing player.</summary>
    private const float OverheadHeight = 1.6f;
    private const float DoorDistance = 1f;
    /// <summary>Colliders wider than this (meters) both ways are floors.</summary>
    private const float WidestThing = 4f;
    /// <summary>This close to the player (meters) it is there already: it doesn't squeeze through something narrow any more.</summary>
    private const float CloseEnough = 2.5f;
    /// <summary>Free floor smaller than this many cells (4 square meters), shut in by furniture, is of no use.</summary>
    private const int SmallestFloor = 100;

    // Lengths of the way in tenths of a cell; what isn't good about it makes it count several times: out of the player's
    // sight, less than roomy, too narrow for its limbs (the narrower the more, so it keeps to the middle), on the stairs.
    private const int Straight = 10, Diagonal = 14, HiddenPenalty = 6, TightPenalty = 2, NarrowPenalty = 12, NarrowestPenalty = 48, StairsPenalty = 2;
    private const int Buckets = 8192; // more than the longest step

    private readonly float left, back;
    private readonly int width, depth;
    private readonly float[] floor;  // height of the floor; NaN where there is none
    private readonly float[] top;    // height of what stands there
    private readonly float[] space;  // meters to the closest thing or edge
    private readonly bool[] free;    // it can be there at all
    private readonly bool[] stairs;
    private readonly List<(Vector2 Min, Vector2 Max)> doors = new();

    // The last flood: from the player outward, nearest first.
    private readonly int[] cost, length, next;
    private readonly bool[] inSight, wayClear, wayWide;
    private readonly int[] reached;
    private int reachedCount;
    private float lastGap;
    private readonly int[] bucket = new int[Buckets];
    private readonly int[] after, before; // the cells in a bucket, linked

    /// <summary>A model's box on the floor: turned about Y like the model, or the box around it when it is tilted.</summary>
    private struct Prop
    {
        public Entity Entity;
        public Vector2 Center, Axis, Half;
        public float Bottom, Top;

        /// <summary>Half the size of the box along X and Z of the world.</summary>
        public Vector2 Extent => new(Math.Abs(Axis.X) * Half.X + Math.Abs(Axis.Y) * Half.Y, Math.Abs(Axis.Y) * Half.X + Math.Abs(Axis.X) * Half.Y);

        /// <summary>Distance from a point to the box, 0 inside.</summary>
        public float Distance(Vector2 point)
        {
            var d = point - Center;
            var x = Math.Max(Math.Abs(d.X * Axis.X + d.Y * Axis.Y) - Half.X, 0f);
            var z = Math.Max(Math.Abs(d.Y * Axis.X - d.X * Axis.Y) - Half.Y, 0f);
            return MathF.Sqrt(x * x + z * z);
        }
    }

    public CrawlMap(IReadOnlyList<ModelComponent> models, Simulation simulation, CollisionFilterGroupFlags solid)
    {
        var props = new List<Prop>(models.Count);
        Vector2 min = new(float.MaxValue), max = new(float.MinValue);
        var lowest = float.MaxValue;
        foreach (var model in models)
        {
            if (model.Model == null) continue;
            model.Entity.Transform.UpdateWorldMatrix(); // behind the startup loading screen nothing has been drawn yet
            var prop = MakeProp(model.Entity, model.Model.BoundingBox, model.Entity.Transform.WorldMatrix);
            props.Add(prop);
            // Its colliders can be bigger than the model. (Not the slabs under the floors: where a floor ends is seen from its height.)
            if (model.Entity.Get<StaticColliderComponent>() is { } collider)
                foreach (var shape in collider.ColliderShapes)
                    if (shape is BoxColliderShapeDesc box && Math.Min(box.Size.X, box.Size.Z) < WidestThing)
                        props.Add(MakeProp(model.Entity, new BoundingBox(-0.5f * box.Size, 0.5f * box.Size),
                            Matrix.RotationQuaternion(box.LocalRotation) * Matrix.Translation(box.LocalOffset) * model.Entity.Transform.WorldMatrix));
            min = Vector2.Min(min, prop.Center - prop.Extent);
            max = Vector2.Max(max, prop.Center + prop.Extent);
            if (model.Entity.Get<StaticColliderComponent>() != null) lowest = Math.Min(lowest, prop.Top);
            if (model.Entity.Name.Contains("door", StringComparison.OrdinalIgnoreCase)) doors.Add((prop.Center - prop.Extent, prop.Center + prop.Extent));
        }

        left = min.X;
        back = min.Y;
        width = (int)((max.X - min.X) / CellSize) + 1;
        depth = (int)((max.Y - min.Y) / CellSize) + 1;
        var cells = width * depth;
        floor = new float[cells];
        top = new float[cells];
        free = new bool[cells];
        space = new float[cells];
        stairs = new bool[cells];
        cost = new int[cells];
        length = new int[cells];
        next = new int[cells];
        inSight = new bool[cells];
        wayClear = new bool[cells];
        wayWide = new bool[cells];
        reached = new int[cells];
        after = new int[cells];
        before = new int[cells];

        // The floor, from the colliders. (Inside a tall cabinet or a wall the ray starts in it and finds the floor below.)
        var carrier = new Entity[cells];
        var climbable = new HashSet<Entity>();
        for (var cell = 0; cell < cells; cell++)
        {
            var from = Center(cell);
            from.Y = lowest + SearchHeight;
            var hit = simulation.Raycast(from, from - new Vector3(0f, SearchHeight + 0.5f, 0f), CollisionFilterGroups.DefaultFilter, solid);
            floor[cell] = hit.Succeeded ? hit.Point.Y : float.NaN;
            top[cell] = hit.Succeeded ? hit.Point.Y : float.MinValue;
            carrier[cell] = hit.Collider?.Entity;
        }
        // Stairs: something with a height that can be stepped on from its foot, the ground it carries starts right above its bottom.
        foreach (var prop in props)
        {
            if (prop.Top - prop.Bottom <= MaxStep) continue;
            var cell = Array.FindIndex(carrier, entity => entity == prop.Entity);
            for (; cell >= 0 && cell < cells; cell++)
                if (carrier[cell] == prop.Entity && floor[cell] - prop.Bottom <= MaxStep) break;
            if (cell >= 0 && cell < cells) climbable.Add(prop.Entity);
        }

        for (var cell = 0; cell < cells; cell++) stairs[cell] = carrier[cell] != null && climbable.Contains(carrier[cell]);

        // What stands on it.
        Array.Fill(space, MostSpace);
        foreach (var prop in props)
        {
            var from = prop.Center - prop.Extent - new Vector2(MostSpace);
            var to = prop.Center + prop.Extent + new Vector2(MostSpace);
            for (var z = Math.Max(0, (int)((from.Y - back) / CellSize)); z < depth && back + z * CellSize < to.Y; z++)
            for (var x = Math.Max(0, (int)((from.X - left) / CellSize)); x < width && left + x * CellSize < to.X; x++)
            {
                var cell = z * width + x;
                var center = Center(cell);
                if (float.IsNaN(center.Y)) continue;
                var distance = prop.Distance(new Vector2(center.X, center.Z));
                if (distance <= CellSize * 0.4f && prop.Bottom < center.Y + OverheadHeight) top[cell] = Math.Max(top[cell], prop.Top);
                // On the stairs, what is higher ahead (the edge of the platform) is no obstacle as long as they rise to it.
                var rise = stairs[cell] ? distance * StairsSlope : 0f;
                if (prop.Top > center.Y + FlatHeight + rise && prop.Bottom < center.Y + BodyHeight && !climbable.Contains(prop.Entity)) space[cell] = Math.Min(space[cell], distance);
            }
        }

        // Where the floor ends or drops.
        const int reach = (int)(MostSpace / CellSize) + 1;
        for (var z = 0; z < depth; z++)
        for (var x = 0; x < width; x++)
        {
            var cell = z * width + x;
            for (var dz = -reach; dz <= reach; dz++)
            for (var dx = -reach; dx <= reach; dx++)
            {
                var away = MathF.Sqrt(dx * dx + dz * dz); // in cells
                var edge = Math.Max((away - 0.5f) * CellSize, 0f);
                if (edge >= space[cell]) continue;
                var inside = x + dx >= 0 && x + dx < width && z + dz >= 0 && z + dz < depth;
                // "Not at most" is also true without a floor (NaN).
                if (!inside || !(Math.Abs(floor[cell + dz * width + dx] - floor[cell]) <= MaxStep * Math.Max(away, 1f))) space[cell] = edge;
            }
            free[cell] = space[cell] >= NarrowRadius;
        }
        DropSmallFloors();
    }

    /// <summary>Leaves only the free floor it can really crawl around on.</summary>
    private void DropSmallFloors()
    {
        var seen = new bool[free.Length];
        for (var first = 0; first < free.Length; first++)
        {
            if (!free[first] || seen[first]) continue;
            var count = 1;
            reached[0] = first;
            seen[first] = true;
            for (var i = 0; i < count; i++)
            {
                var cell = reached[i];
                Visit(cell - 1);
                Visit(cell + 1);
                Visit(cell - width);
                Visit(cell + width);

                void Visit(int other)
                {
                    if (!free[other] || seen[other] || Math.Abs(floor[other] - floor[cell]) > MaxStep) return;
                    seen[other] = true;
                    reached[count++] = other;
                }
            }
            if (count >= SmallestFloor) continue;
            for (var i = 0; i < count; i++) free[reached[i]] = false;
        }
    }

    private static Prop MakeProp(Entity entity, BoundingBox box, Matrix world)
    {
        var center = Vector3.TransformCoordinate(box.Center, world);
        var half = box.Extent;
        Vector3 x = half.X * (Vector3)world.Row1, y = half.Y * (Vector3)world.Row2, z = half.Z * (Vector3)world.Row3;
        var height = Math.Abs(x.Y) + Math.Abs(y.Y) + Math.Abs(z.Y);
        var prop = new Prop { Entity = entity, Center = new Vector2(center.X, center.Z), Bottom = center.Y - height, Top = center.Y + height };
        var along = new Vector2(x.X, x.Z);
        if (along.Length() > 1e-4f && Math.Abs(y.X) + Math.Abs(y.Z) < 0.02f && Math.Abs(x.Y) + Math.Abs(z.Y) < 0.02f)
        {
            prop.Half = new Vector2(along.Length(), new Vector2(z.X, z.Z).Length());
            prop.Axis = along / prop.Half.X;
        }
        else
        {
            prop.Half = new Vector2(Math.Abs(x.X) + Math.Abs(y.X) + Math.Abs(z.X), Math.Abs(x.Z) + Math.Abs(y.Z) + Math.Abs(z.Z));
            prop.Axis = Vector2.UnitX;
        }
        return prop;
    }

    // ---------------------------------------------------------------- the floor
    public Vector3 Center(int cell) => new(left + (cell % width + 0.5f) * CellSize, floor[cell], back + (cell / width + 0.5f) * CellSize);

    private int CellAt(float x, float z)
    {
        var cx = (int)MathF.Floor((x - left) / CellSize);
        var cz = (int)MathF.Floor((z - back) / CellSize);
        return cx < 0 || cz < 0 || cx >= width || cz >= depth ? -1 : cz * width + cx;
    }

    /// <summary>Height of the floor at a point; <paramref name="otherwise"/> where the body doesn't fit.</summary>
    public float Height(Vector3 point, float otherwise)
    {
        var cell = CellAt(point.X, point.Z);
        return cell >= 0 && free[cell] ? floor[cell] : otherwise;
    }

    /// <summary>Space (meters) around a point: how far the closest thing or edge is, between the cells too.</summary>
    public float SpaceAt(Vector3 point)
    {
        var fx = MathUtil.Clamp((point.X - left) / CellSize - 0.5f, 0f, width - 1.001f);
        var fz = MathUtil.Clamp((point.Z - back) / CellSize - 0.5f, 0f, depth - 1.001f);
        var x = (int)fx;
        var z = (int)fz;
        var cell = z * width + x;
        return MathUtil.Lerp(MathUtil.Lerp(space[cell], space[cell + 1], fx - x), MathUtil.Lerp(space[cell + width], space[cell + width + 1], fx - x), fz - z);
    }

    public bool IsAtDoor(Vector3 point)
    {
        foreach (var (min, max) in doors)
        {
            var dx = Math.Max(Math.Max(min.X - point.X, point.X - max.X), 0f);
            var dz = Math.Max(Math.Max(min.Y - point.Z, point.Z - max.Y), 0f);
            if (dx * dx + dz * dz < DoorDistance * DoorDistance) return true;
        }
        return false;
    }

    /// <summary>It can crawl straight from one point to another, with <paramref name="room"/> meters of space on both sides all the way.</summary>
    public bool IsStraightWayFree(Vector3 from, Vector3 to, float room = NarrowRadius)
    {
        var dx = to.X - from.X;
        var dz = to.Z - from.Z;
        var steps = (int)(MathF.Sqrt(dx * dx + dz * dz) / (CellSize * 0.4f)) + 1;
        var last = -1;
        for (var i = 0; i <= steps; i++)
        {
            var t = i / (float)steps;
            var cell = CellAt(from.X + dx * t, from.Z + dz * t);
            if (room > NarrowRadius && SpaceAt(new Vector3(from.X + dx * t, 0f, from.Z + dz * t)) < room) return false;
            if (cell == last) continue;
            if (cell < 0 || !free[cell] || last >= 0 && Math.Abs(floor[cell] - floor[last]) > MaxStep) return false;
            last = cell;
        }
        return true;
    }

    // ---------------------------------------------------------------- the way to the player
    /// <summary>
    /// Finds the way to the player from everywhere it can come from, and what he can see (and light) from
    /// <paramref name="eyes"/>. The way keeps to what is in his sight where it can. It looks no farther than
    /// <paramref name="range"/> meters around him, and no longer than until it has the way from <paramref name="from"/>.
    /// The way takes the stairs only with <paramref name="stairs"/>. False when no free floor is near him.
    /// </summary>
    public bool Flood(Vector3 eyes, Vector3 feet, float range, Vector3? from, bool stairs)
    {
        var goal = from is { } position ? CellAt(position.X, position.Z) : -1;
        Array.Fill(cost, int.MaxValue);
        Array.Fill(bucket, -1);
        reachedCount = 0;
        var start = NearestFree(eyes, feet);
        if (start < 0) return false;
        lastGap = new Vector2(Center(start).X - feet.X, Center(start).Z - feet.Z).Length();
        cost[start] = length[start] = 0;
        next[start] = -1;
        Link(start);

        var waiting = 1;
        for (var now = 0; waiting > 0; now++)
        {
            int cell;
            while ((cell = bucket[now % Buckets]) >= 0)
            {
                Unlink(cell);
                waiting--;
                reached[reachedCount++] = cell;
                inSight[cell] = CanSee(eyes, cell);
                wayClear[cell] = inSight[cell] && (next[cell] < 0 || wayClear[next[cell]]);
                wayWide[cell] = space[cell] >= WideEnough && (next[cell] < 0 || wayWide[next[cell]]);
                if (cell == goal) return true;
                var center = Center(cell);
                if (Math.Max(Math.Abs(center.X - feet.X), Math.Abs(center.Z - feet.Z)) > range) continue;
                var factor = (inSight[cell] ? 1 : HiddenPenalty) * (this.stairs[cell] ? StairsPenalty : 1)
                    * (space[cell] >= RoomyRadius ? 1 : space[cell] >= BodyRadius ? TightPenalty
                        : (int)MathUtil.Lerp(NarrowestPenalty, NarrowPenalty, (space[cell] - NarrowRadius) / (BodyRadius - NarrowRadius)));
                for (var dz = -1; dz <= 1; dz++)
                for (var dx = -1; dx <= 1; dx++)
                {
                    // Free cells never touch the edge of the grid (the body wouldn't fit), so the neighbours exist.
                    var other = cell + dz * width + dx;
                    if (!free[other] || !stairs && this.stairs[other] || Math.Abs(floor[other] - floor[cell]) > MaxStep) continue;
                    var diagonal = dx != 0 && dz != 0;
                    if (diagonal && (!free[cell + dx] || !free[cell + dz * width])) continue;
                    var step = diagonal ? Diagonal : Straight;
                    var total = now + step * factor;
                    if (total >= cost[other]) continue;
                    if (cost[other] == int.MaxValue) waiting++;
                    else Unlink(other);
                    cost[other] = total;
                    length[other] = length[cell] + step;
                    next[other] = cell;
                    Link(other);
                }
            }
        }
        return true;
    }

    private void Link(int cell)
    {
        ref var first = ref bucket[cost[cell] % Buckets];
        before[cell] = -1;
        after[cell] = first;
        if (first >= 0) before[first] = cell;
        first = cell;
    }

    private void Unlink(int cell)
    {
        if (before[cell] >= 0) after[before[cell]] = after[cell];
        else bucket[cost[cell] % Buckets] = after[cell];
        if (after[cell] >= 0) before[after[cell]] = before[cell];
    }

    /// <summary>The floor closest to the player's feet that it can get to, rather a little farther away than narrow or out of his sight.</summary>
    private int NearestFree(Vector3 eyes, Vector3 feet)
    {
        const int range = 15;
        const float hidden = 4f, narrow = 1.2f; // count as this much farther away (meters)
        var nearest = -1;
        var best = float.MaxValue;
        for (var dz = -range; dz <= range; dz++)
        for (var dx = -range; dx <= range; dx++)
        {
            var cell = CellAt(feet.X + dx * CellSize, feet.Z + dz * CellSize);
            if (cell < 0 || !free[cell] || stairs[cell]) continue;
            var distance = Vector3.Distance(Center(cell), feet);
            if (space[cell] < BodyRadius) distance += narrow;
            if (distance >= best) continue;
            if (!CanSee(eyes, cell)) distance += hidden;
            if (distance >= best) continue;
            best = distance;
            nearest = cell;
        }
        return nearest;
    }

    /// <summary>Nothing that stands on the floor is between the player's eyes and something low at <paramref name="cell"/>.</summary>
    private bool CanSee(Vector3 eyes, int cell)
    {
        var to = Center(cell);
        to.Y += SightHeight;
        var way = eyes - to;
        var flat = MathF.Sqrt(way.X * way.X + way.Z * way.Z);
        var steps = (int)(flat / (CellSize * 0.8f));
        for (var i = 1; i < steps; i++)
        {
            var t = i / (float)steps;
            if (flat * (1f - t) < 0.3f) break; // what the player himself stands in doesn't hide anything
            var between = CellAt(to.X + way.X * t, to.Z + way.Z * t);
            if (between >= 0 && between != cell && top[between] > to.Y + way.Y * t) return false;
        }
        return true;
    }

    /// <summary>A random place it can come from (after <see cref="Flood"/>).</summary>
    public int RandomCell(Random random) => reached[random.Next(reachedCount)];

    public bool IsInSight(int cell) => inSight[cell];

    /// <summary>Its limbs fit all of the way from here to the player.</summary>
    public bool IsWayWide(int cell) => wayWide[cell];

    /// <summary>There is a way to the player from this point (after <see cref="Flood"/>).</summary>
    public bool HasWay(Vector3 position) => ReachedAt(position) >= 0;

    /// <summary>All of the way from here to the player is in his sight.</summary>
    public bool IsWayClear(int cell) => wayClear[cell];

    /// <summary>Length (meters) of the way from here to the player.</summary>
    public float Way(int cell) => length[cell] * CellSize / Straight + lastGap;

    /// <summary>Where the way goes from here, a little ahead.</summary>
    public Vector3 Ahead(int cell)
    {
        for (var i = 0; i < 4 && next[cell] >= 0; i++) cell = next[cell];
        return Center(cell);
    }

    /// <summary>The cell at a point, or the closest one around it that there is a way from.</summary>
    private int ReachedAt(Vector3 position)
    {
        var nearest = -1;
        var best = float.MaxValue;
        for (var dz = -2; dz <= 2; dz++)
        for (var dx = -2; dx <= 2; dx++)
        {
            var cell = CellAt(position.X + dx * CellSize, position.Z + dz * CellSize);
            if (cell < 0 || cost[cell] == int.MaxValue) continue;
            if (dx == 0 && dz == 0) return cell;
            var distance = Vector3.DistanceSquared(Center(cell), position);
            if (distance >= best) continue;
            best = distance;
            nearest = cell;
        }
        return nearest;
    }

    /// <summary>
    /// The point it can crawl straight to from <paramref name="position"/> on its way to the player, and how long the rest
    /// of the way to him is. False when there is no way, or with <paramref name="keepInSight"/> when it would leave the
    /// player's sight: it stays where the light can find it. Then it also stays where the last bit of the way is too narrow.
    /// </summary>
    public bool NextStep(Vector3 position, bool keepInSight, out Vector3 waypoint, out float way)
    {
        waypoint = position;
        way = 0f;
        var cell = ReachedAt(position);
        if (cell < 0) return false;
        // The short cut keeps as much space as the way has that it cuts short.
        var room = Math.Min(BodyRadius, SpaceAt(position));
        for (var i = 0; i < 12 && next[cell] >= 0; i++)
        {
            if (keepInSight && inSight[cell] && !inSight[next[cell]])
            {
                if (i == 0) return false;
                break;
            }
            if (keepInSight && space[next[cell]] < WideEnough && space[next[cell]] < space[cell] && Way(cell) < CloseEnough)
            {
                if (i == 0) return false;
                break;
            }
            room = Math.Min(room, space[next[cell]]);
            if (i > 2 && room < WideEnough) break; // no short cuts where it is narrow: it keeps to the middle
            if (i > 0 && !IsStraightWayFree(position, Center(next[cell]), room - 0.01f)) break;
            cell = next[cell];
        }
        waypoint = Center(cell);
        way = new Vector2(waypoint.X - position.X, waypoint.Z - position.Z).Length() + Way(cell);
        return true;
    }
}
