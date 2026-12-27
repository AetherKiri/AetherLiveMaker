using System.Text;

namespace LiveMaker.Core.Formats.Lsb;

/// <summary>A decoded string that retains its original, possibly non-canonical byte spelling.</summary>
public sealed class LsbString
{
    private readonly byte[]? originalBytes;
    private readonly string? originalText;

    private LsbString(string text, Encoding encoding, byte[]? bytes)
    {
        Text = text;
        Encoding = encoding;
        originalBytes = bytes;
        originalText = bytes is null ? null : text;
    }

    public string Text { get; set; }
    public Encoding Encoding { get; }
    public bool HasOriginalBytes => originalBytes is not null;
    public bool IsUnmodified => originalBytes is not null && string.Equals(Text, originalText, StringComparison.Ordinal);
    public ReadOnlyMemory<byte> OriginalBytes => originalBytes ?? ReadOnlyMemory<byte>.Empty;

    public static LsbString FromBytes(ReadOnlySpan<byte> bytes, Encoding encoding) =>
        new(Core.Text.LmEncoding.DecodeLegacy(bytes, encoding), encoding, bytes.ToArray());

    public static LsbString FromText(string text, Encoding encoding) => new(text, encoding, null);

    internal static LsbString FromSaveBytes(ReadOnlySpan<byte> bytes, Encoding encoding) =>
        new(Core.Text.NativeStringBytes.Decode(bytes, encoding), encoding, bytes.ToArray());

    internal static LsbString FromSaveText(string text, Encoding encoding) =>
        new(text, encoding, Core.Text.NativeStringBytes.Original(text, encoding));

    /// <summary>Encoding is explicit; no per-string encoding detection is performed.</summary>
    public byte[] GetBytes() => IsUnmodified ? (byte[])originalBytes!.Clone() : Encoding.GetBytes(Text);

    internal byte[] GetBytes(BinaryWriter writer) => writer is LsbBinaryWriter { Unicode: true }
        ? LsbExtendedFormat.Utf8.GetBytes(Text) : writer is LsbBinaryWriter { LegacyEncoding: { } target } && target.CodePage != Encoding.CodePage
            ? target.GetBytes(Text) : GetBytes();

    internal void Write(BinaryWriter writer)
    {
        var bytes = GetBytes(writer);
        writer.Write((uint)bytes.Length);
        writer.Write(bytes);
    }

    public override string ToString() => Text;
}
