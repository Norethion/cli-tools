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

    /// <summary>Codex stores Windows paths with the extended-length prefix in its database and ledger.</summary>
    public static string StripExtended(string? path)
    {
        if (string.IsNullOrEmpty(path)) return string.Empty;
        return path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
    }

    public static string ExtendedPath(string path)
        => path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path : @"\\?\" + path;

    /// <summary>
    /// Matches the Claude Code folder convention under ~/.claude/projects/ by replacing each nonalphanumeric
    /// character with a hyphen. Use the same key to group Codex projects.
    /// </summary>
    public static string EncodeCwd(string? cwd)
        => NonAlphanumericRegex().Replace(StripExtended(cwd), "-");

    /// <summary>Checks whether the resolved child path stays under the parent.</summary>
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
