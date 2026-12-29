using System;
using System.Collections.Generic;
using Stride.Audio;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Media;
using Stride.Physics;

namespace TooLate;

/// <summary>
/// The second creature: an eyeball that hangs in the air above or behind the player and stares at him. All he gets is the
/// sudden cold (<see cref="ColdBreath"/>) and a small groan now and then, without the breathing and crawling of the
/// <see cref="Apparition"/>: then he has to turn around or look up. He has <see cref="TimeToLight"/> seconds to put the
/// flashlight on it. Lit in time it turns to dust (<see cref="DustDissolve"/>); otherwise <see cref="HasCaughtPlayer"/>
/// turns true.
/// Put it on the eyeball's own root entity in the scene, next to its model (the pupil looks along +Z, the origin is the
/// middle of the ball, muscles and a nerve trail behind it) and a <see cref="DustDissolve"/>. It hides itself until the
/// <see cref="Apparition"/> gives it one of its visits, so the two never come at the same time.
/// </summary>
/// <remarks>
/// It is locked to the player: whatever he does, it keeps the direction and the distance it appeared at, seen from his
/// eyes. That direction is one in the world, not in his view: it stays where it is when he turns around, so he can always
/// find it. Nothing ever gets between the two. Something in the way only brings it closer to him, and when that gets too
/// close, it slides up until it hangs over him. Under a ceiling or a lintel that is too low for that (he jumps, or stands
/// in a doorway) it slides down, or around him. As soon as there is room it goes back.
/// </remarks>
public class FloatingEye : SyncScript
{
    /// <summary>
    /// Variations of its groan: Assets/Audio/EyeGroan1.. (root assets of the package). They come from two men; a visit
    /// keeps to one of them, the first <see cref="FirstVoice"/> groans or the rest.
    /// </summary>
    private const int GroanSounds = 6, FirstVoice = 4;
    /// <summary>Variations of its last gasp: Assets/Audio/EyeDeath1..</summary>
    private const int DeathSounds = 3;
    /// <summary>The beam counts as "on the eyeball" from this share of its full brightness (a flicker's dark gaps don't).</summary>
    private const float MinimumBeam = 0.15f;
    /// <summary>Degrees outside the edges of the view and of the beam where it may appear.</summary>
    private const float ViewMargin = 6f, BeamMargin = 10f;
    /// <summary>Directions tried for a place; after half of them it goes behind instead of above, or the other way round.</summary>
    private const int Tries = 24;
    /// <summary>
    /// The room (meters) it needs between the player's eyes and its middle to appear, and the least it is content with
    /// later: with less it slides away. (Right above a standing player there is this much under the ceilings.)
    /// </summary>
    private const float PlaceDistance = 0.9f, LeastDistance = 0.75f;
    /// <summary>
    /// Up to this distance (meters) from the player's eyes it is beside or behind the flashlight in his hand, so it is
    /// enough that he looks its way. More than <see cref="LeastDistance"/>: with his back to a wall it hangs right above
    /// him, a little farther up than he can look.
    /// </summary>
    private const float LookDistance = LeastDistance + 0.25f;
    /// <summary>
    /// How fast it makes way for something, and how fast it goes back: meters per second toward and away from the player,
    /// radians per second up, down and around him. The first is faster than he can run.
    /// </summary>
    private const float SlideSpeed = 6f, ReturnSpeed = 2f;
    /// <summary>Seconds there has to be room again before it goes back.</summary>
    private const float ReturnDelay = 0.25f;
    /// <summary>Steps (radians) in which it looks for room.</summary>
    private const float SlideStep = MathUtil.Pi / 36f;
    /// <summary>
    /// The model is bigger than its ball. In radii of the ball: a sphere of <see cref="Girth"/> has the muscles in it, and
    /// moved back by <see cref="Nerve"/> the nerve, with a little room to hover and to flinch.
    /// </summary>
    private const float Girth = 1.45f, Nerve = 1.6f;
    /// <summary>It hovers up and down by this much (meters), this fast (radians per second).</summary>
    private const float Hover = 0.025f, HoverSpeed = 1.7f;
    /// <summary>Its gaze jumps around the player's face by up to this much (degrees).</summary>
    private const float Glance = 5f;
    /// <summary>Lit, it jerks back this far (meters) in this time (seconds), then only trembles by this much (degrees).</summary>
    private const float FlinchDistance = 0.06f, FlinchTime = 0.08f, Tremble = 2f;
    /// <summary>In the same moment its gaze darts to one side by this much (degrees), and back to him in this time (seconds).</summary>
    private const float Dart = 22f, DartTime = 0.3f;
    /// <summary>Models wider than this (meters) both ways are the room itself, not a thing in it.</summary>
    private const float WidestThing = 4f;

