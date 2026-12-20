namespace GitHubDiscordPresence.GitHub;

public enum CiState
{
    Passing,
    Failing,
    Running,
}

/// <summary>The CI result of the user's most recently updated pull request, and which one it is.</summary>
public sealed record CiStatus(CiState State, string RepoName, bool IsPublic, string? AvatarUrl, int Number)
{
    /// <summary>
    /// One result from a commit's check runs (GitHub Actions and apps) and its commit statuses (older integrations):
    /// failing if anything failed, running if anything is still going, passing if anything passed; null with no CI at
    /// all. Cancelled, skipped and neutral checks count as neither (a superseded run cancelled by its newer one, say).
    /// </summary>
    public static CiState? Combine(
        IEnumerable<(string Status, string? Conclusion)> checkRuns, IEnumerable<string> statuses)
    {
        var checks = checkRuns.ToList();
        var states = statuses.ToList();
        if (checks.Any(c => c.Conclusion is "failure" or "timed_out" or "startup_failure")
            || states.Any(s => s is "failure" or "error"))
            return CiState.Failing;
        // action_required: waiting for someone's approval, not failed.
        if (checks.Any(c => c.Status != "completed" || c.Conclusion == "action_required") || states.Any(s => s == "pending"))
            return CiState.Running;
        if (checks.Any(c => c.Conclusion == "success") || states.Any(s => s == "success"))
            return CiState.Passing;
        return null;
    }
}
