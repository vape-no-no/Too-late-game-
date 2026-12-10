using System;
using System.Globalization;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Graphics;
using Stride.UI;
using Stride.UI.Controls;
using Stride.UI.Panels;

namespace TooLate;

/// <summary>
/// Dev-only (mod menu) battery ESP: a screen-space marker drawn over the battery, visible through walls.
/// Off-screen (or behind the camera) the marker sticks to the screen edge in the direction to turn.
/// </summary>
internal sealed class EspMarker
{
    private static readonly Color Green = new(0, 255, 65);
    private const float UiHeight = 720f; // FixedHeightAdaptableWidth: the UI is always 720 units tall
    private const float BoxSize = 22f;
    private const float BoxBorder = 2f;
    private const float LabelGap = 3f; // between the box and the label
    private const float LabelHeight = 20f; // room kept for the label when the box is near the bottom edge
    private const float EdgeInset = 20f; // edge-pinned box: distance of its center from the screen edge
    private const float LabelEdge = 70f; // closer than this to a side edge, the label shifts so it stays on screen

    private readonly Canvas canvas;
    private readonly Border box;
    private readonly TextBlock label;
    private readonly Border labelBack; // dark backing so the green text reads over brightly lit surfaces

    // Last values pushed to the UI, so per-frame calls only touch elements (and invalidate layout) on real changes.
    private Vector2 shownPosition = new(-1f, -1f);
    private int shownTenths = -1;

    /// <summary>Full-screen layer holding the marker; never hit-testable.</summary>
    public UIElement Root => canvas;

    public EspMarker(SpriteFont font)
    {
        box = new Border
        {
            Width = BoxSize,
            Height = BoxSize,
            BorderThickness = new Thickness(BoxBorder, BoxBorder, BoxBorder, BoxBorder),
            BorderColor = Green,
            CanBeHitByUser = false,
        };
        box.SetCanvasPinOrigin(new Vector3(0.5f, 0.5f, 0f));
        label = new TextBlock
        {
            Font = font,
            TextSize = 15,
            TextColor = Green,
            CanBeHitByUser = false,
        };
        labelBack = new Border
        {
            BackgroundColor = new Color(0, 0, 0, 150), // premultiplied alpha
            Padding = new Thickness(4, 1, 4, 1),
            CanBeHitByUser = false,
            Content = label,
        };
        canvas = new Canvas
        {
            CanBeHitByUser = false,
            Visibility = Visibility.Collapsed,
            Children = { box, labelBack },
        };
    }

    /// <summary>
    /// Places the marker over <paramref name="target"/> (world position) as seen by <paramref name="camera"/>;
    /// hides it when <paramref name="target"/> is null. Call every frame after the camera has moved.
    /// </summary>
    public void Update(Vector3? target, CameraComponent camera)
    {
        var visibility = target.HasValue ? Visibility.Visible : Visibility.Collapsed;
        if (canvas.Visibility != visibility) canvas.Visibility = visibility;
        if (!target.HasValue) return;

        // View space from this frame's camera transform (camera.ViewMatrix is only refreshed at draw time).
        // The camera is a root entity, so its local transform is its world transform. Stride views look down -Z.
        var transform = camera.Entity.Transform;
        var offset = target.Value - transform.Position;
        var view = Vector3.Transform(offset, Quaternion.Conjugate(transform.Rotation));

        // Normalized device coordinates (-1..1, +y up) without the perspective divide: the divide by the (positive)
        // depth in front of the camera doesn't change the direction from the screen center, and skipping it keeps
        // the direction right (and continuous) when the target is behind the camera.
        var tanHalfFov = MathF.Tan(MathUtil.DegreesToRadians(camera.VerticalFieldOfView) * 0.5f);
        var aspect = AspectRatio(camera);
        var dirX = view.X / (tanHalfFov * aspect);
        var dirY = view.Y / tanHalfFov;

        // Area the box center may occupy, in NDC: the screen minus an inset from its edges.
        var uiWidth = UiHeight * aspect;
        var maxX = 1f - 2f * EdgeInset / uiWidth;
        var maxY = 1f - 2f * EdgeInset / UiHeight;

        float ndcX, ndcY;
        var depth = -view.Z;
        if (depth > 1e-4f && MathF.Abs(dirX) <= maxX * depth && MathF.Abs(dirY) <= maxY * depth)
        {
            ndcX = dirX / depth;
            ndcY = dirY / depth;
        }
        else
        {
            // Off-screen or behind: slide along the ray from the screen center to the inset border.
            if (MathF.Abs(dirX) < 1e-6f && MathF.Abs(dirY) < 1e-6f) dirY = -1f; // dead behind: bottom center
            var scale = MathF.Min(MathF.Abs(dirX) > 1e-6f ? maxX / MathF.Abs(dirX) : float.MaxValue,
                                  MathF.Abs(dirY) > 1e-6f ? maxY / MathF.Abs(dirY) : float.MaxValue);
            ndcX = dirX * scale;
            ndcY = dirY * scale;
        }

        var position = new Vector2(0.5f + 0.5f * ndcX, 0.5f - 0.5f * ndcY);
        if (position != shownPosition)
        {
            shownPosition = position;
            box.SetCanvasRelativePosition(new Vector3(position, 0f));

            // Label under the box, or above it when it wouldn't fit below. Centered on the box, except near a side
            // edge where its pin slides toward that edge (left-aligned at the very left...) so it stays on screen.
            var labelAbove = position.Y > 1f - (BoxSize * 0.5f + LabelGap + LabelHeight) / UiHeight;
            var labelOffset = (BoxSize * 0.5f + LabelGap) / UiHeight;
            var edge = LabelEdge / uiWidth;
            var pinX = position.X < edge ? 0.5f * position.X / edge
                : position.X > 1f - edge ? 1f - 0.5f * (1f - position.X) / edge
                : 0.5f;
            labelBack.SetCanvasRelativePosition(new Vector3(position.X, position.Y + (labelAbove ? -labelOffset : labelOffset), 0f));
            labelBack.SetCanvasPinOrigin(new Vector3(pinX, labelAbove ? 1f : 0f, 0f));
        }

        var tenths = (int)MathF.Round(offset.Length() * 10f);
        if (tenths != shownTenths)
        {
            shownTenths = tenths;
            label.Text = string.Format(CultureInfo.InvariantCulture, "BATTERY {0:0.0} m", tenths / 10f);
        }
    }

    /// <summary>
    /// Aspect ratio the camera renders with. It's updated at draw time, so it holds last frame's value (only unset
    /// before the first frame is drawn); falls back to the back buffer.
    /// </summary>
    private static float AspectRatio(CameraComponent camera)
    {
        var aspect = camera.ActuallyUsedAspectRatio;
        if (aspect > 0f && float.IsFinite(aspect)) return aspect;
        var backBuffer = camera.Entity.EntityManager?.Services.GetService<IGraphicsDeviceService>()?.GraphicsDevice?.Presenter?.BackBuffer;
        return backBuffer != null && backBuffer.Height > 0 ? (float)backBuffer.Width / backBuffer.Height : 16f / 9f;
    }
}
