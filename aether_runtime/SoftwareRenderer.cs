using System.Numerics;
using System.Runtime.InteropServices;
using FontStashSharp;
using FontStashSharp.Interfaces;
using LiveMaker.Core.Host;
using LiveMaker.Core.Imaging;
using LiveMaker.Core.Vm;
using LiveMaker.Media.Text;
using LiveMaker.Player;
using LiveMaker.Player.Presentation;

namespace AetherLiveMaker;

// All layers use premultiplied destination pixels. The final scene is opaque RGBA.
internal sealed partial class SoftwareRenderer : IFontStashRenderer, ITexture2DManager, IScreenCapture
{
    private readonly FontProvider fonts;
    private readonly Viewport viewport;
    private readonly RectF screen;
    private readonly Stack<RgbaImage> layers = [];
    private readonly RgbaImage frame;
    private RgbaImage target;
    private RgbaImage? before;
    private FlipState? lastFlip;
    private PresentationList? lastScene;
    private State draw;
    private int atlasBytes;
    private readonly record struct State(int Left, int Top, int Right, int Bottom, Matrix3x2 Transform,
        int Alpha, int Brightness, bool Additive);
    public string? KanaFallback { get; init; }
    public ScenePresenter? Presenter { get; set; }
    public RgbaImage Frame => frame;
    public ulong Sequence { get; private set; }

    public SoftwareRenderer(FontProvider fonts, int width, int height)
    {
        this.fonts = fonts;
        screen = new(0, 0, width, height);
        viewport = new(1, 0, 0, width, height);
        target = frame = Allocate(width, height);
        Clear(TextColor.Black);
    }

    private static RgbaImage Allocate(int width, int height)
    {
        if (width is < 1 or > 8192 || height is < 1 or > 8192 || (long)width * height > 16777216)
            throw new InvalidDataException($"Invalid surface size {width} x {height}.");
        return new(width, height, new byte[checked(width * height * 4)]);
    }

    private RgbaImage RentLayer() => layers.TryPop(out var layer) ? layer : Allocate(frame.Width, frame.Height);
    private void Release(RgbaImage layer) { if (layers.Count < 4) layers.Push(layer); }
    private void Clear(TextColor c) => MemoryMarshal.Cast<byte, uint>(target.Pixels.AsSpan()).Fill(
        (uint)(c.R | c.G << 8 | c.B << 16 | 255 << 24));

    public void Render(PresentationList scene, FlipState? flip, long now, RgbaImage? mask)
    {
        bool changedFlip = !ReferenceEquals(lastFlip, flip);
        if (!changedFlip && before is null && lastScene is not null && scene.Background == lastScene.Background &&
            scene.Items.SequenceEqual(lastScene.Items)) return;
        if (changedFlip)
        {
            if (before is not null) Release(before);
            before = null;
            if (flip is { Wipe: > 0 } && flip.Progress(now) < 1)
            {
                before = RentLayer();
                frame.Pixels.CopyTo(before.Pixels, 0);
            }
            lastFlip = flip;
        }
        if (atlasBytes > 32 * 1024 * 1024) { fonts.ResetAtlases(); atlasBytes = 0; }
        fonts.BeginFrame();
        Clear(scene.Background);
        DrawItems(scene);
        fonts.TrimUnused();
        if (before is not null && flip is not null)
        {
            float progress = (float)flip.Progress(now);
            if (progress < 1) Transition(before, frame, screen, (FlipEffect)flip.Wipe, progress, flip.Reverse, mask, flip.Parameter0);
            else { Release(before); before = null; }
        }
        lastScene = scene;
        Sequence++;
    }

    public RgbaImage? Capture(int width, int height, bool backSurface)
    {
        if (Presenter is null) return null;
        var scene = Presenter.Build(backSurface, updateHits: false);
        var surface = RentLayer();
        var previous = target;
        try
        {
            target = surface;
            Clear(scene.Background);
            DrawItems(scene);
            var result = Allocate(width > 0 ? width : frame.Width, height > 0 ? height : frame.Height);
            target = result;
            draw = new(0, 0, result.Width, result.Height, Matrix3x2.Identity, 255, 255, false);
            DrawImage(surface, new(0, 0, result.Width, result.Height), TextColor.White);
            return result;
        }
        finally { target = previous; Release(surface); }
    }

