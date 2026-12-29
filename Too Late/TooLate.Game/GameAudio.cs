using System;
using Stride.Audio;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Media;
using Stride.UI;
using Stride.UI.Controls;
using Stride.UI.Events;

namespace TooLate;

/// <summary>What the player steps on (see <see cref="StepSurface"/>); each has its own footsteps.</summary>
public enum FloorSurface
{
    /// <summary>Old wooden boards; also wooden furniture.</summary>
    OldWood,
    /// <summary>Glued herringbone wood.</summary>
    Parquet,
    /// <summary>Hollow wooden stairs.</summary>
    Stairs,
    /// <summary>Fitted carpet.</summary>
    Carpet,
    /// <summary>A rug or mat on a hard floor.</summary>
    Rug,
    /// <summary>The tutorial hallway's floor.</summary>
    Hallway,
    /// <summary>Newspaper, sheets, cardboard.</summary>
    Paper,
    /// <summary>Crumbled plaster and grit.</summary>
    Debris,
    /// <summary>Cushions, mattresses, sacks.</summary>
    Soft,
    /// <summary>Sheet metal and grates.</summary>
    Metal,
}

/// <summary>
/// The game's sounds (assets in Assets/Audio, root assets of the package, see CREDITS.md). <see cref="GameManager"/>
/// puts it on the camera entity, which becomes the audio listener. The game code calls the static methods at the
/// moment something happens, so every sound follows what is shown:
///  - UI: hovering and clicking menu controls (<see cref="AddUiSounds"/>);
///  - player: footsteps on the gait (the walk/run bob and the crouch-walk cycle), jump take-off and landing, each with the
///    sounds of the <see cref="FloorSurface"/> under the feet, crouching down and getting up, the death fall (knees,
///    toppling, body on the floor);
///  - heart: the dark-time "lub-dub" beats of <see cref="DeathEffects"/> and the heavy hit when the player dies;
///  - flashlight (3D, at the flashlight): a crackle and buzz that follow its flicker wherever it is (in the hand, on
///    the floor after death or in the menu backdrop), and the impacts of the dropped flashlight.
/// Gameplay sounds are silent while <see cref="Paused"/>; UI sounds always play.
/// </summary>
public class GameAudio : SyncScript
{
    // Mix (sound instance volumes, 0..1)
    private const float UiHoverVolume = 0.17f;
    private const float UiClickVolume = 0.3f;
    // Steps stay moderate, and nearly silent crouched: what comes closer in the dark must be heard over them.
    private const float WalkStepVolume = 0.2f;
    private const float RunStepVolume = 0.36f;
    private const float CrouchStepVolume = 0.035f;
    private const float JumpStepVolume = 0.24f;
    private const float LandStepVolume = 0.32f;
    private const float JumpClothVolume = 0.24f;
    private const float LandThudVolume = 0.3f;
    private const float CrouchClothVolume = 0.22f;
    private const float CreakVolume = 0.06f;
    private const float StepCreakVolume = 0.03f;
    private const float HeartbeatVolume = 0.95f;
    private const float HeartHitVolume = 1f;
    private const float KneesVolume = 0.65f;
    private const float BodyVolume = 0.85f;
    private const float FlashlightHitVolume = 0.95f;
    private const float CrackleVolume = 0.7f;
    private const float BuzzVolume = 0.12f;

    /// <summary>
    /// Footsteps of every <see cref="FloorSurface"/>, in its order: how many recordings there are
    /// ("Audio/Step&lt;Surface&gt;1", 2, ...), their level next to the other surfaces, and how much of the landing thud
    /// comes through (cushions swallow it).
    /// </summary>
    private static readonly StepSound[] StepSounds =
    {
        new(FloorSurface.OldWood, 12, 1f, 1f),
        new(FloorSurface.Parquet, 10, 0.8f, 0.8f),
        new(FloorSurface.Stairs, 10, 1f, 1f),
        new(FloorSurface.Carpet, 10, 0.9f, 0.5f),
        new(FloorSurface.Rug, 10, 0.9f, 0.6f),
        new(FloorSurface.Hallway, 10, 1f, 0.8f),
        new(FloorSurface.Paper, 8, 0.8f, 0.7f),
        new(FloorSurface.Debris, 10, 0.9f, 0.8f),
        new(FloorSurface.Soft, 6, 1f, 0.3f),
        new(FloorSurface.Metal, 8, 0.6f, 0.7f),
    };

