using System.Security.Cryptography;
using MS43Logger.Core.Tuning;

namespace MS43Logger.Mobile;

public static class MobileDefinition
{
    public const string FileName = "Siemens_MS43_MS43X001_512K_v1.0.0.xdf";
    private const int Size = 3631992;
    private const string Digest = "D4311E9DFF6258887370880DB8FFEBC517FB0F24614D32CD940AB35ED12E302E";

    public static byte[] ReadVerified(Stream source)
    {
        var bytes = new byte[Size];
        if (source.ReadAtLeast(bytes, Size, throwOnEndOfStream: false) != Size ||
            source.ReadByte() != -1 || Convert.ToHexString(SHA256.HashData(bytes)) != Digest)
            throw new InvalidDataException($"Choose the original {FileName}.");
        return bytes;
    }

    public static XdfDefinition Load(string path)
    {
        using var source = File.OpenRead(path);
        using var verified = new MemoryStream(ReadVerified(source));
        return XdfDefinition.Load(verified, FileName);
    }
}
