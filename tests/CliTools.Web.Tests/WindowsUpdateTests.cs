using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace CliTools.Web.Tests;

public class WindowsUpdateTests
{
    private const string FileName = "CliTools-1.2.3-win-x64-Setup.exe";
    private const string Download = "https://github.com/Norethion/cli-tools/releases/download/v1.2.3/" + FileName;
    private const string Location = "https://release-assets.githubusercontent.com/asset";
    private static readonly byte[] Payload = "test"u8.ToArray();
    private static readonly Version Current = new(1, 2, 2, 0);

    [Theory]
    [InlineData(1_200_000, 1_200_000, true)]
    [InlineData(1_199_999, 1_200_000, false)]
    [InlineData(1_200_000, 1_199_999, false)]
    [InlineData(0, 3_600_000, false)]
    [InlineData(3_600_000, 0, false)]
    [InlineData(3_600_000, null, false)]
    [InlineData(3_600_000, -1, false)]
    public void AutomaticInstallRequiresTwentyIdleMinutesForBothWindowsAndDashboard(
        int dashboardMs, int? inputMs, bool expected)
    {
        const int now = 4_000_000;
        Assert.Equal(expected, WindowsUpdate.IsIdle(TimeSpan.FromMilliseconds(dashboardMs), now - inputMs, now));
    }

    [Fact]
    public void IdleCheckHandlesTickRolloverWithoutRequiringAPanelLaunch()
    {
        const int last = int.MaxValue - 600_000;
        Assert.True(WindowsUpdate.IsIdle(new LocalSession().DashboardIdle, last, unchecked(last + 1_200_000)));
    }

    private static string Release => JsonSerializer.Serialize(new
    {
        tag_name = "v1.2.3", draft = false, prerelease = false,
        assets = new[] { new { name = FileName, browser_download_url = Download, state = "uploaded",
            digest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Payload)), size = Payload.Length } }
    });

    [Theory]
    [InlineData("v1.2.3", "v1.2.3-beta")]
    [InlineData("v1.2.3", "v1.2.3.1")]
    [InlineData("false", "true")]
    [InlineData("Norethion", "other")]
    [InlineData("sha256:", "sha512:")]
    [InlineData("uploaded", "pending")]
    [InlineData("win-x64", "win-x86")]
    [InlineData("\"size\":4", "\"size\":200000000")]
    public void RejectsUnexpectedReleases(string before, string after)
    {
        using var json = JsonDocument.Parse(Release.Replace(before, after));
        Assert.Null(WindowsUpdate.Parse(json.RootElement));
    }

    [Fact]
    public async Task NeverReinstallsOrDowngrades()
    {
        using var client = new HttpClient(new Assets(Location, true));
        Assert.Null(await WindowsUpdate.CheckAsync(client, new Version(1, 2, 3, 0), default));
        Assert.Null(await WindowsUpdate.CheckAsync(client, new Version(2, 0, 0, 0), default));
    }

    [Fact]
    public async Task InvalidReleaseIsNotReportedAsUpToDate()
    {
        using var client = new HttpClient(new Assets(Location, true, "{}"));
        await Assert.ThrowsAsync<InvalidDataException>(() => WindowsUpdate.CheckAsync(client, Current, default));
    }

    [Fact]
    public async Task CheckingTheVersionDoesNotDownloadTheInstaller()
    {
        using var handler = new Assets(Location, true);
        using var client = new HttpClient(handler);
        var update = await WindowsUpdate.CheckAsync(client, Current, default);
        Assert.Equal(new Version(1, 2, 3), update?.Version);
        Assert.Equal(1, handler.Requests);
    }

    [Theory]
    [InlineData(Location, true, true)]
    [InlineData(Location, false, false)]
    [InlineData("https://release-assets.githubusercontent.com.example.com/asset", true, false)]
    [InlineData("http://release-assets.githubusercontent.com/asset", true, false)]
    [InlineData("https://release-assets.githubusercontent.com:8443/asset", true, false)]
    public async Task OnlyStagesVerifiedInstaller(string location, bool intact, bool accepted)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var handler = new Assets(location, intact);
            using var client = new HttpClient(handler);
            var update = await WindowsUpdate.CheckAsync(client, Current, default);
            Assert.NotNull(update);
            if (!accepted)
            {
                await Assert.ThrowsAsync<InvalidDataException>(() =>
                    update.DownloadAsync(client, root.FullName, default));
                Assert.Empty(root.GetFiles());
                return;
            }
            var progress = new DownloadProgress();
            await update.DownloadAsync(client, root.FullName, default, progress);
            Assert.Equal([50, 100], progress.Values);
            await update.DownloadAsync(client, root.FullName, default);
            Assert.Equal(3, handler.Requests);
            var path = Assert.Single(root.GetFiles()).FullName;
            Assert.Equal(Payload, File.ReadAllBytes(path));
            File.WriteAllText(path, "tampered");
            Assert.Throws<InvalidDataException>(() => update.Install(root.FullName, false));
        }
        finally
        {
            root.Delete(true);
        }
    }

    private sealed class DownloadProgress : IProgress<int>
    {
        public List<int> Values { get; } = [];
        public void Report(int value) => Values.Add(value);
    }

    private sealed class SplitDownload(byte[] data) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(2, buffer.Length)], cancellationToken);
    }

    private sealed class Assets(string location, bool intact, string? release = null) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("Cookie"));
            return Task.FromResult(request.RequestUri!.AbsoluteUri switch
            {
                "https://api.github.com/repos/Norethion/cli-tools/releases/latest" => new HttpResponseMessage
                    { Content = new StringContent(release ?? Release) },
                Download => new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri(location) } },
                Location => new HttpResponseMessage
                    { Content = new StreamContent(new SplitDownload(intact ? Payload : "fail"u8.ToArray())) },
                _ => throw new InvalidOperationException()
            });
        }
    }
}
