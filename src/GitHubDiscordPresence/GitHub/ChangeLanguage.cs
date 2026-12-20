namespace GitHubDiscordPresence.GitHub;

/// <summary>A file a commit or pull request changed, and how many lines (added plus deleted).</summary>
public sealed record ChangedFile(string Path, int Changes);

/// <summary>
/// The language a commit or pull request is mostly in: the one with the most changed lines, by file extension, named
/// as GitHub names languages. Files of no listed language (Markdown, YAML, JSON) don't count; with none left, null.
/// </summary>
public static class ChangeLanguage
{
    private static readonly Dictionary<string, string> ByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".cs"] = "C#",
        [".ts"] = "TypeScript", [".tsx"] = "TypeScript", [".mts"] = "TypeScript", [".cts"] = "TypeScript",
        [".js"] = "JavaScript", [".jsx"] = "JavaScript", [".mjs"] = "JavaScript", [".cjs"] = "JavaScript",
        [".rs"] = "Rust",
        [".sh"] = "Shell", [".bash"] = "Shell", [".zsh"] = "Shell",
        [".py"] = "Python",
        [".go"] = "Go",
        [".cpp"] = "C++", [".cc"] = "C++", [".cxx"] = "C++", [".hpp"] = "C++", [".hh"] = "C++",
        [".c"] = "C", [".h"] = "C",
        [".java"] = "Java",
        [".kt"] = "Kotlin", [".kts"] = "Kotlin",
        [".swift"] = "Swift",
        [".rb"] = "Ruby",
        [".php"] = "PHP",
        [".lua"] = "Lua",
        [".ps1"] = "PowerShell", [".psm1"] = "PowerShell",
        [".html"] = "HTML", [".htm"] = "HTML",
        [".css"] = "CSS",
        [".dart"] = "Dart",
    };

    public static string? Of(IEnumerable<ChangedFile> files) =>
        files
            .Select(f => (Language: LanguageOf(f.Path), f.Changes))
            .Where(f => f.Language is not null)
            .GroupBy(f => f.Language!)
            .OrderByDescending(g => g.Sum(f => f.Changes))
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => g.Key)
            .FirstOrDefault();

    private static string? LanguageOf(string path)
    {
        var name = Path.GetFileName(path);
        if (name == "Dockerfile" || name.StartsWith("Dockerfile.", StringComparison.Ordinal) || name.EndsWith(".Dockerfile", StringComparison.Ordinal))
            return "Dockerfile";
        return ByExtension.GetValueOrDefault(Path.GetExtension(name));
    }
}
