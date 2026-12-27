using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace LiveMaker.Core.Text;

/// <summary>Explicit per-game encoding and BOM/declaration-aware resource readers.</summary>
public sealed class LmEncoding
{
    static LmEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Cp932 = Encoding.GetEncoding(932, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    public LmEncoding(int codePage = 932) : this(Encoding.GetEncoding(codePage)) { }

    public LmEncoding(string name) : this(ResolveEncoding(name)) { }

    public LmEncoding(Encoding encoding)
    {
        ArgumentNullException.ThrowIfNull(encoding);
        GameEncoding = Encoding.GetEncoding(encoding.CodePage,
            EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    public static Encoding Cp932 { get; }

    public Encoding GameEncoding { get; }

    public string Decode(ReadOnlySpan<byte> bytes) => GameEncoding.GetString(bytes);

    public byte[] Encode(string text) => GameEncoding.GetBytes(text);

    /// <summary>Reads TXT/TSV: a BOM overrides the game encoding; no heuristic detection is used.</summary>
    public string ReadText(Stream stream, bool leaveOpen = false)
    {
        using var reader = new StreamReader(stream, GameEncoding, detectEncodingFromByteOrderMarks: true,
            bufferSize: 4096, leaveOpen: leaveOpen);
        return reader.ReadToEnd();
    }

    public string DecodeText(ReadOnlySpan<byte> bytes)
    {
        using var stream = new MemoryStream(bytes.ToArray(), writable: false);
        try { return ReadText(stream); }
        catch (DecoderFallbackException) when (GameEncoding.CodePage == 932)
        {
            return DecodeLegacy(bytes, GameEncoding);
        }
    }

    internal static string DecodeLegacy(ReadOnlySpan<byte> bytes, Encoding encoding)
    {
        try { return encoding.GetString(bytes); }
        catch (DecoderFallbackException) when (encoding.CodePage == 932)
        {
            // .NET stores some valid CP932 duplicate mappings (e.g. 8790 -> U+2252)
            // in its decoder best-fit table. ExceptionFallback excludes that table.
            // Consult it only for individual rejected characters, never accepting
            // its replacement character for undefined or truncated byte sequences.
            var legacy = Encoding.GetEncoding(encoding.CodePage);
            var replacement = legacy.GetString([0x81]);
            var result = new StringBuilder(bytes.Length);
            for (var offset = 0; offset < bytes.Length;)
            {
                var lead = bytes[offset];
                var width = lead is >= 0x81 and <= 0x9f or >= 0xe0 and <= 0xfc ? 2 : 1;
                var character = bytes.Slice(offset, Math.Min(width, bytes.Length - offset));
                try { result.Append(encoding.GetString(character)); }
                catch (DecoderFallbackException)
                {
                    var mapped = legacy.GetString(character);
                    if (mapped.Length != 1 || mapped[0] is '?' or '\ufffd' || mapped.Equals(replacement, StringComparison.Ordinal)) throw;
                    result.Append(mapped);
                }
                offset += character.Length;
            }
            return result.ToString();
        }
    }

    public string ReadTextFile(string path) => DecodeText(File.ReadAllBytes(path));

    /// <summary>XML uses its own encoding declaration (or the XML UTF-8 default).</summary>
    public static XDocument ReadXml(Stream stream, bool leaveOpen = false)
    {
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            CloseInput = !leaveOpen,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
        });
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo);
    }

    public static XDocument DecodeXml(ReadOnlySpan<byte> bytes)
    {
        using var stream = new MemoryStream(bytes.ToArray(), writable: false);
        return ReadXml(stream);
    }

    private static Encoding ResolveEncoding(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var digits = name.StartsWith("cp", StringComparison.OrdinalIgnoreCase) ? name.AsSpan(2) : name.AsSpan();
        return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var codePage)
            ? Encoding.GetEncoding(codePage) : Encoding.GetEncoding(name);
    }
}