    private readonly record struct StepSound(FloorSurface Surface, int Variations, float Volume, float Thud);

    /// <summary>Up to this speed (m/s) a step is slow enough for old boards to creak under it.</summary>
    private const float SlowStep = 2.5f;
    /// <summary>
    /// Odds of an extra creak under a slow step on old boards, and the least time (seconds) between two. Very rare: some
    /// of the recorded steps already creak a little.
    /// </summary>
    private const double StepCreakChance = 0.01;
    private const float StepCreakPause = 30f;

    /// <summary>Speed change (m/s) in one frame, beyond gravity, that counts as the dropped flashlight hitting something.</summary>
    private const float ImpactThreshold = 0.3f;
    /// <summary>Impacts at least this hard (m/s) clatter like the first one; softer ones only tap.</summary>
    private const float HardImpact = 1.2f;
    private const float Gravity = 9.81f;

    private static GameAudio current;

    /// <summary>Set by <see cref="GameManager"/> every frame: true in the pause and mod menus. Gameplay sounds are silent then.</summary>
    public static bool Paused { get; set; }

    /// <summary>Where the listener (the camera) is, for 3D sounds that fade out by distance; null before the game runs.</summary>
    public static Vector3? ListenerPosition => current?.Entity.Transform.WorldMatrix.TranslationVector;

    private readonly Random random = new();
    private readonly SoundSet[] steps = new SoundSet[StepSounds.Length]; // by FloorSurface
    private SoundSet uiHover, uiClick, land, cloth, creak, heartbeat, heartBoom, bodyHit, floorThud;
    private EmitterSet flashlightHit, flashlightTap, flickerClick;
    private AudioEmitterSoundController crackleLoop, buzzLoop;
    private Entity flashlightSound;

    // Sounds waiting for their moment (the heart's "dub", the second knee)
    private readonly Pending[] pending = new Pending[8];

    private float nextStepCreakTime;

    // A click that opens another screen puts the cursor over a new control: no hover sound right on top of the click.
    private float lastUiClickTime = -1f;

    // Flashlight
    private float crackleTarget, buzzTarget, lastCrackle;
    private float crackleLevel, buzzLevel;
    private float flickerIdle = 10f;   // seconds since the flashlight last flickered
    private float lastFlickerClickTime = -1f;
    private Vector3 lastVelocity;
    private bool hasVelocity, hitFloor;
    private float lastImpactTime = -1f;
    private float rollAngle;

    private struct Pending
    {
        public SoundSet Set;
        public float At, Volume, Pitch; // At: game time to play at
    }

    public GameAudio()
    {
        // After GameManager (20): this frame's calls from the game code are in before the loops are updated.
        Priority = 30;
    }

    public override void Start()
    {
        Entity.GetOrCreate<AudioListenerComponent>();

        uiHover = Load("UiHover");
        uiClick = Load("UiClick");
        foreach (var step in StepSounds) steps[(int)step.Surface] = Load($"Step{step.Surface}", step.Variations);
        land = Load("Land", 3);
        cloth = Load("Cloth", 4);
        creak = Load("Creak", 3);
        heartbeat = Load("HeartBeat");
        heartBoom = Load("HeartBoom");
        bodyHit = Load("BodyHit", 3);
        floorThud = Load("FloorThud", 2);

        // The flashlight's sounds come from an emitter that follows it (FlashlightUpdate).
        var emitter = new AudioEmitterComponent();
        flashlightSound = new Entity("Flashlight Sound") { emitter };
        Entity.Scene.Entities.Add(flashlightSound);
        flashlightHit = LoadEmitter(emitter, "FlashlightHit", 5);
        flashlightTap = LoadEmitter(emitter, "FlashlightTap", 3);
        flickerClick = LoadEmitter(emitter, "FlickerClick");
        crackleLoop = emitter.AttachSound(LoadSound("FlickerCrackle", 1, 0));
        buzzLoop = emitter.AttachSound(LoadSound("FlickerBuzz", 1, 0));
        crackleLoop.IsLooping = buzzLoop.IsLooping = true;
        crackleLoop.Volume = buzzLoop.Volume = 0f;

        current = this;
    }

    public override void Cancel()
    {
        if (current == this) current = null;
    }

