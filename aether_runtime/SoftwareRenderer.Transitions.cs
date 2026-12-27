using LiveMaker.Core.Imaging;
using LiveMaker.Player.Presentation;

namespace AetherLiveMaker;

internal sealed partial class SoftwareRenderer
{
    // Mix in-place over the incoming image. Special wipes without a software
    // equivalent use a crossfade of the same duration.
    private static void Transition(RgbaImage from, RgbaImage to, RectF bounds, FlipEffect effect,
        float progress, bool reverse, RgbaImage? mask, int parameter)
    {
        if (progress >= 1 || effect == FlipEffect.None) return;
        int left = Math.Max(0, (int)bounds.X), top = Math.Max(0, (int)bounds.Y);
        int right = Math.Min(to.Width, (int)(bounds.X + bounds.Width)), bottom = Math.Min(to.Height, (int)(bounds.Y + bounds.Height));
        int amount = Math.Clamp((int)(progress * 256), 0, 256);
        int step = parameter > 0 ? parameter : 16;
        for (int y = top; y < bottom; y++)
        {
            for (int x = left; x < right; x++)
            {
                int i = (y * to.Width + x) * 4;
                int t = amount;
                if (effect is FlipEffect.MaskFade or FlipEffect.MaskWhite or FlipEffect.MaskBlack && mask is not null)
                {
                    int k = (((y - top) % mask.Height) * mask.Width + (x - left) % mask.Width) * 4;
                    int grey = (mask.Pixels[k] * 77 + mask.Pixels[k + 1] * 150 + mask.Pixels[k + 2] * 29) >> 8;
                    t = Math.Clamp(6 * t - 5 * (reverse ? grey : 255 - grey), 0, 256);
                }
                if (effect is FlipEffect.White or FlipEffect.Black or FlipEffect.MaskWhite or FlipEffect.MaskBlack or FlipEffect.BlurWhite or FlipEffect.BlurBlack)
                {
                    int shift = Math.Min(t, 256 - t) * (effect is FlipEffect.White or FlipEffect.MaskWhite or FlipEffect.BlurWhite ? 2 : -2);
                    var source = t < 128 ? from : to;
                    for (int c = 0; c < 3; c++) to.Pixels[i + c] = (byte)Math.Clamp(source.Pixels[i + c] + shift, 0, 255);
                    to.Pixels[i + 3] = source.Pixels[i + 3];
                    continue;
                }
                if (effect is FlipEffect.BlindH or FlipEffect.BlindV or FlipEffect.CurtainH or FlipEffect.CurtainV)
                {
                    int pos = effect is FlipEffect.BlindH or FlipEffect.CurtainH ? x - left : y - top;
                    t = (reverse ? step - 1 - pos % step : pos % step) < progress * step ? 256 : 0;
                }
                if (t >= 256) continue;
                for (int c = 0; c < 4; c++)
                {
                    int a = effect == FlipEffect.Flash ? 255 : from.Pixels[i + c];
                    to.Pixels[i + c] = (byte)((a * (256 - t) + to.Pixels[i + c] * t + 128) >> 8);
                }
            }
        }
    }
}
