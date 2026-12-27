using LiveMaker.Core.Archive;
using LiveMaker.Core.Formats.Lcm;
using LiveMaker.Core.Formats.Lsb;
using LiveMaker.Core.Imaging;
using LiveMaker.Core.Vm;
using LiveMaker.Media;
using LiveMaker.Media.Audio;
using LiveMaker.Media.Text;

namespace LiveMaker.Player.Presentation;

/// <summary>Pins resources without loading them or querying evaluated VM properties.</summary>
public static partial class SceneResources
{
    // The VM and nested presentation/layout snapshots can release pins without any cache mutation.
    // Recheck those within eight frames under pressure; keep the normal 60-frame pin census for stats.
    internal const int PinnedRecheckFrames = 8;
    internal static bool TrimIfNeeded(int frame, SceneGraph graph, GameMediaCache media, PresentationRenderer renderer, MixerAudioHost? audio = null)
    {
        bool recheckPins = frame % PinnedRecheckFrames == 0;
        if (frame % 60 == 0) { audio?.TrimIdle(); renderer.TrimIdleAtlases(); }
        else if (!media.NeedsTrim(recheckPins) && !renderer.TexturesNeedTrim(recheckPins)) return false;
        Trim(graph, media, renderer);
        return true;
    }
    internal static void Trim(SceneGraph graph, GameMediaCache media, PresentationRenderer renderer)
    {
        var sources = Sources(graph);
        var retained = new HashSet<RgbaImage>(media.ReferencedImages(sources), ReferenceEqualityComparer.Instance);
        renderer.TrimTextures(retained); // Adds retained layout, surface, and transition dependencies for both caches.
        media.Trim(sources, retained);
    }
}
