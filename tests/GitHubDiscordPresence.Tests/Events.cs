using GitHubDiscordPresence.GitHub;

namespace GitHubDiscordPresence.Tests;

/// <summary>Events as the activity source produces them, and the GitHub JSON it reads them from.</summary>
internal static class Events
{
    /// <summary>The head commit of a test push: a full-length SHA, so the cards can link it.</summary>
    public const string Head = "b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0";

    public static GitHubEvent Push(string id, string repo, bool isPublic, string at, long pushId, string before = "aaa", string head = Head, string? org = null) =>
        new(id, GitHubEvent.PushType, isPublic, repo, DateTimeOffset.Parse(at),
            $"https://avatars.example/{org ?? repo.Split('/')[0]}", new PushPayload(pushId, "refs/heads/feature", before, head), null);

    public static GitHubEvent Merge(string id, string repo, bool isPublic, string at, int number) =>
        GitHubEvent.MergedPullRequest(repo, isPublic, $"https://avatars.example/{repo.Split('/')[0]}", number, DateTimeOffset.Parse(at));

    /// <summary>One repository in GET /user/repos.</summary>
    public static string RepoJson(string fullName, bool isPrivate, string? pushedAt, string? language = null) =>
        $$$"""{"full_name":"{{{fullName}}}","language":{{{(language is null ? "null" : $"\"{language}\"")}}},"private":{{{(isPrivate ? "true" : "false")}}},"owner":{"avatar_url":"https://avatars.example/{{{fullName.Split('/')[0]}}}"},"pushed_at":{{{(pushedAt is null ? "null" : $"\"{pushedAt}\"")}}}}""";

    /// <summary>One entry of GET /repos/{repo}/activity.</summary>
    public static string ActivityJson(long id, string kind, string at, string before = "aaa", string after = "bbb", string @ref = "refs/heads/main") =>
        $$$"""{"id":{{{id}}},"activity_type":"{{{kind}}}","timestamp":"{{{at}}}","ref":"{{{@ref}}}","before":"{{{before}}}","after":"{{{after}}}","actor":{"login":"me"}}""";

    /// <summary>One merged pull request in GET /search/issues.</summary>
    public static string SearchItemJson(string repo, int number, string? mergedAt) =>
        $$$"""{"number":{{{number}}},"state":"{{{(mergedAt is null ? "open" : "closed")}}}","repository_url":"https://api.github.com/repos/{{{repo}}}","pull_request":{"merged_at":{{{(mergedAt is null ? "null" : $"\"{mergedAt}\"")}}}}}""";

    public static string Array(params string[] items) => "[" + string.Join(",", items) + "]";
}
