using GitHubDiscordPresence.Activity;

namespace GitHubDiscordPresence.Presence;

/// <summary>One presence to show: Discord's two text lines, the big image with its hover text, and up to two buttons.</summary>
public sealed record PresenceCard(
    string Details,
    string State,
    string? LargeImageUrl,
    string? LargeText,
    IReadOnlyList<PresenceButton> Buttons)
{
    // By value, buttons included, so the same card twice isn't sent to Discord twice.
    public bool Equals(PresenceCard? other) =>
        other is not null && Details == other.Details && State == other.State && LargeImageUrl == other.LargeImageUrl
        && LargeText == other.LargeText && Buttons.SequenceEqual(other.Buttons);

    public override int GetHashCode() => HashCode.Combine(Details, State, LargeImageUrl, LargeText, Buttons.Count);
}

/// <summary>A link button under the presence. Other people see these; Discord doesn't show them on your own profile.</summary>
public sealed record PresenceButton(string Label, string Url);

/// <summary>Turns a summary into the cards the presence rotates through.</summary>
public sealed class PresenceComposer(string login, string privateImageUrl)
{
    /// <summary>Discord drops a presence whose text lines are longer than this.</summary>
    public const int MaxTextLength = 128;

    /// <summary>Discord's limit on a button's label.</summary>
    public const int MaxButtonLabelLength = 32;

    /// <summary>
    /// The cards for this summary, or none when there is nothing to show (the presence is then cleared). The first
    /// card is the main one: commit totals and the latest push.
    /// </summary>
    public IReadOnlyList<PresenceCard> Compose(ActivitySummary summary, DateTimeOffset now)
    {
        if (summary.IsEmpty)
            return [];

        var cards = new List<PresenceCard>();
        if (summary.LatestPush is { } push)
        {
            var totals = summary.Commits > 0
                ? $"{Count(summary.Commits, "commit")} · {Count(summary.Repos, "repo")} · last 24h"
                : $"{Count(summary.Pushes, "push", "pushes")} · last 24h";
            cards.Add(Card(totals, $"Pushed to {Name(push.Repo)} · {Ago(push.At, now)}", push.Repo));
        }
        if (summary.MostActive is { } top && summary.Repos > 1)
            cards.Add(Card($"Most active repo: {Name(top.Repo)}", $"{Count(top.Commits, "commit")} in the last 24h", top.Repo));
        if (summary.LatestMerge is { } merge)
        {
            var which = merge.Repo.IsPublic ? $"{merge.Repo.ShortName} #{merge.Number}" : Name(merge.Repo);
            cards.Add(Card(
                $"{Count(summary.MergedPullRequests, "pull request")} merged · last 24h",
                $"Latest: {which} · {Ago(merge.At, now)}",
                merge.Repo));
        }
        return cards;
    }

    private PresenceCard Card(string details, string state, RepoRef repo)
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
            buttons);
    }

    private static string Name(RepoRef repo) => repo.IsPublic ? repo.ShortName! : "a private repo";

    private static string Count(int n, string one, string? many = null) => n == 1 ? $"1 {one}" : $"{n} {many ?? one + "s"}";

    /// <summary>"just now", "5m ago", "3h ago".</summary>
    public static string Ago(DateTimeOffset at, DateTimeOffset now)
    {
        var age = now - at;
        if (age < TimeSpan.FromMinutes(1))
            return "just now";
        if (age < TimeSpan.FromHours(1))
            return $"{(int)age.TotalMinutes}m ago";
        return $"{(int)age.TotalHours}h ago";
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