    private void DrawItems(PresentationList scene)
    {
        foreach (var item in scene.Items)
        {
            var clip = item.Clip ?? screen;
            int alpha = (int)Math.Clamp(item.Alpha, 0, 511);
            draw = new(Math.Max(0, (int)MathF.Ceiling(clip.X)), Math.Max(0, (int)MathF.Ceiling(clip.Y)),
                Math.Min(target.Width, (int)MathF.Floor(clip.X + clip.Width)),
                Math.Min(target.Height, (int)MathF.Floor(clip.Y + clip.Height)), item.Transform,
                alpha & 255, (int)MathF.Round(Math.Clamp(item.Brightness, 0, 1) * 255), alpha > 255);
            if (draw.Alpha == 0 || draw.Left >= draw.Right || draw.Top >= draw.Bottom) continue;
            switch (item)
            {
                case SolidItem solid: Fill(solid.Destination, solid.Color); break;
                case SpriteItem sprite:
                    Blit(sprite.Image, sprite.Destination, sprite.Source, TextColor.White, sprite.Rotation, sprite.RotationOrigin);
                    break;
                case TextItem text:
                    TextPainter.Draw(text, viewport, fonts, this, DrawImage, Fill, KanaFallback);
                    break;
                case TileRunItem run when run.Step.X > 0 && run.Step.Y > 0:
                    int count = 0;
                    for (float y = run.First.Y; y < run.End.Y && count < 100000; y += run.Step.Y)
                        for (float x = run.First.X; x < run.End.X && count < 100000; x += run.Step.X, count++)
                            DrawImage(run.Image, run.First with { X = x, Y = y }, TextColor.White);
                    break;
                case ParticleBatchItem particles:
                    foreach (var p in particles.Sprites)
                    {
                        var center = new Vector2(p.Destination.Width, p.Destination.Height) / 2;
                        Blit(p.Image, p.Destination with { X = p.Destination.X - center.X, Y = p.Destination.Y - center.Y },
                            null, TextColor.White, p.Rotation, center);
                    }
                    break;
                case CinemaTransitionItem cinema:
                    var from = Layer(cinema.From);
                    var to = Layer(cinema.To);
                    Transition(from, to, cinema.Bounds, (FlipEffect)cinema.NativeType, cinema.Progress, cinema.Reverse, cinema.Mask, cinema.Parameter0);
                    Blit(to, screen, null, TextColor.White, premultiplied: true);
                    Release(from); Release(to);
                    break;
                case WaveItem wave:
                    var layer = Layer(wave.Children);
                    for (int y = draw.Top; y < draw.Bottom; y++)
                    {
                        float dx = wave.Amplitude * MathF.Sin((y - wave.Bounds.Y) * MathF.Tau / Math.Max(1, wave.Wavelength) - wave.Phase);
                        Blit(layer, new(dx, y, frame.Width, 1), new(0, y, frame.Width, 1), TextColor.White, premultiplied: true);
                    }
                    Release(layer);
                    break;
            }
        }
    }

    private RgbaImage Layer(PresentationList children)
    {
        var (surface, state) = (target, draw);
        var layer = RentLayer();
        target = layer;
        Array.Clear(layer.Pixels);
        DrawItems(children);
        (target, draw) = (surface, state);
        return layer;
    }

    public ITexture2DManager TextureManager => this;
    public object CreateTexture(int width, int height)
    {
        var atlas = Allocate(width, height);
        atlasBytes += atlas.Pixels.Length;
        return atlas;
    }
    public System.Drawing.Point GetTextureSize(object texture)
    {
        var atlas = (RgbaImage)texture;
        return new(atlas.Width, atlas.Height);
    }
    public void SetTextureData(object texture, System.Drawing.Rectangle bounds, byte[] data)
    {
        var atlas = (RgbaImage)texture;
        for (int y = 0; y < bounds.Height; y++)
            data.AsSpan(y * bounds.Width * 4, bounds.Width * 4).CopyTo(atlas.Pixels.AsSpan(((bounds.Y + y) * atlas.Width + bounds.X) * 4));
    }
    public void Draw(object texture, Vector2 position, System.Drawing.Rectangle? source, FSColor color, float rotation, Vector2 scale, float depth)
    {
        var atlas = (RgbaImage)texture;
        var r = source ?? new(0, 0, atlas.Width, atlas.Height);
        Blit(atlas, new(position.X, position.Y, r.Width * scale.X, r.Height * scale.Y), new(r.X, r.Y, r.Width, r.Height),
            new(color.R, color.G, color.B, color.A), rotation);
    }

    private static readonly RgbaImage White = new(1, 1, [255, 255, 255, 255]);
    private void Fill(RectF rect, TextColor color) => DrawImage(White, rect, color);
    private void DrawImage(RgbaImage image, RectF rect, TextColor tint) => Blit(image, rect, null, tint);

