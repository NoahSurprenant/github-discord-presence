namespace GitHubDiscordPresence.Tests;

/// <summary>Events API JSON, shaped like the real timeline's.</summary>
internal static class Events
{
    public static string Push(string id, string repo, bool isPublic, string at, long pushId, string before = "aaa", string head = "bbb", string? org = null)
    {
        var orgPart = org is null ? "" : $$$"""
            "org":{"login":"{{{org}}}","avatar_url":"https://avatars.example/{{{org}}}"},
            """;
        return $$$"""
            {"id":"{{{id}}}","type":"PushEvent","public":{{{(isPublic ? "true" : "false")}}},"created_at":"{{{at}}}",
             "actor":{"login":"me","avatar_url":"https://avatars.example/me"},{{{orgPart}}}
             "repo":{"name":"{{{repo}}}"},
             "payload":{"repository_id":1,"push_id":{{{pushId}}},"ref":"refs/heads/feature","head":"{{{head}}}","before":"{{{before}}}"}}
            """;
    }

    public static string Merge(string id, string repo, bool isPublic, string at, int number) =>
        $$$"""
        {"id":"{{{id}}}","type":"PullRequestEvent","public":{{{(isPublic ? "true" : "false")}}},"created_at":"{{{at}}}",
         "actor":{"login":"me","avatar_url":"https://avatars.example/me"},
         "repo":{"name":"{{{repo}}}"},
         "payload":{"action":"merged","number":{{{number}}},"pull_request":{"id":1,"number":{{{number}}},"url":"u","head":{},"base":{} } } }
        """;

    public static string Other(string id, string repo, string at) =>
        $$$"""
        {"id":"{{{id}}}","type":"WatchEvent","public":true,"created_at":"{{{at}}}",
         "actor":{"login":"me","avatar_url":"https://avatars.example/me"},"repo":{"name":"{{{repo}}}"},"payload":{"action":"started"}}
        """;

    public static string Array(params string[] events) => "[" + string.Join(",", events) + "]";
}
