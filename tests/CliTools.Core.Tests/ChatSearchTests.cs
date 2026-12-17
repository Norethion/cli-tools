using CliTools.Core.Models;

namespace CliTools.Core.Tests;

public class ChatSearchTests
{
    private static ProjectInfo Project(string name) => new(name, name, 1, 0, null);

    [Fact]
    public void FilterProjects_FindsImportedSessionOutsideSelectedProject()
    {
        var projects = new[] { Project("selected"), Project("other"), Project("unrelated") };
        IReadOnlyList<SessionInfo> Sessions(string name) =>
            [new SessionInfo { Uuid = name, SizeKb = 1, Title = name == "other" ? "Aktarilan Sohbet" : "baska" }];

        var found = ChatSearch.FilterProjects(projects, "aktarilan", "SELECTED", Sessions);

        Assert.Equal(["selected", "other"], found.Select(p => p.Name));
        Assert.Single(Sessions("other"), s => ChatSearch.Matches(s, "AKTARILAN"));
    }

    [Fact]
    public void FilterProjects_FindsSessionWithoutSelectingAProject()
    {
        var project = Project("demo");
        var session = new SessionInfo { Uuid = "id", SizeKb = 1, Preview = "gorunmeyen sohbet" };

        Assert.Single(ChatSearch.FilterProjects([project], "gorunmeyen", null, _ => [session]));
        Assert.Empty(ChatSearch.FilterProjects([project], "olmayan", null, _ => [session]));
    }

    [Fact]
    public void FilterProjects_ProjectNameMatchDoesNotLoadSessions()
    {
        Assert.Single(ChatSearch.FilterProjects([Project("demo")], "DEMO", null,
            _ => throw new InvalidOperationException("Oturum taramasina gerek yok")));
    }
}