    private void Blit(RgbaImage image, RectF dst, RectF? source, TextColor tint, float rotation = 0,
        Vector2 origin = default, bool premultiplied = false)
    {
        if (dst.Width <= 0 || dst.Height <= 0 || tint.A == 0) return;
        var src = source ?? new RectF(0, 0, image.Width, image.Height);
        var transform = Matrix3x2.CreateRotation(rotation, origin) * Matrix3x2.CreateTranslation(dst.X, dst.Y) * draw.Transform;
        if (!Matrix3x2.Invert(transform, out var inverse)) return;
        var a = transform.Translation;
        var b = Vector2.Transform(new Vector2(dst.Width, 0), transform);
        var c = Vector2.Transform(new Vector2(0, dst.Height), transform);
        var d = b + c - a;
        var lo = Vector2.Min(Vector2.Min(a, b), Vector2.Min(c, d));
        var hi = Vector2.Max(Vector2.Max(a, b), Vector2.Max(c, d));
        int left = Math.Max(draw.Left, (int)MathF.Round(lo.X)), right = Math.Min(draw.Right, (int)MathF.Round(hi.X));
        int top = Math.Max(draw.Top, (int)MathF.Round(lo.Y)), bottom = Math.Min(draw.Bottom, (int)MathF.Round(hi.Y));
        if (left >= right || top >= bottom) return;
        int gain = draw.Brightness;
        int red = tint.R * gain / 255, green = tint.G * gain / 255, blue = tint.B * gain / 255;
        int opacity = tint.A * draw.Alpha / 255;
        var output = MemoryMarshal.Cast<byte, uint>(target.Pixels.AsSpan());
        var input = MemoryMarshal.Cast<byte, uint>(image.Pixels);
        if (rotation == 0 && draw.Transform.IsIdentity && src.Width == dst.Width && src.Height == dst.Height &&
            src.X >= 0 && src.Y >= 0 && src.X + src.Width <= image.Width && src.Y + src.Height <= image.Height &&
            (int)dst.Width == dst.Width && (int)dst.Height == dst.Height)
        {
            int x0 = left - (int)MathF.Round(dst.X) + (int)src.X;
            int y0 = top - (int)MathF.Round(dst.Y) + (int)src.Y;
            int w = Math.Min(right - left, image.Width - x0);
            int h = Math.Min(bottom - top, image.Height - y0);
            if (w < 1 || h < 1) return;
            bool plain = gain == 255 && tint == TextColor.White && draw.Alpha == 255 && !draw.Additive;
            for (int y = 0; y < h; y++)
            {
                var row = input.Slice((y + y0) * image.Width + x0, w);
                var dest = output.Slice((y + top) * target.Width + left, w);
                for (int x = 0; x < w; x++)
                {
                    uint pixel = row[x];
                    if (pixel < 0x01000000) continue;
                    dest[x] = plain && pixel >= 0xff000000 ? pixel :
                        Blend(dest[x], pixel, red, green, blue, opacity, draw.Additive, premultiplied);
                }
            }
            return;
        }
        float stepX = src.Width / dst.Width, stepY = src.Height / dst.Height;
        float sx = src.X + Math.Max(0, -src.Width), sy = src.Y + Math.Max(0, -src.Height);
        for (int y = top; y < bottom; y++)
        {
            var p = Vector2.Transform(new Vector2(left + .5f, y + .5f), inverse);
            for (int x = left; x < right; x++, p.X += inverse.M11, p.Y += inverse.M12)
            {
                if (p.X < 0 || p.Y < 0 || p.X >= dst.Width || p.Y >= dst.Height) continue;
                int u = (int)MathF.Floor(sx + stepX * p.X), v = (int)MathF.Floor(sy + stepY * p.Y);
                if ((uint)u >= image.Width || (uint)v >= image.Height) continue;
                int offset = y * target.Width + x;
                output[offset] = Blend(output[offset], input[v * image.Width + u], red, green, blue, opacity, draw.Additive, premultiplied);
            }
        }
    }

    private static uint Blend(uint dst, uint src, int red, int green, int blue, int opacity, bool additive, bool premultiplied)
    {
        int a = (int)(src >> 24) * opacity / 255;
        if (a == 0) return dst;
        int keep = additive ? 255 : 255 - a;
        int weight = premultiplied ? opacity : a;
        int r = ((byte)src * red / 255 * weight + (byte)dst * keep + 127) / 255;
        int g = ((byte)(src >> 8) * green / 255 * weight + (byte)(dst >> 8) * keep + 127) / 255;
        int b = ((byte)(src >> 16) * blue / 255 * weight + (byte)(dst >> 16) * keep + 127) / 255;
        int alpha = a + (int)(dst >> 24) * (255 - a) / 255;
        return (uint)(Math.Min(255, r) | Math.Min(255, g) << 8 | Math.Min(255, b) << 16 | alpha << 24);
    }
}