    /// <summary>Everything that blocks light and movement: not the player's capsule, the dropped flashlight or its head sphere, and no triggers.</summary>
    private const CollisionFilterGroupFlags Solid = CollisionFilterGroupFlags.AllFilter
        & ~(CollisionFilterGroupFlags.CharacterFilter | CollisionFilterGroupFlags.CustomFilter1 | CollisionFilterGroupFlags.CustomFilter2);

    /// <summary>Seconds the player has from the first groan to put the light on it.</summary>
    public float TimeToLight { get; set; } = 10f;
    /// <summary>Radius (meters) of the ball: 0.2 times the scale of the entity.</summary>
    public float Radius { get; set; } = 0.17f;

    // ---------------- Where ----------------
    /// <summary>How often (0 to 1) it hangs above the player; otherwise it is behind him.</summary>
    public float AboveShare { get; set; } = 0.5f;
    /// <summary>Distance (meters) from the player's eyes it appears at; a ceiling or a wall brings it closer.</summary>
    public float DistanceMin { get; set; } = 1.3f;
    public float DistanceMax { get; set; } = 2f;
    /// <summary>Above him: how high (degrees over the horizon) he has to look, in any direction around him.</summary>
    public float AboveMin { get; set; } = 42f;
    public float AboveMax { get; set; } = 60f;
    /// <summary>Behind him: how high (degrees over the horizon), and how far to either side of right behind him.</summary>
    public float BehindMin { get; set; } = 0f;
    public float BehindMax { get; set; } = 25f;
    public float BehindSpread { get; set; } = 45f;

    // ---------------- Lit ----------------
    /// <summary>The beam has to be on it for this long (seconds, all moments added up); then the countdown is over for good.</summary>
    public float LitTime { get; set; } = 0.15f;
    /// <summary>Lit, it holds still for a random time (seconds) between the two before it turns to dust.</summary>
    public float HoldMin { get; set; } = 0.45f;
    public float HoldMax { get; set; } = 0.7f;

    // ---------------- Sound ----------------
    /// <summary>Volume (0 to 1) of its first groan; they get louder until the last one is at full volume.</summary>
    public float GroanVolume { get; set; } = 0.5f;
    /// <summary>Volume (0 to 1) of a groan when it is right behind the player, next to in front of him: this tells him where to turn.</summary>
    public float BehindVolume { get; set; } = 0.7f;
    /// <summary>Seconds from one groan to the next: a random time between the two.</summary>
    public float GroanPauseMin { get; set; } = 2.8f;
    public float GroanPauseMax { get; set; } = 4.2f;
    /// <summary>Volume (0 to 1) of its last gasp as it turns to dust.</summary>
    public float DeathVolume { get; set; } = 1f;

    /// <summary>Turns true once, when the time is up and the light never found it; until <see cref="Vanish"/>.</summary>
    internal bool HasCaughtPlayer => phase == Phase.Caught;
    /// <summary>True from its first groan until the light has caught it or it has caught the player.</summary>
    internal bool IsHunting => phase == Phase.Staring;
    /// <summary>True from its first groan until it has crumbled to dust or the round ends.</summary>
    internal bool IsNear => phase is Phase.Staring or Phase.Lit or Phase.Caught || phase == Phase.Dust && phaseTime < dissolve.Duration;
    /// <summary>Nothing of it is left, not even dust.</summary>
    internal bool IsGone => phase == Phase.Off;

    private enum Phase
    {
        Off,
        Shown, // behind the loading screen (ShowForLoading)
        Staring,
        Lit,
        Dust,
        Caught,
    }

    private ModelComponent model;
    private DustDissolve dissolve;
    private SphereColliderShape probe;
    private AudioEmitterComponent voice; // on an entity of its own; off while the eyeball isn't here
    private AudioEmitterSoundController[] sounds; // the groans, then the last gasps
    private bool soundPaused;
    private int firstGroan, groanCount; // the voice of this visit
    private int lastGroan;
    private readonly Random random = new();

