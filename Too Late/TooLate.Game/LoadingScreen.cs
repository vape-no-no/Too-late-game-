using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Stride.Core;
using Stride.Core.Diagnostics;
using Stride.Core.Mathematics;
using Stride.Core.Serialization.Contents;
using Stride.Core.Storage;
using Stride.Engine;
using Stride.Games;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Rendering.Sprites;
using Stride.Shaders.Compiler;
using Stride.UI.Controls;

namespace TooLate;

/// <summary>
/// The loading screen, in the main menu's style: black, the "TOO LATE" title lit by its searching flashlight beam
/// (<see cref="MenuTitle"/>), "Loading" and a thin progress line. Drawn on top of everything, straight to the window.
/// <para>
/// At startup it replaces Stride's default scene loading (<see cref="Install"/>): Stride would load the whole scene
/// before drawing anything (a blank window for seconds, or its own splash screen in release builds). Instead the scene
/// loads in the background behind this screen, then <see cref="TextureStreamer"/> loads its textures; the
/// <see cref="GameManager"/> hides the screen once everything is in (and for the rounds, shows it again while it puts
/// the player in place, see <see cref="Show"/>).
/// </para>
/// </summary>
public sealed class LoadingScreen : GameSystemBase
{
    private static readonly Logger Log = GlobalLogger.GetLogger(nameof(LoadingScreen));

    private const string FontUrl = "UI/HudFont";
    private const string TitleUrl = "UI/MenuTitle";
    /// <summary>Seconds to cover the screen, and to uncover it.</summary>
    private const float FadeInTime = 0.15f;
    private const float FadeOutTime = 0.45f;
    /// <summary>Share of the startup progress line for the scene itself; the textures fill the rest.</summary>
    private const float SceneShare = 0.3f;
    /// <summary>The UI is laid out for this height (see <see cref="GameMenu"/>).</summary>
    private const float UiHeight = 720f;
    private const float TitleWidth = 720f;
    private const float LineWidth = 300f;

    // The menu's colors (GameMenu).
    private static readonly Color Dim = new(150, 144, 132);
    private static readonly Color Faint = new(90, 86, 78);
    private static readonly Color Bone = new(226, 218, 196);

    private readonly string sceneUrl;
    private TextureStreamer textures;
    private SpriteBatch batch;
    private Texture white;
    private SpriteFont font;
    private MenuTitle title;
    private Texture titleTexture;
    private EffectCompilerCache shaders;

    private Task<Scene> sceneTask;
    private float sceneTime;
    private bool startup = true;
    private bool showing = true;
    private float opacity = 1f; // startup begins covered
    private float shownProgress;
    private string status = "Loading";

    private LoadingScreen(IServiceRegistry services, string sceneUrl) : base(services)
    {
        this.sceneUrl = sceneUrl;
        services.AddService(this);
        Enabled = true;
        Visible = true;
        DrawOrder = 10000; // after the scene and its UI
    }

    /// <summary>
    /// Call from the game's <c>Initialize</c> override after <c>base.Initialize()</c>: takes the default scene away
    /// from Stride's synchronous loading (and its splash screen) and loads it behind the loading screen instead.
    /// </summary>
    public static void Install(Game game)
    {
        var scenes = game.SceneSystem;
        var sceneUrl = scenes.InitialSceneUrl;
        scenes.InitialSceneUrl = null;
        // Stride's splash would wait for the scene it no longer loads (and never set the graphics compositor).
        scenes.SplashScreenUrl = null;

        var textures = new TextureStreamer(game.Services) { Quality = GameOptions.Load().Quality };
        game.GameSystems.Add(textures);
        game.GameSystems.Add(new LoadingScreen(game.Services, sceneUrl));
    }

    /// <summary>The screen is up and fully covers the game.</summary>
    public bool IsCovering => showing && opacity >= 1f;

    /// <summary>
    /// Shaders are being compiled. Stride compiles them in the background the first time something is drawn and
    /// shows a plain stand-in look meanwhile (only after shader changes; they are cached on disk).
    /// </summary>
    public bool CompilingShaders
    {
        get
        {
            if (shaders == null) return false;
            try
            {
                var compiling = CompilingShaderTasks(shaders);
                lock (compiling) return compiling.Count > 0;
            }
            catch (MissingMemberException e)
            {
                Log.Error($"LoadingScreen: can't see Stride's shader compiling any more ({e.Message}); not waiting for it.");
                shaders = null;
                return false;
            }
        }
    }

