using System.Text.RegularExpressions;

namespace CliTools.Core.Util;

public static partial class PathUtil
{
    [GeneratedRegex(@"^[A-Za-z0-9._\-]+\z")]
    private static partial Regex SafeNameRegex();

    [GeneratedRegex(@"^[A-Fa-f0-9]{8}-[A-Fa-f0-9]{4}-[A-Fa-f0-9]{4}-[A-Fa-f0-9]{4}-[A-Fa-f0-9]{12}\z")]
    private static partial Regex UuidRegex();

    [GeneratedRegex(@"[^A-Za-z0-9]")]
    private static partial Regex NonAlphanumericRegex();

    public static bool IsSafeName(string? name)
        => !string.IsNullOrEmpty(name) && !name.EndsWith('.') && SafeNameRegex().IsMatch(name);

    public static bool IsUuid(string? value)
        => !string.IsNullOrEmpty(value) && UuidRegex().IsMatch(value);

    /// <summary>Codex yollari veritabaninda ve ledger'da \\?\ uzun-yol onekiyle duruyor.</summary>
    public static string StripExtended(string? path)
    {
        if (string.IsNullOrEmpty(path)) return string.Empty;
        return path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
    }

    public static string ExtendedPath(string path)
        => path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path : @"\\?\" + path;

    /// <summary>
    /// Claude Code'un ~/.claude/projects/ klasor adi semasi: alfanumerik olmayan
    /// her karakter "-". Codex tarafinda da ayni sema kullaniliyor ki iki sekme
    /// isi ayni sekilde gruplasin.
    /// </summary>
    public static string EncodeCwd(string? cwd)
        => NonAlphanumericRegex().Replace(StripExtended(cwd), "-");

    /// <summary>child gercekten parent'in altinda mi (symlink/.. sonrasi).</summary>
    public static bool IsUnder(string child, string parent)
    {
        var c = Path.GetFullPath(child).TrimEnd(Path.DirectorySeparatorChar);
        var p = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar);
        if (c.Equals(p, StringComparison.OrdinalIgnoreCase)) return true;
        return c.StartsWith(p + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    public static long DirectorySize(string path, out int fileCount)
    {
        fileCount = 0;
        if (!Directory.Exists(path)) return 0;
        long total = 0;
        var count = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                try
                {
                    total += new FileInfo(file).Length;
                    count++;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        fileCount = count;
        return total;
    }
}