    public override void Update()
    {
        var dt = (float)Game.UpdateTime.Elapsed.TotalSeconds;

        for (var i = 0; i < pending.Length; i++)
        {
            ref var p = ref pending[i];
            if (p.Set == null) continue;
            if (Time < p.At) continue;
            if (!Paused) Play(p.Set, p.Volume, p.Pitch);
            p.Set = null;
        }

        // Flicker loops: the crackle opens with each flicker step (fast attack, quick release), the buzz is steadier.
        var crackle = Paused ? 0f : crackleTarget;
        var buzz = Paused ? 0f : buzzTarget;
        crackleLevel = crackle > crackleLevel ? crackle : MathUtil.Lerp(crackleLevel, crackle, MathUtil.Clamp(dt * 40f, 0f, 1f));
        buzzLevel = MathUtil.Lerp(buzzLevel, buzz, MathUtil.Clamp(dt * 12f, 0f, 1f));
        flickerIdle = crackle > 0f || buzz > 0f ? 0f : flickerIdle + dt;
        UpdateLoop(crackleLoop, crackleLevel * CrackleVolume);
        UpdateLoop(buzzLoop, buzzLevel * BuzzVolume);
        // The flashlight reports every frame; without a report it is gone (or silent).
        crackleTarget = buzzTarget = 0f;
    }

    /// <summary>Plays while the flashlight flickers; stops after a second of silence.</summary>
    private void UpdateLoop(AudioEmitterSoundController loop, float volume)
    {
        loop.Volume = volume;
        if (flickerIdle > 1f)
        {
            if (loop.PlayState != PlayState.Stopped) loop.Stop();
        }
        else if (loop.PlayState != PlayState.Playing) loop.Play();
    }

    // =====================================================================
    // Hooks
    // =====================================================================

    /// <summary>Hover and click (or press, for sliders) sounds for a menu control.</summary>
    public static void AddUiSounds(UIElement element)
    {
        element.MouseOverStateChanged += OnUiHover;
        if (element is ButtonBase button) button.Click += OnUiClick;
        else element.TouchDown += OnUiClick;
    }

    private static void OnUiHover(object sender, PropertyChangedArgs<MouseOverState> e)
    {
        var a = current;
        if (a == null || a.Time - a.lastUiClickTime < 0.2f) return;
        if (e.OldValue == MouseOverState.MouseOverNone && e.NewValue != MouseOverState.MouseOverNone)
            a.Play(a.uiHover, UiHoverVolume * a.Vary(0.1f), a.Vary(0.03f));
    }

    private static void OnUiClick(object sender, RoutedEventArgs e)
    {
        var a = current;
        if (a == null) return;
        a.lastUiClickTime = a.Time;
        a.Play(a.uiClick, UiClickVolume * a.Vary(0.1f), a.Vary(0.03f));
    }

    /// <summary>
    /// A foot comes down on <paramref name="surface"/>. <paramref name="speed"/> in m/s, <paramref name="crouch"/> 0 standing
    /// .. 1 crouched (set down softly: quieter and duller), <paramref name="side"/> -1 for the left foot, 1 for the right
    /// (a little to that side in the stereo image).
    /// </summary>
    public static void Footstep(float speed, float crouch, FloorSurface surface, float side = 0f)
    {
        var a = current;
        if (a == null || Paused) return;
        crouch = MathUtil.Clamp(crouch, 0f, 1f);
        var run = MathUtil.Clamp((speed - 2f) / 2.5f, 0f, 1f);
        var volume = MathUtil.Lerp(MathUtil.Lerp(WalkStepVolume, RunStepVolume, run), CrouchStepVolume, crouch);
        a.Play(a.steps[(int)surface], volume * StepSounds[(int)surface].Volume * a.Vary(0.15f), a.Vary(0.05f) - 0.04f * run - 0.08f * crouch,
            0.12f * side);

        if (surface != FloorSurface.OldWood || speed > SlowStep || a.Time < a.nextStepCreakTime || a.random.NextDouble() >= StepCreakChance) return;
        a.nextStepCreakTime = a.Time + StepCreakPause;
        a.Schedule(a.creak, 0.06f, StepCreakVolume * MathUtil.Lerp(1f, 0.5f, crouch) * a.Vary(0.3f), a.Vary(0.08f));
    }