    // The effect compiler's list of shaders being compiled (internal to Stride, stable in 4.4).
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "compilingShaders")]
    private static extern ref Dictionary<ObjectId, Task<EffectBytecodeCompilerResult>> CompilingShaderTasks(EffectCompilerCache cache);

    /// <summary>Covers the game with the loading screen, saying <paramref name="text"/>.</summary>
    public void Show(string text)
    {
        startup = false;
        showing = true;
        status = text;
        shownProgress = 0f;
    }

    /// <summary>Fades the loading screen out.</summary>
    public void Hide() => showing = false;

    protected override void LoadContent()
    {
        base.LoadContent();
        textures = Services.GetSafeServiceAs<TextureStreamer>();
        shaders = Services.GetService<EffectSystem>()?.Compiler as EffectCompilerCache;
        batch = new SpriteBatch(GraphicsDevice);
        white = Texture.New2D(GraphicsDevice, 1, 1, PixelFormat.R8G8B8A8_UNorm, new[] { Color.White });

        var content = Services.GetSafeServiceAs<ContentManager>();
        font = content.Load<SpriteFont>(FontUrl);
        var mask = content.Load<Texture>(TitleUrl, ContentManagerLoaderSettings.StreamingDisabled);
        title = new MenuTitle(GraphicsDevice, Game.GraphicsContext, mask);
        content.Unload(mask);
        titleTexture = ((SpriteFromTexture)((ImageElement)title.Element).Source).Texture;

        if (sceneUrl != null) sceneTask = content.LoadAsync<Scene>(sceneUrl);
    }

    public override void Update(GameTime gameTime)
    {
        var dt = (float)gameTime.Elapsed.TotalSeconds;
        if (sceneTask != null)
        {
            sceneTime += dt;
            if (sceneTask.IsCompleted)
            {
                var scene = sceneTask.Result; // a failed load throws here, like Stride's own loading would
                sceneTask = null;
                textures.Start(scene);
                Services.GetSafeServiceAs<SceneSystem>().SceneInstance.RootScene = scene;
            }
        }

        opacity = showing ? Math.Min(1f, opacity + dt / FadeInTime) : Math.Max(0f, opacity - dt / FadeOutTime);
        textures.Fast = showing;
        if (opacity <= 0f) return;

        title.Update(dt);
        // The line never runs backwards and glides to the real value instead of jumping.
        var progress = Progress();
        shownProgress = Math.Min(progress, shownProgress + dt * 2.5f);
    }

    /// <summary>Real loading progress, 0 to 1.</summary>
    private float Progress()
    {
        if (!startup) return textures.Progress;
        // The scene loads in one piece: a line that creeps on while it does.
        if (sceneTask != null) return SceneShare * (1f - MathF.Exp(-sceneTime / 1.5f));
        return SceneShare + (1f - SceneShare) * textures.Progress;
    }

    public override void Draw(GameTime gameTime)
    {
        if (opacity <= 0f) return;

        var graphics = Game.GraphicsContext;
        var target = GraphicsDevice.Presenter.BackBuffer;
        graphics.CommandList.SetRenderTargetAndViewport(null, target);
        float width = target.ViewWidth, height = target.ViewHeight;
        var scale = height / UiHeight;
        var fade = MathUtil.SmoothStep(opacity);

        batch.Begin(graphics);
        batch.Draw(white, new RectangleF(0, 0, width, height), new Color4(0f, 0f, 0f, fade));

        // Colors are premultiplied: scale all four channels to fade.
        var titleSize = new Vector2(TitleWidth, TitleWidth * titleTexture.Height / titleTexture.Width) * scale;
        var titleAt = new Vector2((width - titleSize.X) * 0.5f, height * 0.5f - titleSize.Y * 0.75f);
        batch.Draw(titleTexture, new RectangleF(titleAt.X, titleAt.Y, titleSize.X, titleSize.Y), new Color4(fade));

        var lineAt = new Vector2((width - LineWidth * scale) * 0.5f, titleAt.Y + titleSize.Y + 34f * scale);
        var lineHeight = Math.Max(1f, MathF.Round(2f * scale));
        batch.Draw(white, new RectangleF(lineAt.X, lineAt.Y, LineWidth * scale, lineHeight), Faint.ToColor4() * fade);
        batch.Draw(white, new RectangleF(lineAt.X, lineAt.Y, LineWidth * scale * shownProgress, lineHeight), Bone.ToColor4() * fade);

        var textSize = 20f * scale;
        var textWidth = font.MeasureString(status, textSize).X;
        batch.DrawString(font, status, textSize, new Vector2((width - textWidth) * 0.5f, lineAt.Y + 14f * scale), Dim.ToColor4() * fade);
        batch.End();
    }

    protected override void Destroy()
    {
        batch?.Dispose();
        white?.Dispose();
        base.Destroy();
    }
}
