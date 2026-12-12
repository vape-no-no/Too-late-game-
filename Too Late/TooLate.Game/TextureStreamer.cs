using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Stride.Core;
using Stride.Core.Diagnostics;
using Stride.Engine;
using Stride.Games;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Streaming;

namespace TooLate;

/// <summary>
/// Texture loading and texture quality. Stride streams textures in on its own: a few at a time and two mip levels per
/// step, so surfaces start blurry and sharpen over several seconds, and it has no size limit. This system takes over:
/// every streamed texture is loaded completely, in one step, up to the size limit of the quality setting
/// (<see cref="MaxTextureSize"/>) for the surfaces of the scene's models; everything else is always loaded in full.
/// While a loading screen is up (<see cref="Fast"/>) many textures load at once; otherwise only a few, so a quality
/// change during play reloads them without hitches. Lower limits really free video memory: the dropped mip levels are
/// not on the GPU at all.
/// It drives Stride's own streaming objects through three of their internal members (stable in Stride 4.4). If they are
/// ever missing, it logs an error and leaves streaming to Stride (full quality, loads gradually).
/// </summary>
public sealed class TextureStreamer : GameSystemBase
{
    /// <summary>Largest side, in pixels, of the scene's surface textures at each quality setting.</summary>
    public static int MaxTextureSize(QualityLevel quality) => quality switch
    {
        QualityLevel.Low => 256,
        QualityLevel.Medium => 512,
        QualityLevel.High => 1024,
        _ => int.MaxValue,
    };

    /// <summary>Texture loads running at once while a loading screen is up, and during play.</summary>
    private const int FastLoads = 32;
    private const int BackgroundLoads = 4;

    // Stride decides nothing for the textures any more: this system streams them.
    private static readonly StreamingOptions Manual = new() { IgnoreResource = true };

    private static readonly Logger Log = GlobalLogger.GetLogger(nameof(TextureStreamer));

    private readonly StreamingManager streaming;
    private readonly List<(StreamingTexture Texture, Task Task)> loading = new();
    /// <summary>Textures whose data could not be read; skipped from then on.</summary>
    private readonly HashSet<StreamingTexture> failed = new();
    /// <summary>Textures of the scene's model materials: the ones the quality setting limits.</summary>
    private readonly HashSet<Texture> surfaces = new();
    private int maxSize = int.MaxValue;
    private bool started;
    private bool broken;

    public TextureStreamer(IServiceRegistry services) : base(services)
    {
        streaming = services.GetSafeServiceAs<StreamingManager>();
        services.AddService(this);
        Enabled = true;
        UpdateOrder = -100; // before Stride's streaming manager, so it never starts on a texture first
    }

    /// <summary>Quality setting: limits the size of the scene's surface textures. Applies right away.</summary>
    public QualityLevel Quality
    {
        set => maxSize = MaxTextureSize(value);
    }

    /// <summary>A loading screen is up: load many textures at once.</summary>
    public bool Fast { get; set; }

    /// <summary>Every texture is loaded at the current quality (always true when Stride streams them itself).</summary>
    public bool IsSettled { get; private set; }

    /// <summary>Share of the texture data loaded so far, 0 to 1 (1 when settled).</summary>
    public float Progress { get; private set; }

    /// <summary>Starts loading: the textures of <paramref name="scene"/>'s models are the ones the quality setting limits.</summary>
    public void Start(Scene scene)
    {
        CollectSurfaces(scene);
        started = true;
    }

    private void CollectSurfaces(Scene scene)
    {
        foreach (var entity in scene.Entities) CollectSurfaces(entity);
        foreach (var child in scene.Children) CollectSurfaces(child);
    }

    private void CollectSurfaces(Entity entity)
    {
        if (entity.Get<ModelComponent>() is { } component)
        {
            if (component.Model != null)
                foreach (var instance in component.Model.Materials) CollectSurfaces(instance?.Material);
            foreach (var material in component.Materials.Values) CollectSurfaces(material);
        }
        foreach (var child in entity.Transform.Children) CollectSurfaces(child.Entity);
    }

