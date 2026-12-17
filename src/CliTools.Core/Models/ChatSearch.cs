namespace CliTools.Core.Models;

/// <summary>Searches session titles across all projects as well as project names.</summary>
public static class ChatSearch
{
    public static IReadOnlyList<ProjectInfo> FilterProjects(IReadOnlyList<ProjectInfo> projects,
        string search, string? activeProject, Func<string, IReadOnlyList<SessionInfo>> sessions)
        => [.. projects.Where(p => string.Equals(p.Name, activeProject, StringComparison.OrdinalIgnoreCase)
            || Contains(p.Display, search) || Contains(p.Name, search)
            || sessions(p.Name).Any(s => Matches(s, search)))];

    public static bool Matches(SessionInfo session, string search)
        => Contains(session.Title, search) || Contains(session.Preview, search)
            || Contains(session.GitBranch, search) || Contains(session.Uuid, search);

    private static bool Contains(string? text, string search)
        => text?.Contains(search, StringComparison.OrdinalIgnoreCase) == true;
}
