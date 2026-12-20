using GitHubDiscordPresence.Activity;
using GitHubDiscordPresence.GitHub;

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

    /// <summary>The small icon on the big picture's corner (the CI result of the latest pull request), or none.</summary>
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

/// <summary>The small icon for each CI result.</summary>
public sealed record CiImages(string Passing, string Failing, string Running)
{
    /// <summary>
    /// GitHub's own Unicode emoji images: 🟢, 🔴 and 🟡 (GitHub's ✅ is a grey tick, hard to read on Discord's dark card).
    /// </summary>
    public static readonly CiImages Default = new(
        "https://github.githubassets.com/images/icons/emoji/unicode/1f7e2.png",
        "https://github.githubassets.com/images/icons/emoji/unicode/1f534.png",
        "https://github.githubassets.com/images/icons/emoji/unicode/1f7e1.png");

    public string For(CiState state) => state switch
    {
        CiState.Passing => Passing,
        CiState.Failing => Failing,
        _ => Running,
    };
}

/// <summary>A link button under the presence. Other people see these; Discord doesn't show them on your own profile.</summary>
public sealed record PresenceButton(string Label, string Url);

/// <summary>Turns a summary into the cards the presence rotates through.</summary>
public sealed class PresenceComposer(string login, string privateImageUrl, CiImages? ciImages = null)
{
    private readonly CiImages _ciImages = ciImages ?? CiImages.Default;

    private string Profile => $"https://github.com/{login}";

    /// <summary>Discord drops a presence whose text lines are longer than this.</summary>
    public const int MaxTextLength = 128;

    /// <summary>Discord's limit on a button's label.</summary>
    public const int MaxButtonLabelLength = 32;

    /// <summary>
    /// The cards for this summary, or none when there is nothing to show (the presence is then cleared). The first
    /// card is the main one: commit totals and the latest push. Every card links its top line to the user's profile and
    /// its bottom line to what it names (public only), and carries the CI result of <paramref name="ci"/> as its small
    /// icon.
    /// </summary>
    public IReadOnlyList<PresenceCard> Compose(ActivitySummary summary, DateTimeOffset now, CiStatus? ci = null)
    {
        if (summary.IsEmpty)
            return [];
        var cards = ComposeCards(summary);
        if (ci is null)
            return cards;
        var which = ci.IsPublic ? $"{ci.RepoName[(ci.RepoName.IndexOf('/') + 1)..]} #{ci.Number}" : "a private repo";
        var word = ci.State switch { CiState.Passing => "passing", CiState.Failing => "failing", _ => "running" };
        return [.. cards.Select(c => c with { SmallImageUrl = _ciImages.For(ci.State), SmallText = Truncate($"CI {word} · {which}", MaxTextLength) })];
    }

    private List<PresenceCard> ComposeCards(ActivitySummary summary)
    {

        // Discord's timer: time since the latest push or merge, on every card.
        var since = new[] { summary.LatestPush?.At, summary.LatestMerge?.At }.Max();
        var cards = new List<PresenceCard>();
        if (summary.LatestPush is { } push)
        {
            var totals = summary.Commits > 0
                ? $"{Count(summary.Commits, "commit")} · {Count(summary.Repos, "repo")} · last 24h"
                : $"{Count(summary.Pushes, "push", "pushes")} · last 24h";
            cards.Add(Card(totals, $"Pushed to {Name(push.Repo)}", push.Repo, since, RepoUrl(push.Repo)));
        }
        if (summary.MostActive is { } top && summary.Repos > 1)
            cards.Add(Card($"Most active repo: {Name(top.Repo)}", $"{Count(top.Commits, "commit")} in the last 24h", top.Repo, since, RepoUrl(top.Repo)));
        if (summary.LatestMerge is { } merge)
        {
            var which = merge.Repo.IsPublic ? $"{merge.Repo.ShortName} #{merge.Number}" : Name(merge.Repo);
            cards.Add(Card(
                $"{Count(summary.MergedPullRequests, "pull request")} merged · last 24h",
                $"Latest: {which}",
                merge.Repo,
                since,
                merge.Repo.IsPublic ? $"https://github.com/{merge.Repo.FullName}/pull/{merge.Number}" : null));
        }
        return cards;
    }

    private static string? RepoUrl(RepoRef repo) => repo.IsPublic ? $"https://github.com/{repo.FullName}" : null;

    private PresenceCard Card(string details, string state, RepoRef repo, DateTimeOffset? since, string? stateUrl)
    {
        var profile = new PresenceButton("GitHub profile", $"https://github.com/{login}");
        IReadOnlyList<PresenceButton> buttons = repo.IsPublic
            ? [new PresenceButton(Truncate($"Open {repo.ShortName}", MaxButtonLabelLength), $"https://github.com/{repo.FullName}"), profile]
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
        };
    }

    private static string Name(RepoRef repo) => repo.IsPublic ? repo.ShortName! : "a private repo";

    private static string Count(int n, string one, string? many = null) => n == 1 ? $"1 {one}" : $"{n} {many ?? one + "s"}";

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
