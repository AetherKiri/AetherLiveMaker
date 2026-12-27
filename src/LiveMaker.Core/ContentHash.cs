using System.Security.Cryptography;

namespace LiveMaker.Core;

/// <summary>Content fingerprints shared by archive overrides, saves and media caches.</summary>
public static class ContentHash
{
    internal delegate byte[] HashFunction(ReadOnlySpan<byte> bytes);
    internal static HashFunction? Override { get; set; }

    public static byte[] Sha256(ReadOnlySpan<byte> bytes) =>
        Override is { } hash ? hash(bytes) : SHA256.HashData(bytes);
}
