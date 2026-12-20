using System.Text.Json;

namespace GitHubDiscordPresence.GitHub;

/// <summary>
/// Something the user did on GitHub, reduced to what the presence uses: a push (from a repository's activity) or a
/// merged pull request (from search).
/// </summary>
public sealed record GitHubEvent(
    string Id,
    string Type,
    bool IsPublic,
    string RepoName,
    DateTimeOffset CreatedAt,
    string? AvatarUrl,
    PushPayload? Push,
    PullRequestPayload? PullRequest)
{
    /// <summary>GitHub's main language of the repository ("C#"), if known.</summary>
    public string? Language { get; init; }

    public const string PushType = "PushEvent";
    public const string PullRequestType = "PullRequestEvent";

    /// <summary>
    /// One entry of GET /repos/{repo}/activity as a push: a push, force-push or new branch (merges come from search,
    /// which has their numbers); other kinds are dropped. The activity id stands in for a push id.
    /// </summary>
    public static GitHubEvent? FromRepoActivity(RecentRepo repo, JsonElement a)
    {
        var kind = a.GetProperty("activity_type").GetString();
        if (kind is not ("push" or "force_push" or "branch_creation"))
            return null;
        var id = a.GetProperty("id").GetInt64();
        return new GitHubEvent(
            $"activity-{id}",
            PushType,
            !repo.IsPrivate,
            repo.FullName,
            a.GetProperty("timestamp").GetDateTimeOffset(),
            repo.AvatarUrl,
            new PushPayload(id, a.GetProperty("ref").GetString() ?? "", a.GetProperty("before").GetString() ?? "",
                a.GetProperty("after").GetString() ?? ""),
            null) { Language = repo.Language };
    }

    /// <summary>A merged pull request found by search, in <paramref name="repo"/>.</summary>
    public static GitHubEvent MergedPullRequest(string repo, bool isPublic, string? avatarUrl, int number, DateTimeOffset mergedAt,
        string? language = null) =>
        new($"pr-{repo}#{number}", PullRequestType, isPublic, repo, mergedAt, avatarUrl, null, new PullRequestPayload("merged", number)) { Language = language };

    /// <summary>The repository's name without its owner: "Grif" for "PlayGrifball/Grif".</summary>
    public string RepoShortName => RepoName[(RepoName.IndexOf('/') + 1)..];
}

/// <summary>A push: the refs on either side of it. Its commits are counted separately (<see cref="CommitCounter"/>).</summary>
public sealed record PushPayload(long PushId, string Ref, string Before, string Head)
{
    /// <summary>A new branch: there is no commit before the push to compare with.</summary>
    public bool CreatesBranch => Before.Length > 0 && Before.All(c => c == '0');

    public string BranchName => Ref.StartsWith("refs/heads/", StringComparison.Ordinal) ? Ref["refs/heads/".Length..] : Ref;
}

public sealed record PullRequestPayload(string Action, int Number)
{
    public bool IsMerge => Action == "merged";
}

/// <summary>A repository the user can push to, with when anyone last pushed to it.</summary>
/// <summary>A repository from the list; Language is GitHub's main language for it ("C#"), if it has one.</summary>
public sealed record RecentRepo(string FullName, bool IsPrivate, string? AvatarUrl, DateTimeOffset? PushedAt, string? Language = null);