    private void CollectSurfaces(Material material)
    {
        if (material == null) return;
        foreach (var pass in material.Passes)
            if (pass.Parameters?.ObjectValues is { } values)
                foreach (var value in values)
                    if (value is Texture texture) surfaces.Add(texture);
    }

    public override void Update(GameTime gameTime)
    {
        if (broken) return;
        try
        {
            Stream();
        }
        catch (MissingMemberException e)
        {
            // Stride changed its internals: give the textures back to Stride's own streaming.
            broken = true;
            IsSettled = true;
            Progress = 1f;
            lock (streaming.Resources)
                foreach (var resource in streaming.Resources) resource.StreamingOptions = null;
            Log.Error($"TextureStreamer: Stride's streaming internals changed ({e.Message}); textures stream the default way, at full quality.");
        }
    }

    private void Stream()
    {
        // The same lock as Stride's manager; the content loader registers new textures under it from other threads.
        lock (streaming.Resources)
        {
            for (var i = loading.Count - 1; i >= 0; i--)
            {
                var (texture, task) = loading[i];
                if (!task.IsCompleted) continue;
                if (task.IsFaulted)
                {
                    failed.Add(texture);
                    Log.Error($"TextureStreamer: could not load a texture: {task.Exception?.InnerException?.Message}");
                }
                FlushSync(texture); // swaps the new texture data in (main thread only)
                loading.RemoveAt(i);
            }

            var maxLoads = Fast ? FastLoads : BackgroundLoads;
            double wanted = 0, loaded = 0;
            foreach (var resource in streaming.Resources)
            {
                if (resource is not StreamingTexture texture) continue;
                if (texture.StreamingOptions is not { IgnoreResource: true }) texture.StreamingOptions = Manual;
                if (!started || failed.Contains(texture)) continue;

                var target = TargetMips(texture);
                var weight = Pixels(texture, target);
                wanted += weight;
                if (texture.CurrentResidency == target && texture.AllocatedResidency == target)
                {
                    loaded += weight;
                    continue;
                }
                loaded += Math.Min(weight, Pixels(texture, texture.AllocatedResidency));
                if (loading.Count < maxLoads && CanBeUpdated(texture))
                {
                    var task = StreamAsyncInternal(texture, target);
                    task.Start();
                    loading.Add((texture, task));
                }
            }

            IsSettled = started && loaded >= wanted;
            Progress = !started ? 0f : wanted > 0 ? (float)(loaded / wanted) : 1f;
        }
    }

    /// <summary>Mip levels to keep on the GPU: all of them, minus the largest ones beyond the quality's size limit.</summary>
    private int TargetMips(StreamingTexture texture)
    {
        var mips = texture.TotalMipLevels;
        if (maxSize == int.MaxValue || !surfaces.Contains(texture.Texture)) return mips;

        var skip = 0;
        var largest = Math.Max(texture.TotalWidth, texture.TotalHeight);
        while ((largest >> skip) > maxSize && mips - skip > 1) skip++;
        // Block-compressed textures need a top level whose sides are multiples of 4.
        if (texture.Format.IsCompressed)
            while (skip > 0 && (((texture.TotalWidth >> skip) & 3) != 0 || ((texture.TotalHeight >> skip) & 3) != 0)) skip--;
        return mips - skip;
    }

    /// <summary>Texels of the top level when <paramref name="mips"/> levels are loaded (a stand-in for its data size).</summary>
    private static double Pixels(StreamingTexture texture, int mips)
    {
        if (mips <= 0) return 0;
        var top = texture.TotalMipLevels - mips;
        return (double)Math.Max(1, texture.TotalWidth >> top) * Math.Max(1, texture.TotalHeight >> top) * texture.ArraySize;
    }

    // Stride's internal streaming steps (the same calls its StreamingManager makes).
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "StreamAsyncInternal")]
    private static extern Task StreamAsyncInternal(StreamableResource resource, int residency);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_CanBeUpdated")]
    private static extern bool CanBeUpdated(StreamingTexture texture);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "FlushSync")]
    private static extern void FlushSync(StreamingTexture texture);
}
