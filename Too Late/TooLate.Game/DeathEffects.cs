using System;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Rendering.Compositing;
using Stride.Rendering.Images;

namespace TooLate;

/// <summary>
/// Heartbeat screen effects of dying, played on the post-processing vignette and the field of view (owned by
/// <see cref="GameManager"/>):
///  - while the vision fades in the dark a heartbeat slowly shows up: the screen corners pulse red ("lub-dub") and the
///    view throbs, stronger and faster as the dark time runs out;
///  - when the player dies the heart gives one heavy "hit" (a bright red flush and a hard throb), then stops; the
///    corners stay red during the fall.
/// </summary>
internal sealed class DeathEffects
{
    // Heartbeat while the vision fades
    private const float CalmBpm = 72f;   // when the pulse starts to show
    private const float PanicBpm = 118f; // right before the end
    /// <summary>Strength of the dark-time beats when the vision is completely gone (the death hit is 1).</summary>
    private const float DarkPulse = 0.55f;
    private const float DubDelay = 0.22f;
    private const float DubStrength = 0.6f;
    private const float PulseAttack = 0.05f;
    private const float PulseDecay = 8f;

    // The hit when the player dies: one heavy beat with a slower fall-off, and its weaker "dub".
    private const float HitAttack = 0.04f;
    private const float HitDecay = 2.2f;
    private const float HitDubDelay = 0.3f;
    private const float HitDubStrength = 0.45f;

    /// <summary>Red of the screen corners at the height of a beat.</summary>
    private static readonly Color3 Red = new(0.55f, 0.01f, 0.01f);
    /// <summary>After the death hit the corners stay this red (fraction of <see cref="Red"/>) while the player falls.</summary>
    private const float DeadRedHold = 0.45f;
    /// <summary>
    /// Vignette radius (0 = center, 1 = corners) while dying: the dark vignette narrows to <see cref="DarkRadius"/> as
    /// the vision goes; each beat pulls the red in by up to <see cref="BeatReach"/>.
    /// </summary>
    private const float DarkRadius = 0.45f;
    private const float BeatReach = 0.18f;
    /// <summary>The view narrows by this fraction of the field of view at the height of a beat.</summary>
    private const float FovThrob = 0.035f;

    private readonly Vignetting vignette;
    private readonly CameraComponent camera;
    private readonly float baseAmount;
    private readonly float baseRadius;
    private readonly Color3 baseColor;
    private float beatClock;     // seconds since the current dark-time beat started
    private float baseFov = -1f; // field of view before the throbbing started; < 0 while not throbbing
    private bool heartStopped;   // the death hit has been played

    public DeathEffects(ISceneRenderer gameRenderer, CameraComponent camera)
    {
        this.camera = camera;
        if (Flashlight.FindForwardRenderer(gameRenderer)?.PostEffects is PostProcessingEffects post)
        {
            foreach (var transform in post.ColorTransforms.Transforms)
            {
                if (transform is not Vignetting found) continue;
                vignette = found;
                baseAmount = found.Amount;
                baseRadius = found.Radius;
                baseColor = found.Color;
                break;
            }
        }
    }

    /// <summary>Call every frame.</summary>
    /// <param name="dt">Frame time in seconds.</param>
    /// <param name="visionLoss">0..1: how much of the dark-adjusted vision is gone; the heartbeat grows with it.</param>
    /// <param name="deathTime">Seconds since the player died, or negative while alive.</param>
    /// <param name="fadeOut">0..1: back to the normal look (while the end screen fades in).</param>
    public void Update(float dt, float visionLoss, float deathTime, float fadeOut)
    {
        var dying = deathTime >= 0f;
        if (!dying) heartStopped = false;
        else if (!heartStopped)
        {
            heartStopped = true;
            GameAudio.HeartHit(HitDubDelay, HitDubStrength);
        }
        float pulse, red;
        if (dying)
        {
            pulse = Math.Max(Envelope(deathTime, HitAttack, HitDecay), HitDubStrength * Envelope(deathTime - HitDubDelay, HitAttack, HitDecay));
            red = Math.Max(pulse, DeadRedHold * MathUtil.Clamp(deathTime / HitAttack, 0f, 1f));
            visionLoss = 1f;
        }
        else if (visionLoss > 0f)
        {
            // The beat speeds up as the end comes; the clock carries over so a tempo change never skips a beat.
            var interval = 60f / MathUtil.Lerp(CalmBpm, PanicBpm, visionLoss);
            beatClock += dt;
            if (beatClock >= interval)
            {
                beatClock %= interval;
                GameAudio.Heartbeat(visionLoss, DubDelay - beatClock, DubStrength);
            }
            var beat = Math.Max(Envelope(beatClock, PulseAttack, PulseDecay), DubStrength * Envelope(beatClock - DubDelay, PulseAttack, PulseDecay));
            pulse = DarkPulse * visionLoss * beat;
            red = pulse;
        }
        else
        {
            beatClock = 0f;
            pulse = red = 0f;
        }

        fadeOut = MathUtil.Clamp(fadeOut, 0f, 1f);
        if (vignette != null)
        {
            var amount = MathUtil.Lerp(baseAmount, 1f, visionLoss);
            var radius = MathUtil.Lerp(baseRadius, DarkRadius, visionLoss) - BeatReach * pulse;
            vignette.Amount = MathUtil.Lerp(amount, baseAmount, fadeOut);
            vignette.Radius = MathUtil.Lerp(Math.Max(radius, 0f), baseRadius, fadeOut);
            vignette.Color = Color3.Lerp(Color3.Lerp(baseColor, Red, red), baseColor, fadeOut);
        }

        if (camera == null) return;
        if (dying || visionLoss > 0f)
        {
            if (baseFov < 0f) baseFov = camera.VerticalFieldOfView;
            camera.VerticalFieldOfView = baseFov * (1f - FovThrob * pulse * (1f - fadeOut));
        }
        else if (baseFov >= 0f)
        {
            camera.VerticalFieldOfView = baseFov;
            baseFov = -1f;
        }
    }

    /// <summary>A beat <paramref name="t"/> seconds after it started: a quick rise, then an exponential fall.</summary>
    private static float Envelope(float t, float attack, float decay) =>
        t < 0f ? 0f : t < attack ? t / attack : MathF.Exp(-(t - attack) * decay);
}
