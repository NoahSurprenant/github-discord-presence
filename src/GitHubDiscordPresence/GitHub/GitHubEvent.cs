using System.Text.Json;

namespace GitHubDiscordPresence.GitHub;

/// <summary>One entry of the user's event timeline, reduced to what the presence uses.</summary>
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
    /// <summary>Reads one element of GET /users/{login}/events. Unknown types keep only the common fields.</summary>
    public static GitHubEvent Parse(JsonElement e)
    {
        var type = e.GetProperty("type").GetString() ?? "";
        var payload = e.TryGetProperty("payload", out var p) ? p : default;
        // An organisation's repository shows the organisation's avatar; a personal one shows the actor's.
        var avatar = e.TryGetProperty("org", out var org) && org.ValueKind == JsonValueKind.Object
            ? org.GetProperty("avatar_url").GetString()
            : e.TryGetProperty("actor", out var actor) ? actor.GetProperty("avatar_url").GetString() : null;

        return new GitHubEvent(
            e.GetProperty("id").GetString() ?? "",
            type,
            e.GetProperty("public").GetBoolean(),
            e.GetProperty("repo").GetProperty("name").GetString() ?? "",
            e.GetProperty("created_at").GetDateTimeOffset(),
            avatar,
            type == "PushEvent" ? PushPayload.Parse(payload) : null,
            type == "PullRequestEvent" ? PullRequestPayload.Parse(payload) : null);
    }

    /// <summary>
    /// One entry of GET /repos/{repo}/activity as a timeline event (always private here: it is only read for private
    /// repositories). Pushes and new branches become pushes, merges become merged pull requests (the activity API
    /// gives no number, which a private repository never shows anyway); other kinds are dropped. Ids are negated so
    /// they can't meet a timeline push's id.
    /// </summary>
    public static GitHubEvent? FromRepoActivity(string repo, JsonElement a)
    {
        var id = a.GetProperty("id").GetInt64();
        var at = a.GetProperty("timestamp").GetDateTimeOffset();
        var reference = a.GetProperty("ref").GetString() ?? "";
        var before = a.GetProperty("before").GetString() ?? "";
        var after = a.GetProperty("after").GetString() ?? "";
        return a.GetProperty("activity_type").GetString() switch
        {
            "push" or "force_push" or "branch_creation" =>
                new GitHubEvent($"activity-{id}", "PushEvent", false, repo, at, null, new PushPayload(-id, reference, before, after), null),
            "pr_merge" =>
                new GitHubEvent($"activity-{id}", "PullRequestEvent", false, repo, at, null, null, new PullRequestPayload("merged", 0)),
            _ => null,
        };
    }

    /// <summary>The repository's name without its owner: "Grif" for "PlayGrifball/Grif".</summary>
    public string RepoShortName => RepoName[(RepoName.IndexOf('/') + 1)..];
}

/// <summary>
/// A push. The Events API no longer lists a push's commits, only the refs on either side, so the commits are counted
/// separately (<see cref="CommitCounter"/>).
/// </summary>
public sealed record PushPayload(long PushId, string Ref, string Before, string Head)
{
    public static PushPayload Parse(JsonElement p) => new(
        p.GetProperty("push_id").GetInt64(),
        p.GetProperty("ref").GetString() ?? "",
        p.GetProperty("before").GetString() ?? "",
        p.GetProperty("head").GetString() ?? "");

    /// <summary>A new branch: there is no commit before the push to compare with.</summary>
    public bool CreatesBranch => Before.Length > 0 && Before.All(c => c == '0');

    public string BranchName => Ref.StartsWith("refs/heads/", StringComparison.Ordinal) ? Ref["refs/heads/".Length..] : Ref;
}

public sealed record PullRequestPayload(string Action, int Number)
{
    public static PullRequestPayload Parse(JsonElement p) => new(
        p.GetProperty("action").GetString() ?? "",
        p.TryGetProperty("number", out var n) ? n.GetInt32() : p.GetProperty("pull_request").GetProperty("number").GetInt32());

    public bool IsMerge => Action == "merged";
}
