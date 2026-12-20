using Microsoft.Extensions.Logging;

namespace GitHubDiscordPresence.GitHub;

/// <summary>
/// What the user did on GitHub lately, from sources GitHub keeps current: pushes from the activity of each repository
/// they can push to that had a push in the window (their own, forks included, ones they collaborate on, their
/// organizations'), and merged pull requests from search, in any repository. Each poll lists the repositories by last
/// push (one call) and searches (one call); a repository's activity is read again only when its last push changed.
/// </summary>
public sealed class ActivitySource(GitHubClient github, ILogger<ActivitySource> logger)
{
    private readonly Dictionary<string, (DateTimeOffset? PushedAt, IReadOnlyList<GitHubEvent> Pushes)> _byRepo = [];
    private bool _checked;

    public async Task<IReadOnlyList<GitHubEvent>> GetAsync(string login, DateTimeOffset since, TokenKind kind, CancellationToken ct)
    {
        var repos = await github.GetRecentReposAsync(since, ct);
        if (!_checked)
            await CheckSetupAsync(repos, kind, ct);

        var events = new List<GitHubEvent>();
        foreach (var repo in repos)
        {
            if (!_byRepo.TryGetValue(repo.FullName, out var known) || known.PushedAt != repo.PushedAt)
                _byRepo[repo.FullName] = known = (repo.PushedAt, await github.GetRepoActivityAsync(repo, login, ct) ?? []);
            events.AddRange(known.Pushes);
        }
        // Forget repositories with nothing in the window.
        foreach (var gone in _byRepo.Keys.Except(repos.Select(r => r.FullName)).ToList())
            _byRepo.Remove(gone);

        events.AddRange(await github.SearchMergedPullRequestsAsync(login, since, ct));
        return events;
    }

    /// <summary>
    /// Once: what this token can't see, logged. A fine-grained token sees only its one owner's repositories (not
    /// organizations'), and can't count commits without Contents: read.
    /// </summary>
    private async Task CheckSetupAsync(IReadOnlyList<RecentRepo> recent, TokenKind kind, CancellationToken ct)
    {
        _checked = true;
        if (kind != TokenKind.FineGrained)
            return;
        logger.LogInformation(
            "A fine-grained token covers only its owner's repositories: organizations' repositories and other people's are " +
            "read only where public (merged pull requests are found everywhere)");
        var privateRepo = recent.FirstOrDefault(r => r.IsPrivate);
        if (privateRepo is null)
            logger.LogWarning(
                "The fine-grained token sees none of your private repositories (or none had a push today): if it should, give " +
                "it Repository access: All repositories, with Metadata and Contents read");
        else if (!await github.CanReadCommitsAsync(privateRepo.FullName, ct))
            logger.LogWarning(
                "The fine-grained token can't read commits (Contents: read is missing): private pushes show, but their " +
                "commits aren't counted");
    }
}