    private PlayerController player;
    private Flashlight flashlight;
    private CameraComponent camera;
    private IReadOnlyList<ModelComponent> placeModels;

    private Phase phase;
    private float phaseTime;
    // From the player's eyes: directions in the world (radians, X around him and Y up) and distances.
    private Vector2 home;   // where it appeared
    private float distance;
    private Vector2 place;  // where it is now, not the same when something is in the way
    private float reach;
    private Vector2 goal;   // and where it is going
    private float clearTime; // seconds there has been room at home
    private Vector3 position; // of its middle
    private float litTime;
    private float holdTime;
    private float dartSide; // 1 or -1
    private float nextGroan;
    private Vector2 glance, wantedGlance; // yaw and pitch, radians
    private float untilGlance;

    public FloatingEye()
    {
        // After PlayerController (0), Flashlight (10) and GameManager (20): the view, the beam and the pause are this
        // frame's. Before the Apparition (25), which gives it its visits.
        Priority = 24;
    }

    public override void Start()
    {
        model = Entity.Get<ModelComponent>();
        dissolve = Entity.Get<DustDissolve>();
        if (model == null || dissolve == null)
        {
            Log.Error($"FloatingEye on \"{Entity.Name}\": needs a ModelComponent and a DustDissolve on the same entity.");
            dissolve = null;
            return;
        }
        model.Enabled = false;
        probe = new SphereColliderShape(false, Radius * Girth);

        voice = new AudioEmitterComponent { Enabled = false };
        Entity.Scene.Entities.Add(new Entity("Floating Eye Voice") { voice });
        sounds = new AudioEmitterSoundController[GroanSounds + DeathSounds];
        for (var i = 0; i < sounds.Length; i++)
            sounds[i] = voice.AttachSound(Content.Load<Sound>(i < GroanSounds ? $"Audio/EyeGroan{i + 1}" : $"Audio/EyeDeath{i - GroanSounds + 1}"));
    }

    // =====================================================================
    // For the Apparition
    // =====================================================================

    /// <summary>
    /// Behind a loading screen: shows the eyeball in front of <paramref name="view"/> (the camera entity), so its textures
    /// load and its shaders compile. <see cref="Vanish"/> hides it again.
    /// </summary>
    internal void ShowForLoading(Entity view)
    {
        if (dissolve == null) return;
        phase = Phase.Shown;
        model.Enabled = true;
        Entity.Transform.Position = view.Transform.Position + Vector3.Transform(new Vector3(0.7f, 0.2f, -2f), view.Transform.Rotation);
        Entity.Transform.Rotation = view.Transform.Rotation;
    }

    /// <summary>
    /// A visit starts now, above or behind the player where he isn't looking. False when there is no room for it anywhere;
    /// the next frame may have some. <paramref name="placeModels"/> are the models of the place he is in.
    /// </summary>
    internal bool TryAppear(PlayerController player, Flashlight flashlight, IReadOnlyList<ModelComponent> placeModels)
    {
        if (dissolve == null) return false;
        this.player = player;
        this.flashlight = flashlight;
        this.placeModels = placeModels;
        camera = player.Entity.Get<CameraComponent>();
        if (!FindPlace()) return false;

        phase = Phase.Staring;
        phaseTime = litTime = untilGlance = 0f;
        glance = wantedGlance = Vector2.Zero;
        (firstGroan, groanCount) = random.Next(2) == 0 ? (0, FirstVoice) : (FirstVoice, GroanSounds - FirstVoice);
        lastGroan = -1;
        model.Enabled = true;
        PlaceBall(Vector3.Zero);
        voice.Entity.Transform.Position = position;
        voice.Enabled = true; // from off to on, so the jump to its new place doesn't bend the pitch (Doppler)
        Groan();
        var degrees = MathUtil.RadiansToDegrees(home.Y);
        Log.Info(FormattableString.Invariant($"FloatingEye: appears {(degrees >= AboveMin ? "above" : "behind")} the player, {distance:0.0} m away, {degrees:0} degrees up."));
        return true;
    }

    /// <summary>Gone and silent at once.</summary>
    internal void Vanish()
    {
        if (phase == Phase.Off) return;
        phase = Phase.Off;
        model.Enabled = false;
        dissolve.Restore();
        soundPaused = false;
        voice.Enabled = false;
        foreach (var sound in sounds) sound.Stop();
    }