    /// <summary>The feet push off <paramref name="surface"/>.</summary>
    public static void Jump(FloorSurface surface)
    {
        var a = current;
        if (a == null || Paused) return;
        a.Play(a.steps[(int)surface], JumpStepVolume * StepSounds[(int)surface].Volume * a.Vary(0.1f), 0.95f * a.Vary(0.04f));
        a.Play(a.cloth, JumpClothVolume * a.Vary(0.15f), a.Vary(0.05f));
    }

    /// <summary>Back on <paramref name="surface"/> after a jump or a step off something: a thud, one foot and right after it the other.</summary>
    public static void Land(FloorSurface surface)
    {
        var a = current;
        if (a == null || Paused) return;
        var feet = a.steps[(int)surface];
        var volume = LandStepVolume * StepSounds[(int)surface].Volume;
        a.Play(a.land, LandThudVolume * StepSounds[(int)surface].Thud * a.Vary(0.1f), 0.9f * a.Vary(0.05f));
        a.Play(feet, volume * a.Vary(0.1f), 0.92f * a.Vary(0.04f));
        a.Schedule(feet, 0.05f, volume * 0.6f, 0.95f);
    }

    /// <summary>
    /// Starts crouching down (<paramref name="down"/>) or getting up on <paramref name="surface"/>;
    /// <paramref name="amount"/> 0..1 of the full move.
    /// </summary>
    public static void Crouch(bool down, float amount, FloorSurface surface)
    {
        var a = current;
        if (a == null || Paused) return;
        var volume = CrouchClothVolume * MathUtil.Lerp(0.5f, 1f, MathUtil.Clamp(amount, 0f, 1f));
        a.Play(a.cloth, volume * a.Vary(0.15f), (down ? 0.95f : 1.05f) * a.Vary(0.05f));
        // Old boards give under the shifting weight now and then.
        if (surface is not (FloorSurface.OldWood or FloorSurface.Hallway or FloorSurface.Stairs)) return;
        if (a.random.NextDouble() < (down ? 0.6 : 0.35)) a.Schedule(a.creak, down ? 0.12f : 0.05f, CreakVolume * a.Vary(0.3f), a.Vary(0.08f));
    }

    /// <summary>
    /// A dark-time heartbeat (<see cref="DeathEffects"/>): the "lub" now and the "dub" <paramref name="dubDelay"/>
    /// seconds later at <paramref name="dubStrength"/> of it. <paramref name="strength"/> 0..1 grows towards the end.
    /// </summary>
    public static void Heartbeat(float strength, float dubDelay, float dubStrength)
    {
        var a = current;
        if (a == null || Paused) return;
        var volume = HeartbeatVolume * MathF.Pow(MathUtil.Clamp(strength, 0f, 1f), 0.6f);
        var pitch = 1f + 0.06f * strength;
        a.Play(a.heartbeat, volume, pitch);
        a.Schedule(a.heartbeat, dubDelay, volume * dubStrength, pitch * 1.12f);
    }

    /// <summary>The heart's last, heavy beat as the player dies, and its weaker "dub" <paramref name="dubDelay"/> seconds later.</summary>
    public static void HeartHit(float dubDelay, float dubStrength)
    {
        var a = current;
        if (a == null) return;
        // The heart stops: a "dub" still pending from the last dark-time beat never comes.
        for (var i = 0; i < a.pending.Length; i++)
            if (a.pending[i].Set == a.heartbeat) a.pending[i].Set = null;
        a.Play(a.heartbeat, HeartHitVolume, 0.78f);
        a.Play(a.heartBoom, HeartHitVolume * 0.8f, 0.9f);
        a.Schedule(a.heartbeat, dubDelay, HeartHitVolume * dubStrength, 0.86f);
    }

    /// <summary>The knees hit the floor in the death fall; <paramref name="drop"/> 0..1 of a drop from standing.</summary>
    public static void KneesHitFloor(float drop)
    {
        var a = current;
        if (a == null) return;
        var volume = KneesVolume * MathUtil.Lerp(0.45f, 1f, MathUtil.Clamp(drop, 0f, 1f));
        a.Play(a.bodyHit, volume, 1.05f * a.Vary(0.04f), -0.1f);
        a.Play(a.floorThud, volume * 0.45f, 0.9f * a.Vary(0.04f));
        a.Schedule(a.bodyHit, 0.06f, volume * 0.7f, 1.1f); // the other knee
    }

    /// <summary>The body starts to go over (clothes).</summary>
    public static void BodyTopples()
    {
        var a = current;
        if (a == null) return;
        a.Play(a.cloth, 0.35f, 0.9f * a.Vary(0.05f));
    }

