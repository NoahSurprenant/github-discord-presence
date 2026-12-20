using GitHubDiscordPresence.GitHub;

namespace GitHubDiscordPresence.Activity;

/// <summary>
/// A repository as the presence may name it. A private repository's name, owner and link are never kept, so nothing
/// built from a summary can show them.
/// </summary>
public sealed record RepoRef(string? ShortName, string? FullName, string? AvatarUrl, string? Language = null)
{
    public static readonly RepoRef Private = new(null, null, null);

    public bool IsPublic => FullName is not null;

    // A private repository's language isn't kept either.
    public static RepoRef Of(GitHubEvent e) => e.IsPublic ? new RepoRef(e.RepoShortName, e.RepoName, e.AvatarUrl, e.Language) : Private;
}

/// <summary>The latest push; Head is its newest commit (null for a private repository, which is never linked).</summary>
public sealed record LatestPush(RepoRef Repo, DateTimeOffset At, string? Head = null);

public sealed record MostActiveRepo(RepoRef Repo, int Commits);

public sealed record LatestMerge(RepoRef Repo, int Number, DateTimeOffset At);

/// <summary>What the user did on GitHub in the window (the last 24 hours).</summary>
public sealed record ActivitySummary(
    int Commits,
    int Pushes,
    int Repos,
    int MergedPullRequests,
    LatestPush? LatestPush,
    MostActiveRepo? MostActive,
    LatestMerge? LatestMerge)
{
    public bool IsEmpty => Pushes == 0 && MergedPullRequests == 0;
}

public static class ActivitySummarizer
{
    public static readonly TimeSpan Window = TimeSpan.FromHours(24);

    /// <summary>
    /// Summarises the events inside the window ending at <paramref name="now"/>. A commit pushed twice (to a branch,
    /// then rebased or pushed to another) counts once.
    /// </summary>
    public static ActivitySummary Summarize(
        IEnumerable<GitHubEvent> events,
        IReadOnlyDictionary<long, IReadOnlyCollection<string>?> commitsByPush,
        DateTimeOffset now)
    {
        var since = now - Window;
        var recent = events.Where(e => e.CreatedAt > since && e.CreatedAt <= now).OrderByDescending(e => e.CreatedAt).ToList();
        // A push counts only if some of its commits are the user's, or if GitHub can't say: a bot pushing under the
        // user's account (ArgoCD Image Updater's digest bumps) isn't their work.
        var pushes = recent
            .Where(e => e.Push is not null && (!commitsByPush.TryGetValue(e.Push.PushId, out var shas) || shas is null || shas.Count > 0))
            .ToList();
        var merges = recent.Where(e => e.PullRequest?.IsMerge == true).ToList();

        var commitsByRepo = pushes
            .GroupBy(e => e.RepoName)
            .Select(g => (Latest: g.First(), Shas: g.SelectMany(e => (commitsByPush.GetValueOrDefault(e.Push!.PushId) ?? [])).ToHashSet()))
            .ToList();
        var commits = pushes.SelectMany(e => (commitsByPush.GetValueOrDefault(e.Push!.PushId) ?? [])).Distinct().Count();

        // Most commits; on a tie, the repository pushed to last.
        var top = commitsByRepo
            .Where(r => r.Shas.Count > 0)
            .OrderByDescending(r => r.Shas.Count)
            .ThenByDescending(r => r.Latest.CreatedAt)
            .Select(r => new MostActiveRepo(RepoRef.Of(r.Latest), r.Shas.Count))
            .FirstOrDefault();

        // With commits counted, a repository counts only if some of them landed there (not for pushing someone
        // else's commits); with none counted, every repository pushed to.
        var repos = commits > 0 ? commitsByRepo.Count(r => r.Shas.Count > 0) : commitsByRepo.Count;

        return new ActivitySummary(
            commits,
            pushes.Count,
            repos,
            merges.Count,
            pushes.Count > 0 ? new LatestPush(RepoRef.Of(pushes[0]), pushes[0].CreatedAt, pushes[0].IsPublic ? pushes[0].Push?.Head : null) : null,
            top,
            merges.Count > 0 ? new LatestMerge(RepoRef.Of(merges[0]), merges[0].PullRequest!.Number, merges[0].CreatedAt) : null);
    }
}
