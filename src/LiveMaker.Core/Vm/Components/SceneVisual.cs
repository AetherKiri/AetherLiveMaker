using LiveMaker.Core.Formats.Lsb;

namespace LiveMaker.Core.Vm;

public sealed class SceneVisual(uint seed, long now)
{
    public uint Seed { get; } = seed;
    public long ElapsedMs { get; internal set; }
    internal bool Initialized { get; set; }
    internal long LastUpdate { get; set; } = now;
    internal GalAnimation? Image { get; set; }
    public ParticleSimulation? Particles { get; internal set; }
    public FireSimulation? Fire { get; internal set; }
    public List<VisualTrailSample> Trail { get; } = [];
    internal Dictionary<PropertyType, LiveParser> Expressions { get; } = [];
    public LiveMaker.Core.Cinema.CinemaTimeline? ParticleMotionSource { get; internal set; }
}

internal sealed class GalAnimation(int[] durations)
{
    public int[] Durations { get; } = durations;
    public long PeriodMs { get; } = durations.Sum(d => (long)d);
    public long FrameMs { get; set; }
    public int? RepeatDelayMs { get; set; }
    public bool Finished { get; set; }
}

public sealed record VisualTrailSample(long AtMs, int X, int Y, double ZoomX, double ZoomY, double Angle, int Alpha, int Index);
