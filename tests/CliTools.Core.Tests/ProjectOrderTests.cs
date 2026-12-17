using CliTools.Core.Models;

namespace CliTools.Core.Tests;

public class ProjectOrderTests
{
    private static ProjectInfo Project(string name, int day, string? cwd = null)
        => new(name, name, 1, 0, new DateTimeOffset(2026, 8, day, 0, 0, 0, TimeSpan.Zero), cwd);

    private static ProjectStamp Stamp(string name, int day)
        => new(name, new DateTimeOffset(2026, 8, day, 0, 0, 0, TimeSpan.Zero));

    [Fact]
    public void Sort_PutsProjectsInTheSameRelativeOrderOnBothSides()
    {
        // Ayni iki proje, iki tarafta ters kronolojiyle. Ortak damgalar
        // olmasaydi listeler birbirinin tersi cikardi.
        var claudeSide = new[] { Project("a", 1), Project("b", 9) };
        var codexSide = new[] { Project("a", 10), Project("b", 2) };
        var stamps = new[] { Stamp("a", 1), Stamp("b", 9), Stamp("a", 10), Stamp("b", 2) };

        var claude = ProjectOrder.Sort(claudeSide, stamps).Select(p => p.Name);
        var codex = ProjectOrder.Sort(codexSide, stamps).Select(p => p.Name);

        Assert.Equal(claude, codex);
        Assert.Equal(["a", "b"], claude);
    }

    [Fact]
    public void Sort_MatchesNamesRegardlessOfDriveLetterCase()
    {
        // Claude klasoru "d--" ile, Codex kaydi "D--" ile olusturmus olabilir;
        // ayni proje ayni sirayi almali.
        var projects = new[] { Project("d--proj", 1), Project("other", 5) };
        var stamps = new[] { Stamp("D--PROJ", 20), Stamp("other", 5) };

        var order = ProjectOrder.Sort(projects, stamps).Select(p => p.Name);

        Assert.Equal(["d--proj", "other"], order);
    }

    [Fact]
    public void Sort_FallsBackToOwnTimestampWhenNoStampMatches()
    {
        var projects = new[] { Project("eski", 1), Project("yeni", 20) };

        var order = ProjectOrder.Sort(projects, []).Select(p => p.Name);

        Assert.Equal(["yeni", "eski"], order);
    }

    [Fact]
    public void Sort_BreaksTiesByNameSoOrderIsStable()
    {
        var projects = new[] { Project("zeta", 5), Project("alfa", 5) };
        var stamps = new[] { Stamp("zeta", 5), Stamp("alfa", 5) };

        var order = ProjectOrder.Sort(projects, stamps).Select(p => p.Name);

        Assert.Equal(["alfa", "zeta"], order);
    }

    [Fact]
    public void Display_PrefersTheRealWorkingDirectory()
    {
        Assert.Equal(@"D:\workspace\proj", Project("D--workspace-proj", 1, @"D:\workspace\proj").Display);
        Assert.Equal("D--workspace-proj", Project("D--workspace-proj", 1).Display);
    }

    [Fact]
    public void Display_UpperCasesTheDriveLetterSoBothSidesMatch()
    {
        // Claude "D:\", Codex ayni dizini "d:\" olarak kaydetmis olabiliyor.
        Assert.Equal(
            Project("d--x-gold", 1, @"D:\x\Gold").Display,
            Project("d--x-gold", 1, @"d:\x\Gold").Display);
        // UNC yolu bozulmamali.
        Assert.Equal(@"\\sunucu\pay", Project("--sunucu-pay", 1, @"\\sunucu\pay").Display);
    }
}
