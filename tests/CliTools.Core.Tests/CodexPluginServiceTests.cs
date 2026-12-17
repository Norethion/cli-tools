using CliTools.Core.Config;
using CliTools.Core.Maintenance;

namespace CliTools.Core.Tests;

public class CodexPluginServiceTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("clitools-codexplugin").FullName;
    private readonly AppConfig _config;

    public CodexPluginServiceTests()
    {
        _config = new AppConfig
        {
            ListenUrl = "http://localhost:0",
            UserProfile = _root,
            ClaudeHome = Path.Combine(_root, ".claude"),
            CodexHome = Path.Combine(_root, ".codex"),
            CodexCliPath = "codex.cmd",
            SyncStatePath = Path.Combine(_root, "sync.json"),
            ConfigDir = _root,
            DataDir = _root,
        };
        Directory.CreateDirectory(_config.CodexHome);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private CodexPluginService Write(string toml, string newline = "\n")
    {
        File.WriteAllText(_config.CodexConfigPath, toml.ReplaceLineEndings(newline));
        return new CodexPluginService(_config);
    }

    private string Read() => File.ReadAllText(_config.CodexConfigPath);

    private const string Sample = """
        model = "gpt-5.6-sol"
        service_tier = "priority"

        [mcp_servers.node_repl]
        command = 'node_repl.exe'
        startup_timeout_sec = 120

        [mcp_servers.node_repl.env]
        CODEX_HOME = 'C:\Users\x\.codex'

        [plugins."outlook-calendar@openai-curated"]
        enabled = true

        [plugins."visualize@openai-bundled"]
        enabled = false

        [windows]
        sandbox = "elevated"

        """;

    [Fact]
    public void List_ReadsOnlyPluginSections()
    {
        var list = Write(Sample).List();

        Assert.Equal(2, list.Count);
        Assert.Equal(
            ["visualize@openai-bundled", "outlook-calendar@openai-curated"],
            list.Select(p => p.Key));
    }

    [Fact]
    public void List_SplitsKeyIntoNameAndMarketplace()
    {
        var plugin = Write(Sample).List().Single(p => p.Name == "visualize");

        Assert.Equal("openai-bundled", plugin.Marketplace);
        Assert.False(plugin.Enabled);
    }

    [Fact]
    public void List_TreatsSectionWithoutEnabledAsOn()
    {
        var list = Write("""
            [plugins."bare@market"]

            """).List();

        Assert.True(Assert.Single(list).Enabled);
    }

    [Fact]
    public void List_IgnoresEnabledBelongingToAnotherTable()
    {
        // MCP sunucusunun kendi enabled satiri plugin sanilmamali.
        var list = Write("""
            [mcp_servers.demo]
            enabled = true

            """).List();

        Assert.Empty(list);
    }

    [Fact]
    public void Toggle_ChangesOnlyTheTargetLine()
    {
        var service = Write(Sample);
        var before = Read();

        service.Toggle("outlook-calendar@openai-curated", false);

        var after = Read();
        var changed = before.Split('\n')
            .Zip(after.Split('\n'), (a, b) => (a, b))
            .Where(pair => pair.a != pair.b)
            .ToList();

        var (oldLine, newLine) = Assert.Single(changed);
        Assert.Equal("enabled = true", oldLine.Trim());
        Assert.Equal("enabled = false", newLine.Trim());
    }

    [Fact]
    public void Toggle_LeavesEveryOtherSettingByteForByte()
    {
        var service = Write(Sample);

        service.Toggle("visualize@openai-bundled", true);

        var after = Read();
        Assert.Contains("[mcp_servers.node_repl.env]", after, StringComparison.Ordinal);
        Assert.Contains(@"CODEX_HOME = 'C:\Users\x\.codex'", after, StringComparison.Ordinal);
        Assert.Contains("sandbox = \"elevated\"", after, StringComparison.Ordinal);
        Assert.Contains("[plugins.\"visualize@openai-bundled\"]\nenabled = true", after, StringComparison.Ordinal);
    }

    [Fact]
    public void Toggle_KeepsCrlfLineEndings()
    {
        var service = Write(Sample, "\r\n");

        service.Toggle("visualize@openai-bundled", true);

        var after = Read();
        Assert.Contains("\r\n", after, StringComparison.Ordinal);
        // CRLF'leri cikarinca yalniz kalan hicbir LF olmamali.
        Assert.DoesNotContain("\n", after.Replace("\r\n", ""), StringComparison.Ordinal);
    }

    [Fact]
    public void Toggle_AddsEnabledWhenSectionHasNone()
    {
        var service = Write("""
            [plugins."bare@market"]

            [windows]
            sandbox = "elevated"

            """);

        service.Toggle("bare@market", false);

        Assert.Contains("[plugins.\"bare@market\"]\nenabled = false", Read(), StringComparison.Ordinal);
        Assert.False(Assert.Single(service.List()).Enabled);
    }

    [Fact]
    public void Toggle_WritesBackupFirst()
    {
        var service = Write(Sample);
        var original = Read();

        service.Toggle("outlook-calendar@openai-curated", false);

        Assert.Equal(original, File.ReadAllText(_config.CodexConfigPath + ".bak"));
    }

    [Theory]
    [InlineData("../../etc/passwd")]
    [InlineData("a b")]
    [InlineData("")]
    public void Toggle_RejectsKeysWithCharactersAPluginKeyCannotHave(string key)
        => Assert.Throws<UnauthorizedAccessException>(() => Write(Sample).Toggle(key, false));

    [Fact]
    public void Toggle_RefusesSectionsOutsideThePluginsTable()
    {
        // "windows" gecerli bir anahtar SEKLI ama [plugins.*] altinda degil;
        // ayni dosyadaki [windows] bolumune dokunamamali.
        var service = Write(Sample);

        Assert.Throws<FileNotFoundException>(() => service.Toggle("windows", false));
        Assert.Contains("sandbox = \"elevated\"", Read(), StringComparison.Ordinal);
    }

    [Fact]
    public void Toggle_WorksForASectionWrittenWithoutAMarketplace()
    {
        // Elle duzenlenmis config'de [plugins.ad] biciminde olabiliyor; once
        // desen "@" zorunlu tuttugu icin listede gorunup butonu hata veriyordu.
        var service = Write("""
            [plugins.yerel]
            enabled = true

            """);

        service.Toggle("yerel", false);

        Assert.False(Assert.Single(service.List()).Enabled);
    }

    [Fact]
    public void Toggle_RefusesPluginThatIsNotInstalled()
    {
        var service = Write(Sample);

        Assert.Throws<FileNotFoundException>(() => service.Toggle("nope@market", true));
    }

    [Fact]
    public void List_IsEmptyWithoutConfigFile()
    {
        var service = new CodexPluginService(_config);

        Assert.False(service.IsAvailable);
        Assert.Empty(service.List());
    }
}
