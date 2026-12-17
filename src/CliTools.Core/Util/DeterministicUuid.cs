using System.Security.Cryptography;
using System.Text;

namespace CliTools.Core.Util;

/// <summary>Derives deterministic IDs from the source ID so repeated sync runs target the same session.</summary>
public static class DeterministicUuid
{
    /// <summary>Codex uses UUIDv7 thread IDs with a timestamp in the first 48 bits.</summary>
    public static string V7(long unixMilliseconds, string seed)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
        var bytes = new byte[16];
        bytes[0] = (byte)(unixMilliseconds >> 40);
        bytes[1] = (byte)(unixMilliseconds >> 32);
        bytes[2] = (byte)(unixMilliseconds >> 24);
        bytes[3] = (byte)(unixMilliseconds >> 16);
        bytes[4] = (byte)(unixMilliseconds >> 8);
        bytes[5] = (byte)unixMilliseconds;
        Array.Copy(hash, 0, bytes, 6, 10);
        bytes[6] = (byte)((bytes[6] & 0x0f) | 0x70);
        bytes[8] = (byte)((bytes[8] & 0x3f) | 0x80);
        return Format(bytes);
    }

    /// <summary>Claude Code session files use UUIDv4.</summary>
    public static string V4(string seed)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
        var bytes = new byte[16];
        Array.Copy(hash, bytes, 16);
        bytes[6] = (byte)((bytes[6] & 0x0f) | 0x40);
        bytes[8] = (byte)((bytes[8] & 0x3f) | 0x80);
        return Format(bytes);
    }

    private static string Format(byte[] bytes)
    {
        var hex = Convert.ToHexString(bytes).ToLowerInvariant();
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..]}";
    }
}