    // =====================================================================
    // Every frame
    // =====================================================================
    public override void Update()
    {
        if (phase is Phase.Off or Phase.Shown) return;
        PauseSounds(GameAudio.Paused);
        if (GameAudio.Paused) return;

        var dt = (float)Game.UpdateTime.Elapsed.TotalSeconds;
        phaseTime += dt;
        switch (phase)
        {
            case Phase.Staring:
                Stare(dt);
                break;
            case Phase.Lit:
                Flinch();
                if (phaseTime >= holdTime) TurnToDust();
                break;
            case Phase.Dust:
                if (dissolve.IsDone) Vanish();
                break;
            case Phase.Caught:
                LookAround(dt);
                PlaceBall(Vector3.Zero);
                break;
        }
        voice.Entity.Transform.Position = position;
    }

    private void Stare(float dt)
    {
        if (flashlight.IsDepleted)
        {
            // Nothing could stop it any more (only the mod menu brings it with so little light).
            Log.Info("FloatingEye: leaves, the light is dead.");
            Vanish();
            return;
        }

        Follow(dt);
        LookAround(dt);
        PlaceBall(new Vector3(0f, Hover * MathF.Sin(phaseTime * HoverSpeed), 0f));

        var inBeam = IsInBeam();
        if (inBeam && flashlight.BeamBrightness >= MinimumBeam) litTime += dt;
        if (litTime >= LitTime)
        {
            Log.Info($"FloatingEye: lit after {phaseTime:0.0} s.");
            phase = Phase.Lit;
            phaseTime = 0f;
            holdTime = RandomRange(HoldMin, HoldMax);
            dartSide = random.Next(2) == 0 ? 1f : -1f;
        }
        else if (phaseTime >= TimeToLight && !inBeam)
        {
            Log.Info($"FloatingEye: caught the player after {phaseTime:0.0} s.");
            phase = Phase.Caught;
            Groan();
        }
        else if (phaseTime >= nextGroan) Groan();
    }

    /// <summary>Moves with the player and makes way for what is there, always with a clear line between the two.</summary>
    private void Follow(float dt)
    {
        var eyes = player.EyePosition;
        clearTime = Room(eyes, home, distance) >= LeastDistance ? clearTime + dt : 0f;
        if (clearTime >= ReturnDelay) goal = home;
        else if (Room(eyes, goal, distance) < LeastDistance) goal = FindRoom(eyes);

        var way = goal - place;
        var slide = (goal == home ? ReturnSpeed : SlideSpeed) * dt;
        place = way.Length() <= slide ? goal : place + Vector2.Normalize(way) * slide;
        var room = Math.Max(Room(eyes, place, distance), Radius * Girth);
        reach += MathUtil.Clamp(room - reach, -SlideSpeed * dt, ReturnSpeed * dt);
        position = eyes + Toward(place) * reach;
    }

    /// <summary>
    /// The direction closest to where it appeared that has enough room: up, down, then around the player, and to the other
    /// side of him only when there is nothing else. Without enough room anywhere, the direction with the most.
    /// </summary>
    private Vector2 FindRoom(Vector3 eyes)
    {
        var free = goal;
        var most = 0f;
        var level = new Vector2(home.X, 0f);
        var quarter = new Vector2(place.X < home.X ? -MathUtil.PiOverTwo : MathUtil.PiOverTwo, 0f); // first the way it is already going
        Look(home, new Vector2(home.X, MathUtil.PiOverTwo));
        Look(home, level);
        Look(level, level + quarter);
        Look(level, level - quarter);
        Look(level + quarter, level + 2f * quarter);
        Look(level - quarter, level - 2f * quarter);
        return free;

        void Look(Vector2 start, Vector2 end)
        {
            if (most >= LeastDistance) return;
            var steps = (int)(Vector2.Distance(start, end) / SlideStep) + 1;
            var step = (end - start) / steps;
            for (var i = 1; i <= steps && most < LeastDistance; i++)
            {
                var direction = start + step * i;
                var room = Room(eyes, direction, distance);
                if (room > most) (free, most) = (direction, room);
            }
            if (most < LeastDistance) return;
            // Then between the last two steps, so it slides evenly when he backs into a wall.
            var shut = free - step;
            for (var i = 0; i < 5; i++)
            {
                var middle = 0.5f * (shut + free);
                if (Room(eyes, middle, distance) >= LeastDistance) free = middle;
                else shut = middle;
            }
        }
    }

