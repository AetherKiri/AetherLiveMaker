using System.Numerics;
using FontStashSharp;
using FontStashSharp.Interfaces;
using LiveMaker.Core.Imaging;
using LiveMaker.Media.Text;
using LiveMaker.Media.Diagnostics;
using Raylib_cs;
using DrawingRectangle = System.Drawing.Rectangle;

namespace LiveMaker.Player.Presentation;

internal sealed class RaylibTextRenderer(FontProvider fonts, TextureCache images, CacheLifetime lifetime) : IFontStashRenderer, ITexture2DManager, IDisposable
{
    private sealed class Atlas(Texture2D texture) : IDisposable
    {
        public Texture2D Texture = texture;
        public void Dispose() { if (Texture.Id != 0) { Raylib.UnloadTexture(Texture); Texture = default; } }
    }
    private readonly List<Atlas> atlases = [];
    private readonly HashSet<object> live = new(ReferenceEqualityComparer.Instance);
    public HashSet<RgbaImage> PixelImages { get; } = new(ReferenceEqualityComparer.Instance);
    private long draws, uploads, evictions, activeWorkingSet, lastGlyphUse, atlasRevision, bytes;
    private bool resetPending, rebuilding, pagesChanged;
    public long BudgetBytes
    {
        get;
        set { if (field != value) resetPending = Statistics.Bytes > Math.Max(value, activeWorkingSet); field = value; }
    } = 16L * 1024 * 1024;
    public CacheStatistics Statistics => new(atlases.Count(a => a.Texture.Id != 0), atlases.Sum(a => (long)a.Texture.Width * a.Texture.Height * 4), draws, uploads, evictions, BudgetBytes, activeWorkingSet);
    public void BeginFrame()
    {
        PixelImages.Clear();
        fonts.BeginFrame();
        rebuilding = resetPending;
        if (resetPending) ResetPages();
    }
    public void TrimIdle()
    {
        if (atlases.Count == 0 || !lifetime.Expired(lifetime.Now, lastGlyphUse)) return;
        activeWorkingSet = 0;
        ResetPages();
    }
    private void ResetPages()
    {
        evictions += Statistics.Entries;
        fonts.ResetAtlases();
        // PlatformAgnostic FontSystem.Reset drops atlas references but leaves GPU ownership to the adapter.
        foreach (var atlas in atlases) atlas.Dispose();
        atlases.Clear(); live.Clear(); bytes = 0;
        resetPending = false;
    }
    public void EndFrame()
    {
        fonts.TrimUnused();
        if (pagesChanged || atlasRevision != fonts.AtlasRevision)
        {
            // A page can leave FontStash only when pages/systems change. No full atlas scan,
            // LINQ enumerators or per-frame resident-set allocation on a steady scene.
            atlasRevision = fonts.AtlasRevision; pagesChanged = false; bytes = 0;
            live.Clear(); live.UnionWith(fonts.AtlasTextures);
            foreach (var atlas in atlases)
                if (atlas.Texture.Id != 0 && !live.Contains(atlas)) { atlas.Dispose(); evictions++; }
                else bytes += (long)atlas.Texture.Width * atlas.Texture.Height * 4;
            atlases.RemoveAll(a => a.Texture.Id == 0);
            live.Clear();
        }
        if (rebuilding) activeWorkingSet = bytes;
        resetPending = bytes > Math.Max(BudgetBytes, activeWorkingSet);
    }
    public ITexture2DManager TextureManager => this;
    public object CreateTexture(int width, int height)
    {
        lastGlyphUse = lifetime.Now;
        var atlas = new Atlas(TextureCache.Upload(new(width, height, new byte[checked(width * height * 4)])));
        atlases.Add(atlas); pagesChanged = true; return atlas;
    }
    public System.Drawing.Point GetTextureSize(object texture) { var t = ((Atlas)texture).Texture; return new(t.Width, t.Height); }
    public unsafe void SetTextureData(object texture, DrawingRectangle bounds, byte[] data)
    {
        uploads++;
        Rlgl.DrawRenderBatchActive();
        fixed (byte* pixels = data) Raylib.UpdateTextureRec(((Atlas)texture).Texture, new(bounds.X, bounds.Y, bounds.Width, bounds.Height), pixels);
    }
    public void Draw(object texture, Vector2 position, DrawingRectangle? source, FSColor color, float rotation, Vector2 scale, float depth)
    {
        draws++; lastGlyphUse = lifetime.Now;
        var t = ((Atlas)texture).Texture;
        var r = source ?? new DrawingRectangle(0, 0, t.Width, t.Height);
        Raylib.DrawTexturePro(t, new(r.X, r.Y, r.Width, r.Height), new(position.X, position.Y, r.Width * scale.X, r.Height * scale.Y), Vector2.Zero, rotation, new(color.R, color.G, color.B, color.A));
    }

    public void Draw(TextItem item, Viewport viewport) => TextPainter.Draw(item, viewport, fonts, this, DrawImage, Fill);
    private void DrawImage(RgbaImage image, RectF rect, TextColor tint)
    {
        PixelImages.Add(image);
        Raylib.DrawTexturePro(images.Get(image), new(0, 0, image.Width, image.Height), new(rect.X, rect.Y, rect.Width, rect.Height),
            Vector2.Zero, 0, new(tint.R, tint.G, tint.B, tint.A));
    }
    private static void Fill(RectF rect, TextColor color) =>
        Raylib.DrawRectangleRec(new(rect.X, rect.Y, rect.Width, rect.Height), new(color.R, color.G, color.B, color.A));
    public void Dispose() { foreach (var atlas in atlases) atlas.Dispose(); atlases.Clear(); }
}
