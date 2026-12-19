using Microsoft.Extensions.Logging;

namespace GitHubDiscordPresence.GitHub;

/// <summary>
/// For a fine-grained token, whose timeline never has private events: the user's own private repositories' pushes and
/// merges, from each repository's activity. The list of repositories is read hourly and their activity every few
/// minutes, so the extra calls stay small (a few hundred an hour for dozens of repositories, of GitHub's 5,000).
/// The token's setup is checked the first time and anything missing is logged.
/// </summary>
public sealed class PrivateRepoActivity(GitHubClient github, TimeProvider time, ILogger<PrivateRepoActivity> logger)
{
    public static readonly TimeSpan RepoListEvery = TimeSpan.FromHours(1);
    public static readonly TimeSpan ActivityEvery = TimeSpan.FromMinutes(5);

    private IReadOnlyList<string> _repos = [];
    private IReadOnlyList<GitHubEvent> _events = [];
    private DateTimeOffset _nextList = DateTimeOffset.MinValue;
    private DateTimeOffset _nextActivity = DateTimeOffset.MinValue;
    private bool _checked;

    /// <summary>The private repositories' recent events; between refreshes, the last ones read.</summary>
    public async Task<IReadOnlyList<GitHubEvent>> GetAsync(string login, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (now >= _nextList)
        {
            _repos = await github.GetOwnPrivateReposAsync(ct);
            _nextList = now + RepoListEvery;
            await CheckSetupAsync(ct);
        }
        if (now >= _nextActivity)
        {
            var events = new List<GitHubEvent>();
            foreach (var repo in _repos)
                events.AddRange(await github.GetRepoActivityAsync(repo, login, ct) ?? []);
            _events = events;
            _nextActivity = now + ActivityEvery;
        }
        return _events;
    }

    private async Task CheckSetupAsync(CancellationToken ct)
    {
        if (_checked)
            return;
        _checked = true;
        if (_repos.Count == 0)
        {
            logger.LogWarning(
                "The fine-grained token sees none of your private repositories, so only public activity shows. Give it " +
                "access to them (Repository access: All repositories) with Metadata and Contents read");
            return;
        }
        if (!await github.CanReadCommitsAsync(_repos[0], ct))
            logger.LogWarning(
                "The fine-grained token can't read commits (Contents: read is missing): private pushes show, but their " +
                "commits aren't counted");
        logger.LogInformation("Reading the activity of {Count} private repositories (fine-grained token)", _repos.Count);
    }
}