    /// <summary>A direction from the player's eyes, from its angles (see <see cref="home"/>).</summary>
    private static Vector3 Toward(Vector2 direction)
    {
        var (sin, cos) = MathF.SinCos(direction.X);
        var flat = MathF.Cos(direction.Y);
        return new Vector3(sin * flat, MathF.Sin(direction.Y), cos * flat);
    }

    /// <summary>
    /// How far (meters, at most <paramref name="wanted"/>) its middle can be from the player's eyes in a direction without
    /// any part of it touching anything: the muscles around the ball, or the nerve that points away from him.
    /// </summary>
    private float Room(Vector3 eyes, Vector2 direction, float wanted)
    {
        var length = wanted + Radius * Nerve;
        var hit = this.GetSimulation().ShapeSweep(probe, Matrix.Translation(eyes), Matrix.Translation(eyes + Toward(direction) * length),
            CollisionFilterGroups.DefaultFilter, Solid);
        return hit.Succeeded ? Math.Max(hit.HitFraction * length - Radius * Nerve, 0f) : wanted;
    }

    /// <summary>
    /// A <see cref="position"/> above or behind the player: out of his view and his beam, and not inside a lamp or another
    /// thing without a collider. False when there is none.
    /// </summary>
    private bool FindPlace()
    {
        var eyes = player.EyePosition;
        var view = Vector3.Transform(-Vector3.UnitZ, player.ViewRotation);
        var ahead = MathF.Atan2(view.X, view.Z);
        var above = random.NextSingle() < AboveShare;
        for (var i = 0; i < Tries; i++)
        {
            if (i == Tries / 2) above = !above;
            home = place = goal = new Vector2(
                ahead + MathUtil.Pi + MathUtil.DegreesToRadians(above ? 180f : BehindSpread) * RandomRange(-1f, 1f),
                MathUtil.DegreesToRadians(above ? RandomRange(AboveMin, AboveMax) : RandomRange(BehindMin, BehindMax)));
            distance = reach = Room(eyes, home, RandomRange(DistanceMin, DistanceMax));
            if (distance < PlaceDistance) continue;
            position = eyes + Toward(home) * distance;
            if (!IsInView() && !IsInsideThing(eyes)
                && !ApparitionRules.InBeam(flashlight.BeamOrigin, flashlight.BeamDirection, flashlight.AngleOuter + 2f * BeamMargin, float.MaxValue, position, Radius * Girth)) return true;
        }
        return false;
    }

    /// <summary>Some part of it would be on the screen, or close to its edges.</summary>
    private bool IsInView()
    {
        var halfHeight = MathUtil.DegreesToRadians(camera.VerticalFieldOfView * 0.5f);
        var halfWidth = MathF.Atan(MathF.Tan(halfHeight) * camera.ActuallyUsedAspectRatio);
        var margin = MathUtil.DegreesToRadians(ViewMargin);
        return !ApparitionRules.OutOfView(position, position, Radius * Girth, player.EyePosition, player.ViewRotation, halfWidth + margin, halfHeight + margin);
    }

    /// <summary>It would touch a model. Many things have no collider, so the sweep doesn't see them.</summary>
    private bool IsInsideThing(Vector3 eyes)
    {
        var ball = new BoundingSphere(position, Radius * Girth);
        var nerve = new BoundingSphere(position + Toward(home) * (Radius * Nerve), Radius * Girth);
        foreach (var thing in placeModels)
        {
            if (!thing.Enabled) continue;
            var box = thing.BoundingBox;
            if (!box.Intersects(ref ball) && !box.Intersects(ref nerve)) continue;
            var size = box.Maximum - box.Minimum;
            if (size.X > WidestThing && size.Z > WidestThing || box.Contains(ref eyes) == ContainmentType.Contains) continue;
            return true;
        }
        return false;
    }

    /// <summary>
    /// The flashlight points at it, also in the dark gaps of a flicker, and nothing is in between. All of the beam counts,
    /// not only its bright middle, as with the <see cref="Apparition"/>, and within <see cref="LookDistance"/> his eyes
    /// count like the flashlight.
    /// </summary>
    private bool IsInBeam() =>
        (ApparitionRules.InBeam(flashlight.BeamOrigin, flashlight.BeamDirection, flashlight.AngleOuter, flashlight.Range, position, Radius)
            || ApparitionRules.InBeam(player.EyePosition, flashlight.BeamDirection, flashlight.AngleOuter, LookDistance, position, 0f))
        && !this.GetSimulation().Raycast(player.EyePosition, position, CollisionFilterGroups.DefaultFilter, Solid).Succeeded;