    /// <summary>The torso and head hit the floor at the end of the death fall.</summary>
    public static void BodyHitsFloor()
    {
        var a = current;
        if (a == null) return;
        a.Play(a.bodyHit, BodyVolume, 0.85f * a.Vary(0.04f));
        a.Play(a.floorThud, BodyVolume * 0.7f, 0.8f * a.Vary(0.04f));
        a.Schedule(a.cloth, 0.05f, 0.3f, 0.85f);
    }

    /// <summary>
    /// Every frame from <see cref="Flashlight"/>, wherever it is: <paramref name="position"/> of the flashlight,
    /// <paramref name="crackle"/> 0..1 how far a flicker burst has dropped the light this frame (0 when not flickering),
    /// <paramref name="unsteadiness"/> 0..1 how close it is to dying (the background buzz).
    /// </summary>
    public static void FlashlightUpdate(Vector3 position, float crackle, float unsteadiness)
    {
        var a = current;
        if (a == null) return;
        a.flashlightSound.Transform.Position = position;
        a.crackleTarget = MathF.Pow(MathUtil.Clamp(crackle, 0f, 1f), 0.7f);
        a.buzzTarget = MathUtil.Clamp(unsteadiness, 0f, 1f) * (0.4f + 0.6f * a.crackleTarget);

        // A loose contact clicks when the light cuts out or comes back.
        var now = a.Time;
        if (Math.Abs(crackle - a.lastCrackle) > 0.45f && now - a.lastFlickerClickTime > 0.07f && !Paused)
        {
            a.lastFlickerClickTime = now;
            a.PlayAt(a.flickerClick, 0.35f * a.Vary(0.2f), a.Vary(0.1f));
        }
        a.lastCrackle = crackle;
    }

    /// <summary>
    /// Every frame while the flashlight lies loose (a physics body): its <paramref name="velocity"/> and
    /// <paramref name="angularVelocity"/>. Sudden speed changes are impacts (the first one clatters), rolling on the
    /// floor ticks softly. <paramref name="dropped"/> is true on the frame it leaves the hand.
    /// </summary>
    public static void FlashlightMotion(Vector3 velocity, Vector3 angularVelocity, bool dropped, float dt)
    {
        var a = current;
        if (a == null) return;
        if (dropped)
        {
            a.hasVelocity = false;
            a.hitFloor = false;
            a.rollAngle = 0f;
        }
        if (dt <= 0f) return;

        var change = velocity - a.lastVelocity;
        var hadVelocity = a.hasVelocity;
        a.lastVelocity = velocity;
        a.hasVelocity = true;
        if (!hadVelocity || Paused) return;

        // Beyond what gravity adds in a frame
        var impact = change.Length() - Gravity * dt * 1.2f;
        var now = a.Time;
        if (impact > ImpactThreshold && now - a.lastImpactTime > 0.05f)
        {
            a.lastImpactTime = now;
            if (!a.hitFloor || impact >= HardImpact)
            {
                var volume = FlashlightHitVolume * (a.hitFloor ? MathUtil.Clamp(impact / 4f, 0.35f, 1f) : MathUtil.Clamp(impact / 2.5f, 0.75f, 1f));
                a.PlayAt(a.flashlightHit, volume, a.Vary(0.06f));
                a.PlayAt(a.flashlightTap, volume * 0.6f, 0.9f * a.Vary(0.05f));
                // The 3D sound fades with distance; the knock on the old floorboards carries (panned towards it).
                a.Play(a.floorThud, volume * 0.35f, 1.4f * a.Vary(0.05f), a.PanTowards(a.flashlightSound.Transform.Position));
                a.hitFloor = true;
            }
            else
            {
                a.PlayAt(a.flashlightTap, MathUtil.Clamp(impact / HardImpact, 0.15f, 0.6f), 1.1f * a.Vary(0.08f));
            }
            return;
        }

        // Rolling and tumbling on the floor after the first impact: a soft tick every quarter turn (the knurled grip
        // and the head's edge knock on the boards).
        if (a.hitFloor && Math.Abs(velocity.Y) < 0.3f && velocity.Length() < 1.5f)
        {
            var spin = angularVelocity.Length();
            if (spin < 2f) return;
            a.rollAngle += spin * dt;
            if (a.rollAngle < MathUtil.PiOverTwo) return;
            a.rollAngle -= MathUtil.PiOverTwo;
            a.PlayAt(a.flashlightTap, 0.08f + 0.2f * MathUtil.Clamp(spin / 12f, 0f, 1f), 1.3f * a.Vary(0.1f));
        }
    }

