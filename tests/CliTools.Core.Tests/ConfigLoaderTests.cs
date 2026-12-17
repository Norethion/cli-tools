using CliTools.Core.Config;

namespace CliTools.Core.Tests;

public class ConfigLoaderTests
{
    [Theory]
    [InlineData("http://localhost:5098")]
    [InlineData("http://127.0.0.1:5188")]
    [InlineData("http://[::1]:5188")]
    public void AcceptsOnlyLocalAddresses(string url)
        => Assert.Equal(url, ConfigLoader.LocalUrl(url + "/"));

    [Theory]
    [InlineData("http://0.0.0.0:5098")]
    [InlineData("http://*:5098")]
    [InlineData("http://[::]:5098")]
    [InlineData("http://localhost.example.org:5098")]
    [InlineData("http://localhost:5098;http://*:5000")]
    [InlineData("http://localhost:5098/admin")]
    [InlineData("http://user@localhost:5098")]
    [InlineData("https://localhost:5098")]
    [InlineData("http://localhost:0")]
    public void RejectsNonLocalOrAmbiguousListeners(string url)
        => Assert.Throws<InvalidOperationException>(() => ConfigLoader.LocalUrl(url));
}
