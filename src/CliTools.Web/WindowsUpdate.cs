using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using CliTools.Core.Util;

namespace CliTools.Web;

internal sealed record WindowsUpdate(Version Version, string Digest, long Size)
{
    internal const int IdleMinutes = 20;
    private const string Repo = "Norethion/cli-tools";
    private const string Latest = $"https://api.github.com/repos/{Repo}/releases/latest";
    private string FileName => $"CliTools-{Version}-win-x64-Setup.exe";
    private string Url => $"https://github.com/{Repo}/releases/download/v{Version}/{FileName}";

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public int Tick;
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo input);

    internal static bool CanInstallAutomatically(TimeSpan dashboardIdle)
    {
        var input = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        return IsIdle(dashboardIdle, GetLastInputInfo(ref input) ? input.Tick : null, Environment.TickCount);
    }

    // Both Windows timestamps wrap at 32 bits. A negative interval is ambiguous, so defer installation.
    internal static bool IsIdle(TimeSpan dashboardIdle, int? lastInputTick, int now) =>
        dashboardIdle >= TimeSpan.FromMinutes(IdleMinutes) &&
        lastInputTick is int last && unchecked(now - last) >= IdleMinutes * 60_000;

    internal static WindowsUpdate? Parse(JsonElement release)
    {
        if (release.ValueKind != JsonValueKind.Object ||
            !release.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False ||
            !release.TryGetProperty("prerelease", out var preview) || preview.ValueKind != JsonValueKind.False ||
            release.GetString("tag_name") is not { Length: > 1 } tag ||
            !Version.TryParse(tag[1..], out var version) || version.Build < 0 || version.Revision >= 0 ||
            tag != $"v{version}" ||
            !release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            return null;

        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object || asset.GetString("state") != "uploaded" ||
                asset.GetString("digest") is not { Length: 71 } digest ||
                !digest.StartsWith("sha256:", StringComparison.Ordinal) || !digest[7..].All(Uri.IsHexDigit) ||
                !asset.TryGetProperty("size", out var size) || size.ValueKind != JsonValueKind.Number ||
                !size.TryGetInt64(out var bytes) || bytes is <= 0 or > 150 * 1024 * 1024)
                continue;
            var update = new WindowsUpdate(version, digest[7..], bytes);
            if (asset.GetString("name") == update.FileName && asset.GetString("browser_download_url") == update.Url)
                return update;
        }
        return null;
    }

    internal static async Task<WindowsUpdate?> CheckAsync(HttpClient client, Version current,
        CancellationToken cancellationToken)
    {
        using var release = JsonDocument.Parse(await client.GetByteArrayAsync(Latest, cancellationToken));
        var update = Parse(release.RootElement) ?? throw new InvalidDataException();
        return update.Version > current ? update : null;
    }

    internal async Task DownloadAsync(HttpClient client, string directory, CancellationToken cancellationToken,
        IProgress<int>? progress = null)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "CliTools-Setup.exe");
        if (File.Exists(path))
        {
            using var previous = File.OpenRead(path);
            if (Verified(previous)) return;
        }
        using var start = await client.GetAsync(Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        if (start.StatusCode != HttpStatusCode.Found ||
            start.Headers.Location is not { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true,
                Host: "release-assets.githubusercontent.com", UserInfo.Length: 0 } location)
            throw new InvalidDataException();

        using var response = await client.GetAsync(location, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength != Size)
            throw new InvalidDataException();

        var temp = path + ".partial";
        File.Delete(temp);
        try
        {
            await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                             81920, useAsync: true))
            {
                var buffer = new byte[81920];
                var percent = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    if (output.Position + read > Size) throw new InvalidDataException();
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    var current = (int)(output.Position * 100 / Size);
                    if (current > percent) progress?.Report(current);
                    percent = current;
                }
            }
            using (var file = File.OpenRead(temp))
                if (!Verified(file)) throw new InvalidDataException();
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private bool Verified(Stream file) => file.Length == Size &&
        Convert.ToHexString(SHA256.HashData(file)).Equals(Digest, StringComparison.OrdinalIgnoreCase);

    internal void Install(string directory, bool restartInTray)
    {
        var path = Path.Combine(directory, "CliTools-Setup.exe");
        // Verify again after staging and keep the installer locked against writes through launch.
        using var file = File.OpenRead(path);
        if (!Verified(file)) throw new InvalidDataException();
        var options = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOCLOSEAPPLICATIONS /NORESTARTAPPLICATIONS";
        if (restartInTray) options += " /RESTARTINTRAY=1";
        Process.Start(new ProcessStartInfo(path, options) { UseShellExecute = false, WorkingDirectory = directory })?.Dispose();
    }
}
