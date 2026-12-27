using System.Numerics;
using System.Text;
using LiveMaker.Core.Archive;
using LiveMaker.Core.Imaging;
using LiveMaker.Core.Text;
using LiveMaker.Core.Vm;
using LiveMaker.Media;
using LiveMaker.Media.Audio;
using LiveMaker.Media.Text;
using LiveMaker.Media.Video;
using LiveMaker.Player;
using LiveMaker.Player.Input;
using LiveMaker.Player.Presentation;

namespace AetherLiveMaker;

// No window, device ownership or executable code from the game directory.
internal sealed class GameSession : IDisposable
{
    private readonly Stack<IDisposable> owned = [];
    private readonly MixerAudioHost audio;
    private readonly GameMediaCache media;
    private readonly SoftwareRenderer renderer;
    private readonly SceneInput input;
    private readonly List<int> held = [], pressed = [], released = [];
    private readonly StringBuilder text = new();
    private Vector2 pointer = new(-1, -1);
    private bool leftPress, leftRelease, rightPress, rightRelease;
    private float wheel;
    private int frames;
    public LmVm Vm { get; }
    public ScenePresenter Presenter { get; }
    public AudioMixer Mixer => audio.Mixer;
    public RgbaImage Frame => renderer.Frame;
    public ulong Sequence => renderer.Sequence;

    private T Own<T>(T resource) where T : IDisposable { owned.Push(resource); return resource; }

    public GameSession(string root, string writable, FfmpegBackend backend, bool virtualAudio, Action<string> warn)
    {
        try
        {
            var encoding = new LmEncoding();
            var files = Own(GameFileSystem.Open(root, saveDirectory: writable, encoding: encoding.GameEncoding));
            var project = VmProjectLoader.Load(files, encoding);
            var entry = project?.InitialScript.Text ?? "ゲームメイン.lsb";
            if (!files.Exists(entry)) throw new InvalidDataException("Missing LiveMaker startup script.");
            var scripts = new VfsScriptSource(files, encoding, deferText: true);
            var catalog = new SystemFontCatalog();
            var local = GameFonts.Register(files.GameDirectory, catalog);
            using var embedded = typeof(GameSession).Assembly.GetManifestResourceStream("AetherCJK.otf");
            if (embedded is not null)
            {
                using var buffer = new MemoryStream();
                embedded.CopyTo(buffer);
                catalog.AddMemory(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
            }
            if (!catalog.Faces.Any()) catalog = SystemFontCatalog.ScanSystem(Path.Combine(writable, "font-cache.json"));
            var bundled = catalog.Faces.FirstOrDefault(f => f.Path.Length == 0)?.Face.Names.FirstOrDefault();
            var fonts = Own(new FontProvider(catalog, bundled is null ? null : [bundled]));
            fonts.LoadPixelFonts(files, encoding.GameEncoding, warn);
            media = new(files, encoding.GameEncoding) { ReuseReadOnlyArchiveStills = true };
            var measurer = new VmTextMeasurer(fonts, media, local);
            renderer = new(fonts, project?.Width ?? 800, project?.Height ?? 600)
            {
                KanaFallback = local is null ? null : bundled
            };
            audio = Own(new MixerAudioHost(new AudioMixer(), virtualClock: virtualAudio, external: backend));
            var video = Own(new FfmpegVideoHost(backend, audio));
            Vm = Own(new LmVm(scripts, new VmOptions { CalendarClock = TimeProvider.System }, encoding,
                measurer, audio, renderer, video: video) { Files = files });
            Vm.Diagnostics.Trace += entry =>
            {
                if (entry.Kind is "warning" or "suspected-loop" || entry.Kind.StartsWith("unimpl:", StringComparison.Ordinal))
                    warn($"{entry.Kind} at {entry.Location}: {entry.Detail}");
            };
            media.Diagnostic = Vm.ReportMissingResource;
            Vm.AttachSaves(new(encoding, writable, files.GameDirectory));
            if (project is not null) Vm.LoadProject(project);
            Vm.Start(entry);
            Presenter = new(Vm, media, measurer, fonts);
            renderer.Presenter = Presenter;
            input = new(Vm, Presenter);
        }
        catch { Dispose(); throw; }
    }

    public void Pointer(float x, float y, int button, bool down, float scroll)
    {
        pointer = new(x, y);
        wheel += scroll;
        if (button == 0) { if (down) leftPress = true; else leftRelease = true; }
        if (button == 1) { if (down) rightPress = true; else rightRelease = true; }
    }

    public void Key(int virtualKey, bool down)
    {
        if (down && !held.Contains(virtualKey)) { held.Add(virtualKey); pressed.Add(virtualKey); }
        if (!down && held.Remove(virtualKey)) released.Add(virtualKey);
    }

    public void Text(int code) { if (Rune.IsValid(code)) text.Append(char.ConvertFromUtf32(code)); }

    private void ClearEdges()
    {
        leftPress = leftRelease = rightPress = rightRelease = false;
        wheel = 0;
        pressed.Clear(); released.Clear(); text.Clear();
    }

    public void Suspend()
    {
        ClearEdges();
        pointer = new(-1, -1);
        held.Clear();
        input.Suspend();
        // Games can update their persistent slot index after the GameSave
        // instruction. A mobile process may be evicted without a later Close.
        Vm.SaveStatus();
    }

    public void Tick(uint deltaMs)
    {
        long now = Vm.Now + deltaMs;
        bool inside = pointer.X >= 0 && pointer.X < Vm.Width && pointer.Y >= 0 && pointer.Y < Vm.Height;
        input.Apply(new PlayerInput(pointer, inside, leftPress, leftRelease, rightPress, wheel, pressed,
            released, held, text.ToString(), "", 0, RightReleased: rightRelease), now);
        ClearEdges();
        Vm.Update(now);
        if (Vm.State == VmState.Faulted)
            throw new InvalidDataException($"LiveMaker failed at {Vm.Location}: {Vm.Diagnostics.Errors.LastOrDefault()?.Detail}");
        var scene = Presenter.Build();
        var mask = Vm.Flip is { Wipe: >= 19 and <= 21, Source.Length: > 0 } flip && flip.Progress(now) < 1
            ? media.TransitionMask(flip.Source) : null;
        renderer.Render(scene, Vm.Flip, now, mask);
        if (++frames % 60 == 0 || media.NeedsTrim(frames % 8 == 0))
        {
            var sources = SceneResources.Sources(Vm.Scene);
            var retained = new HashSet<RgbaImage>(media.ReferencedImages(sources), ReferenceEqualityComparer.Instance);
            SceneResources.Images(scene, retained);
            media.Trim(sources, retained);
            audio.TrimIdle();
        }
    }

    public void Dispose()
    {
        Exception? failure = null;
        while (owned.TryPop(out var resource))
        {
            try { resource.Dispose(); }
            catch (Exception ex) { failure ??= ex; }
        }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
