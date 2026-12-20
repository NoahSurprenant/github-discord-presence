using GitHubDiscordPresence.Activity;

namespace GitHubDiscordPresence.Presence;

/// <summary>
/// One presence to show: Discord's two text lines, the big image with its hover text, up to two buttons, and when
/// Discord's timer counts from (<paramref name="Since"/>: the latest push or merge, the same on every card, so the timer
/// keeps counting while the cards rotate; without it Discord would count from each update).
/// </summary>
public sealed record PresenceCard(
    string Details,
    string State,
    string? LargeImageUrl,
    string? LargeText,
    IReadOnlyList<PresenceButton> Buttons,
    DateTimeOffset? Since)
{
    /// <summary>Where the top line links to (public only), or none.</summary>
    public string? DetailsUrl { get; init; }

    /// <summary>Where the bottom line links to (public only), or none.</summary>
    public string? StateUrl { get; init; }

    /// <summary>The small icon in the big picture's corner, or none.</summary>
    public string? SmallImageUrl { get; init; }

    /// <summary>The small icon's hover text.</summary>
    public string? SmallText { get; init; }

    // By value, buttons included, so the same card twice isn't sent to Discord twice.
    public bool Equals(PresenceCard? other) =>
        other is not null && Details == other.Details && State == other.State && LargeImageUrl == other.LargeImageUrl
        && LargeText == other.LargeText && Buttons.SequenceEqual(other.Buttons) && Since == other.Since
        && DetailsUrl == other.DetailsUrl && StateUrl == other.StateUrl && SmallImageUrl == other.SmallImageUrl
        && SmallText == other.SmallText;

    public override int GetHashCode() =>
        HashCode.Combine(Details, State, LargeImageUrl, LargeText, Buttons.Count, Since, StateUrl, SmallImageUrl);
}

/// <summary>
/// Where the small icons are: PNGs in this repository's assets/icons (Discord needs a raster image, not an SVG), from
/// master by default; the preview page points at the checkout's copy.
/// </summary>
public sealed record PresenceIcons(string BaseUrl)
{
    public static readonly PresenceIcons Default =
        new("https://raw.githubusercontent.com/NoahSurprenant/github-discord-presence/master/assets/icons/");

    public string Url(string name) => $"{BaseUrl}{name}.png";
}

/// <summary>A link button under the presence. Other people see these; Discord doesn't show them on your own profile.</summary>
public sealed record PresenceButton(string Label, string Url);

/// <summary>The languages of the latest pushed commit and the latest merged pull request, from their changed files.</summary>
public sealed record ChangeLanguages(string? Commit, string? PullRequest);

/// <summary>Turns a summary into the cards the presence rotates through.</summary>
public sealed class PresenceComposer(string login, string privateImageUrl, PresenceIcons? icons = null)
{
    private readonly PresenceIcons _icons = icons ?? PresenceIcons.Default;

    private string Profile => $"https://github.com/{login}";

    /// <summary>Discord drops a presence whose text lines are longer than this.</summary>
    public const int MaxTextLength = 128;

    /// <summary>Discord's limit on a button's label.</summary>
    public const int MaxButtonLabelLength = 32;

    /// <summary>
    /// The cards for this summary, or none when there is nothing to show (the presence is then cleared). The first
    /// card is the main one: commit totals and the latest push. Every card links its top line to the user's profile and
    /// its bottom line to what it names (public only). The small icon is a language logo (public only): of the
    /// commit or pull request the card names, from the files it changed, else of the repository.
    /// </summary>
    public IReadOnlyList<PresenceCard> Compose(ActivitySummary summary, DateTimeOffset now, ChangeLanguages? changes = null)
    {
        if (summary.IsEmpty)
            return [];

        // Discord's timer: time since the latest push or merge, on every card.
        var since = new[] { summary.LatestPush?.At, summary.LatestMerge?.At }.Max();
        var cards = new List<PresenceCard>();
        if (summary.LatestPush is { } push)
        {
            var totals = summary.Commits > 0
                ? $"{Count(summary.Commits, "commit")} · {Count(summary.Repos, "repo")} · last 24h"
                : $"{Count(summary.Pushes, "push", "pushes")} · last 24h";
            // The line and button open the newest commit of that push (the repository when it has none we can name).
            var commit = CommitUrl(push);
            var main = Card(totals, $"Pushed to {Name(push.Repo)}", push.Repo, since, commit ?? RepoUrl(push.Repo),
                commit is null ? null : new PresenceButton($"Open commit {push.Head![..7]}", commit));
            cards.Add(commit is null ? main : WithLanguage(main, changes?.Commit, "Commit"));
        }
        if (summary.MostActive is { } top && summary.Repos > 1)
            // Like the other cards: the 24-hour count on top, the repository it's about below (where its link is).
            cards.Add(Card($"{top.Commits} of {Count(summary.Commits, "commit")} · last 24h", $"Most active repo: {Name(top.Repo)}",
                top.Repo, since, RepoUrl(top.Repo)));
        if (summary.LatestMerge is { } merge)
        {
            var which = merge.Repo.IsPublic ? $"{merge.Repo.ShortName} #{merge.Number}" : Name(merge.Repo);
            var merged = Card(
                $"{Count(summary.MergedPullRequests, "pull request")} merged · last 24h",
                $"Merged: {which}",
                merge.Repo,
                since,
                PullUrl(merge),
                // The merge card's button opens the pull request it names, not the repository.
                PullUrl(merge) is { } pull ? new PresenceButton($"Open #{merge.Number}", pull) : null);
            cards.Add(merge.Repo.IsPublic ? WithLanguage(merged, changes?.PullRequest, "Pull request") : merged);
        }
        return cards;
    }

