using System;
using Stride.Audio;
using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Media;

namespace TooLate;

/// <summary>
/// The quiet, creepy music under a round (sound asset "Audio/RoundAmbience"). <see cref="GameManager"/>
/// puts it on the camera entity and says every frame whether a round runs (<see cref="Active"/>) and whether something is
/// near that the player has to hear (<see cref="Hushed"/>). The music fades itself in and out, sinks under the pause and
/// mod menus, begins each round at a random place in the track and does not play at all while it is silent.
/// </summary>
/// <remarks>
/// The asset must not be streamed from disk (StreamFromDisk): Stride sometimes takes a new streamed sound for one that is
/// already playing, never starts it, and the first round has no music. Kept in memory it takes about 29 MB.
/// <para>
/// The file is a seamless loop, but only as a whole: started in the middle, Stride would jump back to there. So after a
/// start in the middle, the music sinks away just before the end of the file and comes back from its beginning
/// (<see cref="TurnTime"/>), and from then on the whole file loops by itself. The file begins and ends in a moment that is
/// nearly silent anyway.
/// </para>
/// </remarks>
public class RoundAmbience : SyncScript
{
    // Times in seconds, levels as a factor on the volume
    private const float FadeInTime = 5f;
    private const float FadeOutTime = 1.5f;
    private const float PausedLevel = 0.35f;
    private const float PauseFadeTime = 0.4f;
    private const float HushedLevel = 0.25f;
    private const float HushTime = 0.5f;
    private const float UnhushTime = 3f;
    private const float TurnTime = 2f;
    /// <summary>The music has sunk away this long before the end of the file.</summary>
    private const float TurnMargin = 0.5f;
    /// <summary>A round's music starts at least this long before the end of the file.</summary>
    private const int ShortestStart = 40;

    /// <summary>A round is running, also while it is paused.</summary>
    [DataMemberIgnore]
    public bool Active { get; set; }

    /// <summary>The music drops to a quarter, so a quiet sound nearby can be heard.</summary>
    [DataMemberIgnore]
    public bool Hushed { get; set; }

    /// <summary>Volume of the music, 0 to 1. Low, so that footsteps and breathing are clearly heard over it.</summary>
    public float Volume { get; set; } = 0.3f;

    private readonly Random random = new();
    private Sound sound;
    private SoundInstance music;
    private bool playing;
    private bool startedMidway;    // the file has not been played to its end yet since the start in the middle
    private float fade;            // 0 silent .. 1 the round's music is fully there
    private float pauseLevel = 1f;
    private float hushLevel = 1f;
    private float turn = 1f;       // 0 while the music goes back to the beginning of the file

    public RoundAmbience()
    {
        // After GameManager (20), so this frame's round state is in.
        Priority = 25;
    }

    public override void Start()
    {
        sound = Content.Load<Sound>("Audio/RoundAmbience");
        music = sound.CreateInstance();
        music.IsLooping = true;
    }

    public override void Cancel()
    {
        music?.Dispose();
        music = null;
        if (sound != null) Content.Unload(sound);
        sound = null;
        playing = false;
        fade = 0f;
    }

    public override void Update()
    {
        var dt = (float)Game.UpdateTime.Elapsed.TotalSeconds;
        fade = Active ? Approach(fade, 1f, dt / FadeInTime) : Approach(fade, 0f, dt / FadeOutTime);
        pauseLevel = Approach(pauseLevel, GameAudio.Paused ? PausedLevel : 1f, dt * (1f - PausedLevel) / PauseFadeTime);
        hushLevel = Approach(hushLevel, Hushed ? HushedLevel : 1f, dt * (1f - HushedLevel) / (Hushed ? HushTime : UnhushTime));

        if (fade <= 0f)
        {
            if (playing) music.Stop();
            playing = false;
            return;
        }

        if (!playing)
        {
            playing = true;
            turn = 1f;
            PlayFrom(random.Next(Math.Max(1, (int)sound.TotalLength.TotalSeconds - ShortestStart)));
        }

        var ending = startedMidway && (sound.TotalLength - music.Position).TotalSeconds < TurnTime + TurnMargin;
        turn = Approach(turn, ending ? 0f : 1f, dt / TurnTime);
        if (ending && turn <= 0f) PlayFrom(0);

        // Squared: the ear hears that as an even fade.
        music.Volume = MathUtil.Clamp(Volume, 0f, 1f) * fade * fade * turn * turn * pauseLevel * hushLevel;
    }

    /// <summary>
    /// (Re)starts the music at <paramref name="second"/> of the file. Whole seconds only: at 44.1 kHz they are whole
    /// samples, with a fraction Stride can swap the left and right channel.
    /// </summary>
    private void PlayFrom(int second)
    {
        music.Stop();
        music.Volume = 0f;
        music.SetRange(second > 0 ? new PlayRange(TimeSpan.FromSeconds(second), sound.TotalLength) : new PlayRange());
        music.Play();
        startedMidway = second > 0;
    }

    /// <summary><paramref name="value"/> moved towards <paramref name="target"/> by at most <paramref name="step"/>.</summary>
    private static float Approach(float value, float target, float step) =>
        value < target ? Math.Min(value + step, target) : Math.Max(value - step, target);
}
