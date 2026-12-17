using CliTools.Core.Util;

namespace CliTools.Core.Tests;

public class DeterministicUuidTests
{
    [Fact]
    public void V4_IsStableForSameSeed()
        => Assert.Equal(DeterministicUuid.V4("codex-import:abc"), DeterministicUuid.V4("codex-import:abc"));

    [Fact]
    public void V4_DiffersForDifferentSeeds()
        => Assert.NotEqual(DeterministicUuid.V4("a"), DeterministicUuid.V4("b"));

    [Fact]
    public void V4_SetsVersionAndVariantNibbles()
    {
        var uuid = DeterministicUuid.V4("seed");
        Assert.Equal('4', uuid[14]);
        Assert.Contains(uuid[19], "89ab");
    }

    [Fact]
    public void V7_EncodesTimestampInLeadingBytes()
    {
        const long ms = 1_786_000_000_000;
        var uuid = DeterministicUuid.V7(ms, "claude-import:x");
        var hex = uuid.Replace("-", "")[..12];
        Assert.Equal(ms, Convert.ToInt64(hex, 16));
        Assert.Equal('7', uuid[14]);
    }

    [Fact]
    public void V7_IsStableForSameInputs()
    {
        const long ms = 1_786_000_000_000;
        Assert.Equal(DeterministicUuid.V7(ms, "s"), DeterministicUuid.V7(ms, "s"));
    }
}
