using System;
using System.Collections.Generic;
using Stride.Core.Mathematics;
using Stride.Engine;

namespace TooLate;

/// <summary>What the flashlight lights during the <see cref="LoadingTour"/>.</summary>
internal enum LoadingLight
{
    /// <summary>The beam is on everything in view.</summary>
    Everything,
    /// <summary>The beam is on, but nothing is in it.</summary>
    Nothing,
    /// <summary>The flashlight is dead and the eyes are used to the dark.</summary>
    Dark,
}

/// <summary>
/// Behind the loading screen: looks once all around the place, up and down, in every light a round can have, with the TVs
/// on. A shader is only compiled, and a texture only handed to the graphics card, when something is drawn with it, and that
/// stops the game for a moment. So everything is drawn here, and not for the first time when the player turns around. Each
/// place needs it once per game start and quality setting.
/// </summary>
internal sealed class LoadingTour(Entity view, Flashlight flashlight)
{
    /// <summary>A little more than a quarter turn, so the four sides, up and down leave nothing out.</summary>
    private const float FieldOfView = 95f;
    private static readonly Vector2[] Directions = // yaw and pitch in degrees
    {
        new(0f, 0f), new(90f, 0f), new(180f, 0f), new(270f, 0f), new(0f, 89f), new(0f, -89f),
    };
    private static readonly LoadingLight[] Lights = { LoadingLight.Everything, LoadingLight.Nothing, LoadingLight.Dark };
    /// <summary>
    /// Views in a row, everything twice, in which nothing was left to load: what was still compiling the first time is
    /// drawn with its finished shader the second time.
    /// </summary>
    private static readonly int ReadyViews = 2 * Directions.Length * Lights.Length;

    private readonly CameraComponent camera = view.Get<CameraComponent>();
    private readonly HashSet<(object Place, QualityLevel Quality)> seen = new();
    private (object Place, QualityLevel Quality) current;
    private IReadOnlyList<TvStatic> tvs;
    private float oldFieldOfView;
    private int shown;
    private int ready;

    /// <summary>The tour still has views to show.</summary>
    public bool IsRunning { get; private set; }

    /// <summary>Starts the tour of <paramref name="place"/> (any object that stands for it), unless it has been seen already.</summary>
    public void Begin(object place, IReadOnlyList<TvStatic> placeTvs)
    {
        End();
        current = (place, flashlight.Quality);
        if (seen.Contains(current)) return;
        IsRunning = true;
        tvs = placeTvs;
        shown = ready = 0;
        oldFieldOfView = camera.VerticalFieldOfView;
        camera.VerticalFieldOfView = FieldOfView;
        foreach (var tv in tvs) tv.ShownForLoading = true;
    }

    /// <summary>
    /// Shows the next view, one per frame, after the scripts of the camera and the flashlight. <paramref name="idle"/>:
    /// nothing is loading or compiling right now.
    /// </summary>
    public void Update(bool idle)
    {
        if (!IsRunning) return;
        ready = idle ? ready + 1 : 0;
        if (ready > ReadyViews)
        {
            seen.Add(current);
            End();
            GC.Collect(); // what loading and compiling left behind; later it would cost a frame during play
            return;
        }

        var direction = Directions[shown % Directions.Length];
        var light = Lights[shown / Directions.Length % Lights.Length];
        shown++;
        var rotation = Quaternion.RotationYawPitchRoll(MathUtil.DegreesToRadians(direction.X), MathUtil.DegreesToRadians(direction.Y), 0f);
        view.Transform.Rotation = rotation;
        flashlight.ShowForLoading(view.Transform.Position, rotation, light);
    }

    /// <summary>Everything is as it was before <see cref="Begin"/>; the camera's script turns it back by itself.</summary>
    public void End()
    {
        if (!IsRunning) return;
        IsRunning = false;
        camera.VerticalFieldOfView = oldFieldOfView;
        flashlight.EndShowForLoading();
        foreach (var tv in tvs) tv.ShownForLoading = false;
    }
}