    /// <summary>Its gaze jumps from one point of the player's face to another.</summary>
    private void LookAround(float dt)
    {
        untilGlance -= dt;
        if (untilGlance <= 0f)
        {
            untilGlance = RandomRange(0.25f, 1.4f);
            wantedGlance = new Vector2(RandomRange(-1f, 1f), RandomRange(-1f, 1f)) * MathUtil.DegreesToRadians(Glance);
        }
        glance = Vector2.Lerp(glance, wantedGlance, 1f - MathF.Exp(-35f * dt));
    }

    /// <summary>Caught by the light: it jerks back, its gaze darts away and returns, and it trembles.</summary>
    private void Flinch()
    {
        glance = new Vector2(RandomRange(-1f, 1f), RandomRange(-1f, 1f)) * MathUtil.DegreesToRadians(Tremble);
        glance.X += dartSide * MathUtil.DegreesToRadians(Dart) * MathUtil.SmoothStep(Math.Max(1f - phaseTime / DartTime, 0f));
        PlaceBall(Vector3.Normalize(position - player.EyePosition) * (FlinchDistance * Math.Min(phaseTime / FlinchTime, 1f)));
    }

    /// <summary>Puts the model at <see cref="position"/> (moved by <paramref name="offset"/>) with the pupil on the player.</summary>
    private void PlaceBall(Vector3 offset)
    {
        var ahead = Vector3.Normalize(player.EyePosition - position);
        var right = Vector3.Cross(Vector3.UnitY, ahead);
        right = right.LengthSquared() > 1e-6f ? Vector3.Normalize(right) : new Vector3(-MathF.Cos(place.X), 0f, MathF.Sin(place.X)); // right above him
        var turn = Matrix.Identity;
        turn.Right = right;
        turn.Up = Vector3.Cross(ahead, right);
        turn.Backward = ahead;
        Entity.Transform.Position = position + offset;
        Entity.Transform.Rotation = Quaternion.RotationMatrix(Matrix.RotationYawPitchRoll(glance.X, glance.Y, 0f) * turn);
    }

    private void TurnToDust()
    {
        phase = Phase.Dust;
        phaseTime = 0f;
        var floor = this.GetSimulation().Raycast(position, position - new Vector3(0f, 5f, 0f), CollisionFilterGroups.DefaultFilter, Solid);
        dissolve.Begin(ApparitionRules.Wind(Toward(new Vector2(place.X, 0f)), random.Next(2) == 0),
            floor.Succeeded ? floor.Point.Y : player.EyePosition.Y - player.EyeHeight);
        foreach (var sound in sounds) sound.Stop(); // the groan it was caught in
        var gasp = sounds[GroanSounds + random.Next(DeathSounds)];
        gasp.Volume = DeathVolume;
        gasp.Play();
        Log.Info("FloatingEye: turns to dust.");
    }

    // =====================================================================
    // Sound
    // =====================================================================
    private void Groan()
    {
        nextGroan = phaseTime + RandomRange(GroanPauseMin, GroanPauseMax);
        var next = random.Next(lastGroan < 0 ? groanCount : groanCount - 1);
        if (lastGroan >= 0 && next >= lastGroan) next++; // never the same one twice in a row
        lastGroan = next;
        var view = Vector3.Transform(-Vector3.UnitZ, player.ViewRotation);
        var facing = 0.5f + 0.5f * Vector3.Dot(view, Vector3.Normalize(position - player.EyePosition));
        var groan = sounds[firstGroan + next];
        groan.Stop();
        groan.Volume = phase == Phase.Caught ? 1f
            : MathUtil.Lerp(GroanVolume, 1f, MathUtil.Clamp(phaseTime / TimeToLight, 0f, 1f)) * MathUtil.Lerp(BehindVolume, 1f, facing);
        groan.Play();
    }

    private void PauseSounds(bool pause)
    {
        if (pause == soundPaused) return;
        soundPaused = pause;
        foreach (var sound in sounds)
        {
            if (pause) sound.Pause(); // does nothing when it isn't playing
            else if (sound.PlayState == PlayState.Paused) sound.Play();
        }
    }

    private float RandomRange(float min, float max) => MathUtil.Lerp(min, max, random.NextSingle());
}
