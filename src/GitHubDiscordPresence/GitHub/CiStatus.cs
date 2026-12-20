namespace GitHubDiscordPresence.GitHub;

public enum CiState
{
    Passed,
    Failed,
    Running,
}

public static class CiStatus
{
    /// <summary>
    /// One result from a commit's check runs (GitHub Actions and apps) and its commit statuses (older integrations):
    /// failed if anything failed, running if anything is still going, passed if anything passed; null with no CI at
    /// all. Cancelled, skipped and neutral checks count as neither (a superseded run cancelled by its newer one, say).
    /// </summary>
    public static CiState? Combine(
        IEnumerable<(string Status, string? Conclusion)> checkRuns, IEnumerable<string> statuses)
    {
        var checks = checkRuns.ToList();
        var states = statuses.ToList();
        if (checks.Any(c => c.Conclusion is "failure" or "timed_out" or "startup_failure")
            || states.Any(s => s is "failure" or "error"))
            return CiState.Failed;
        // action_required: waiting for someone's approval, not failed.
        if (checks.Any(c => c.Status != "completed" || c.Conclusion == "action_required") || states.Any(s => s == "pending"))
            return CiState.Running;
        if (checks.Any(c => c.Conclusion == "success") || states.Any(s => s == "success"))
            return CiState.Passed;
        return null;
    }
}
