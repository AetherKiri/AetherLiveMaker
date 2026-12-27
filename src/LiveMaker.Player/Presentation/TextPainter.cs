using System.Numerics;
using FontStashSharp;
using FontStashSharp.Interfaces;
using LiveMaker.Core.Imaging;
using LiveMaker.Media.Text;

namespace LiveMaker.Player.Presentation;

internal static class TextPainter
{
    internal static void Draw(TextItem item, Viewport viewport, FontProvider fonts, IFontStashRenderer renderer,
        Action<RgbaImage, RectF, TextColor> drawImage, Action<RectF, TextColor> fill, string? kanaFallback = null)
    {
        if (Math.Abs(item.Layout.OutputScale - viewport.Scale) > .001f)
            throw new InvalidOperationException("Re-layout text at the current output scale before rendering.");
        var elements = item.Layout.Elements;
        bool Kana(int i) => (uint)i < elements.Count && elements[i].Text is [>= '\u3041' and <= '\u30ff'];
        for (int i = 0; i < elements.Count; i++)
        {
            var e = elements[i];
            float opacity = item.Opacities is { } opacities && e.RevealIndex < opacities.Count ? opacities[e.RevealIndex] : TextLayoutResult.RevealOpacity(e.RevealIndex, item.RevealProgress);
            if (opacity <= 0) continue;
            Vector2 position = viewport.ToOutput(item.Position + e.Position);
            if (e.Fragment is InlineImage inline)
            {
                RgbaImage image = inline.Image;
                if (inline.Link is not null && inline.Link == item.PressedLink) image = inline.DownImage ?? image;
                else if (inline.Link is not null && inline.Link == item.HoverLink) image = inline.HoverImage ?? image;
                drawImage(image, new(position.X, position.Y, e.Size.X * viewport.Scale, e.Size.Y * viewport.Scale), new(255, 255, 255, (byte)(255 * opacity)));
                continue;
            }
            var style = e.Style!;
            // Some wildcard translation faces repurpose hiragana for Han
            // characters. Preserve Japanese kana runs in untranslated controls
            // without changing script strings, message glyphs or hit geometry.
            if (kanaFallback is not null && !item.FromMessage && Kana(i) && (Kana(i - 1) || Kana(i + 1)))
                style = style with { FontFamily = kanaFallback };
            if (e.Fragment.Link is { Length: > 0 } link)
            {
                var overrideColor = link == item.HoverLink ? item.HoverLinkColor ?? item.LinkColor : item.LinkColor;
                if (overrideColor is { } linkColor) style = style with { Color = linkColor };
            }
            if (fonts.TryPixelGlyphs(e.Text, style, out var pixel, out var glyphs))
            {
                if (style.UserScale != 1) style = style with { OutlineWidth = style.OutlineWidth / style.UserScale, ShadowOffset = style.ShadowOffset / style.UserScale };
                if (style.FixedPitch.HasValue) position += new Vector2(style.OutlineWidth * viewport.Scale);
                foreach (var glyph in glyphs)
                {
                    if (glyph.Image is { } image)
                    {
                        var glyphPosition = position + new Vector2(glyph.BearingX, pixel.Ascent - glyph.BearingY) * viewport.Scale;
                        void DrawPixel(Vector2 offset, TextColor tint) => drawImage(image,
                            new(glyphPosition.X + offset.X, glyphPosition.Y + offset.Y, image.Width * viewport.Scale, image.Height * viewport.Scale),
                            new(tint.R, tint.G, tint.B, (byte)(tint.A * opacity)));
                        if (style.ShadowOffset != Vector2.Zero) DrawPixel(style.ShadowOffset * viewport.Scale, style.ShadowColor);
                        int outline = Math.Clamp((int)MathF.Ceiling(style.OutlineWidth * viewport.Scale), 0, 32);
                        for (int y = -outline; y <= outline; y++)
                            for (int x = -outline; x <= outline; x++)
                                if ((x != 0 || y != 0) && x * x + y * y <= outline * outline) DrawPixel(new(x, y), style.OutlineColor);
                        DrawPixel(Vector2.Zero, style.Color);
                    }
                    position.X += glyph.Advance * viewport.Scale;
                }
                position = viewport.ToOutput(item.Position + e.Position);
            }
            else
            {
                var font = fonts.DrawingFont(e.Text, style, viewport.Scale, out var offset);
                var origin = position + offset;
                if (style.ShadowOffset != Vector2.Zero)
                    font.DrawText(renderer, e.Text, origin + style.ShadowOffset * viewport.Scale, Tint(style.ShadowColor, opacity));
                if (style.OutlineWidth > 0)
                    font.DrawText(renderer, e.Text, origin, Tint(style.OutlineColor, opacity), effect: FontSystemEffect.Stroked, effectAmount: Math.Max(1, (int)MathF.Round(style.OutlineWidth * viewport.Scale)));
                font.DrawText(renderer, e.Text, origin, Tint(style.Color, opacity));
            }
            var color = new TextColor(style.Color.R, style.Color.G, style.Color.B, (byte)(style.Color.A * opacity));
            if (style.Underline) fill(new(position.X, position.Y + e.Size.Y * viewport.Scale * .9f, e.Size.X * viewport.Scale, Math.Max(1, viewport.Scale)), color);
            if (style.Strikeout) fill(new(position.X, position.Y + e.Size.Y * viewport.Scale * .5f, e.Size.X * viewport.Scale, Math.Max(1, viewport.Scale)), color);
        }
    }
    private static FSColor Tint(TextColor color, float opacity) => new(color.R, color.G, color.B, (byte)(color.A * opacity));
}
