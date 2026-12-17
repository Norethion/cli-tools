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
        Assert.Null(WindowsUpdate.Select(json.RootElement, Current));
    }

    [Fact]
    public void NeverReinstallsOrDowngrades()
    {
        using var json = JsonDocument.Parse(Release);
        Assert.Null(WindowsUpdate.Select(json.RootElement, new Version(1, 2, 3, 0)));
        Assert.Null(WindowsUpdate.Select(json.RootElement, new Version(2, 0, 0, 0)));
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
            using var client = new HttpClient(new Assets(location, intact));
            var update = await WindowsUpdate.DownloadAsync(client, Current, root.FullName, default);
            Assert.Equal(accepted, update is not null);
            Assert.Equal(accepted ? 1 : 0, root.GetFiles().Length);
            if (update is not null)
            {
                var path = Assert.Single(root.GetFiles()).FullName;
                Assert.Equal(Payload, File.ReadAllBytes(path));
                File.WriteAllText(path, "tampered");
                Assert.Throws<InvalidDataException>(() => update.Install(root.FullName, false));
            }
        }
        finally
        {
            root.Delete(true);
        }
    }

    private sealed class Assets(string location, bool intact) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("Cookie"));
            return Task.FromResult(request.RequestUri!.AbsoluteUri switch
            {
                "https://api.github.com/repos/Norethion/cli-tools/releases/latest" => new HttpResponseMessage
                    { Content = new StringContent(Release) },
                Download => new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri(location) } },
                Location => new HttpResponseMessage { Content = new ByteArrayContent(intact ? Payload : "fail"u8.ToArray()) },
                _ => throw new InvalidOperationException()
            });
        }
    }
}
