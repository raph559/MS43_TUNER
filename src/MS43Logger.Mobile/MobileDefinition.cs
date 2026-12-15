using System.Security.Cryptography;
using MS43Logger.Core.Tuning;

namespace MS43Logger.Mobile;

/// <summary>
/// The XDF the app edits with: the user's own copy of the MS43X001 definition, imported once and checked against the
/// one release the catalogue is built on, so a map is never read through another file's addresses.
/// </summary>
public static class MobileDefinition
{
    public const string FileName = "Siemens_MS43_MS43X001_512K_v1.0.0.xdf";
    private const int Size = 3631992;
    private const string Digest = "D4311E9DFF6258887370880DB8FFEBC517FB0F24614D32CD940AB35ED12E302E";
    private const string BundledName = "MS43X001.xdf";

    /// <summary>The file's bytes when they are that release, else <see cref="InvalidDataException"/> with what to choose.</summary>
    public static byte[] ReadVerified(Stream source)
    {
        var bytes = new byte[Size];
        if (source.ReadAtLeast(bytes, Size, throwOnEndOfStream: false) != Size ||
            source.ReadByte() != -1 || Convert.ToHexString(SHA256.HashData(bytes)) != Digest)
            throw new InvalidDataException($"Choose the original {FileName}.");
        return bytes;
    }

    /// <summary>The copy built into the app, when the build had one beside it; null for a build without (the public one).</summary>
    public static byte[]? Bundled()
    {
        using var stream = typeof(MobileDefinition).Assembly.GetManifestResourceStream(BundledName);
        return stream is null ? null : ReadVerified(stream);
    }

    public static XdfDefinition Load(string path)
    {
        using var source = File.OpenRead(path);
        using var verified = new MemoryStream(ReadVerified(source));
        return XdfDefinition.Load(verified, FileName);
    }
}