    private static string? RepoUrl(RepoRef repo) => repo.IsPublic ? $"https://github.com/{repo.FullName}" : null;

    private static string? CommitUrl(LatestPush push) =>
        push.Repo.IsPublic && push.Head is { Length: >= 7 } head && head.All(Uri.IsHexDigit) && head.Any(c => c != '0')
            ? $"https://github.com/{push.Repo.FullName}/commit/{head}"
            : null;

    private static string? PullUrl(LatestMerge merge) =>
        merge.Repo.IsPublic ? $"https://github.com/{merge.Repo.FullName}/pull/{merge.Number}" : null;

    private PresenceCard Card(string details, string state, RepoRef repo, DateTimeOffset? since, string? stateUrl,
        PresenceButton? openButton = null)
    {
        var profile = new PresenceButton("GitHub profile", $"https://github.com/{login}");
        IReadOnlyList<PresenceButton> buttons = repo.IsPublic
            ? [openButton ?? new PresenceButton(Truncate($"Open {repo.ShortName}", MaxButtonLabelLength), $"https://github.com/{repo.FullName}"), profile]
            : [profile];
        return new PresenceCard(
            Truncate(details, MaxTextLength),
            Truncate(state, MaxTextLength),
            repo.IsPublic ? repo.AvatarUrl : privateImageUrl,
            repo.IsPublic ? repo.FullName : "A private repository",
            buttons,
            since)
        {
            DetailsUrl = Profile,
            StateUrl = stateUrl,
            SmallImageUrl = LanguageIcon(repo.Language) is { } icon ? _icons.Url(icon) : null,
            SmallText = LanguageIcon(repo.Language) is null ? null : $"Repo: mostly {repo.Language}",
        };
    }

    /// <summary>
    /// The icon for a repository's main language as GitHub names it, or null for one without an icon (or none: a
    /// private repository's language isn't kept).
    /// </summary>
    /// <summary>
    /// The card with the language of the commit or pull request it names, when its changed files tell one that has an
    /// icon; otherwise it keeps its repository's.
    /// </summary>
    private PresenceCard WithLanguage(PresenceCard card, string? language, string what) =>
        LanguageIcon(language) is { } icon
            ? card with { SmallImageUrl = _icons.Url(icon), SmallText = $"{what}: mostly {language}" }
            : card;

    public static string? LanguageIcon(string? language) => language switch
    {
        "C#" => "lang-csharp",
        "TypeScript" => "lang-typescript",
        "JavaScript" => "lang-javascript",
        "Rust" => "lang-rust",
        "Shell" => "lang-shell",
        "Python" => "lang-python",
        "Go" => "lang-go",
        "C++" => "lang-cplusplus",
        "C" => "lang-c",
        "Java" => "lang-java",
        "Kotlin" => "lang-kotlin",
        "Swift" => "lang-swift",
        "Ruby" => "lang-ruby",
        "PHP" => "lang-php",
        "Lua" => "lang-lua",
        "PowerShell" => "lang-powershell",
        "HTML" => "lang-html",
        "CSS" => "lang-css",
        "Dockerfile" => "lang-dockerfile",
        "Dart" => "lang-dart",
        "PLpgSQL" => "lang-plpgsql",
        _ => null,
    };

    private static string Name(RepoRef repo) => repo.IsPublic ? repo.ShortName! : "a private repo";

    private static string Count(int n, string one, string? many = null) => n == 1 ? $"1 {one}" : $"{n} {many ?? one + "s"}";

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