    // =====================================================================
    // Playback
    // =====================================================================

    private float Time => (float)Game.UpdateTime.Total.TotalSeconds;

    /// <summary>Stereo pan (-1 left .. 1 right) towards <paramref name="position"/> as seen from the camera.</summary>
    private float PanTowards(Vector3 position)
    {
        var direction = position - Entity.Transform.Position;
        var distance = direction.Length();
        return distance < 1e-3f ? 0f : 0.7f * Vector3.Dot(direction / distance, Vector3.Transform(Vector3.UnitX, Entity.Transform.Rotation));
    }

    /// <summary>A random factor within 1 - <paramref name="amount"/> .. 1 + <paramref name="amount"/>.</summary>
    private float Vary(float amount) => 1f + amount * (2f * (float)random.NextDouble() - 1f);

    /// <summary>Sound "Audio/<paramref name="name"/>", or its variations "Audio/<paramref name="name"/>1", 2, ...</summary>
    private Sound LoadSound(string name, int variations, int index) =>
        Content.Load<Sound>(variations > 1 ? $"Audio/{name}{index + 1}" : $"Audio/{name}");

    private SoundSet Load(string name, int variations = 1)
    {
        var sounds = new Sound[variations];
        for (var i = 0; i < variations; i++) sounds[i] = LoadSound(name, variations, i);
        return new SoundSet(sounds);
    }

    private EmitterSet LoadEmitter(AudioEmitterComponent emitter, string name, int variations = 1)
    {
        var controllers = new AudioEmitterSoundController[variations];
        for (var i = 0; i < variations; i++) controllers[i] = emitter.AttachSound(LoadSound(name, variations, i));
        return new EmitterSet(controllers);
    }

    private void Play(SoundSet set, float volume, float pitch, float pan = 0f)
    {
        var voice = set.Next(random);
        voice.Stop();
        voice.Volume = MathUtil.Clamp(volume, 0f, 1f);
        voice.Pitch = pitch;
        voice.Pan = pan;
        voice.Play();
    }

    /// <summary>A one-shot at the flashlight (3D).</summary>
    private void PlayAt(EmitterSet set, float volume, float pitch)
    {
        var controller = set.Next(random);
        controller.Volume = MathUtil.Clamp(volume, 0f, 1f);
        controller.Pitch = pitch;
        controller.PlayAndForget();
    }

    private void Schedule(SoundSet set, float delay, float volume, float pitch)
    {
        for (var i = 0; i < pending.Length; i++)
        {
            if (pending[i].Set != null) continue;
            pending[i] = new Pending { Set = set, At = Time + delay, Volume = volume, Pitch = pitch };
            return;
        }
    }

    /// <summary>Picks a random variation, never the one played last.</summary>
    private static int NextVariation(Random random, int count, ref int last)
    {
        var next = count <= 1 ? 0 : last < 0 ? random.Next(count) : random.Next(count - 1);
        if (count > 1 && last >= 0 && next >= last) next++;
        return last = next;
    }

    /// <summary>Variations of a sound, each with a couple of voices so quick repeats overlap instead of cutting off.</summary>
    private sealed class SoundSet
    {
        private const int Voices = 2;
        private readonly SoundInstance[] voices;
        private readonly int variations;
        private int last = -1;
        private int turn;

        public SoundSet(Sound[] sounds)
        {
            variations = sounds.Length;
            voices = new SoundInstance[variations * Voices];
            for (var i = 0; i < voices.Length; i++) voices[i] = sounds[i / Voices].CreateInstance();
        }

        public SoundInstance Next(Random random)
        {
            var variation = NextVariation(random, variations, ref last);
            turn = (turn + 1) % Voices;
            return voices[variation * Voices + turn];
        }
    }

    /// <summary>Variations of a 3D sound on the flashlight's emitter.</summary>
    private sealed class EmitterSet
    {
        private readonly AudioEmitterSoundController[] controllers;
        private int last = -1;

        public EmitterSet(AudioEmitterSoundController[] controllers)
        {
            this.controllers = controllers;
        }

        public AudioEmitterSoundController Next(Random random) => controllers[NextVariation(random, controllers.Length, ref last)];
    }
}
