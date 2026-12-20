using GitHubDiscordPresence.Activity;
using GitHubDiscordPresence.Discord;
using GitHubDiscordPresence.GitHub;
using GitHubDiscordPresence.Presence;
using Microsoft.Extensions.Logging;

namespace GitHubDiscordPresence;

/// <summary>Where the presence goes: the Discord session, or a fake in tests.</summary>
public interface IPresenceDisplay
{
    void Start();

    void SetToken(string accessToken);

    void Show(PresenceCard? card);
}

/// <summary>
/// One turn at a time: renews the Discord token when it is due, polls GitHub when GitHub allows, and shows the next
/// card. Each of the three fails on its own: a Discord outage never stops the GitHub polls, and the other way round;
/// a failed step waits <see cref="RetryAfterError"/> before trying again and the last presence stays up meanwhile.
/// </summary>
public sealed class PresenceLoop(
    PresenceOptions options,
    string githubToken,
    GitHubClient github,
    CommitCounter commits,
    ActivitySource activity,
    DiscordAuth auth,
    TokenStore store,
    IPresenceDisplay display,
    TimeProvider time,
    ILogger<PresenceLoop> logger,
    GitHubDiscordPresence.Telemetry.PresenceStatus? status = null)
{
    /// <summary>Renew the access token when it has less than this left (it lasts 7 days).</summary>
    public static readonly TimeSpan RefreshAhead = TimeSpan.FromDays(1);

    public static readonly TimeSpan RetryAfterError = TimeSpan.FromMinutes(2);

    private TokenSet? _tokens;
    private string? _login;
    private TokenSetup? _setup;
    private PresenceComposer? _composer;
    private ActivitySummary? _summary;
    private ChangeLanguages? _changes;
    // A commit's or merged pull request's language never changes: each is read once ("repo@sha", "repo#n").
    private readonly Dictionary<string, string?> _changeLanguage = [];
    // One whose files couldn't be read (gone, no access) is asked again only after this.
    private readonly Dictionary<string, DateTimeOffset> _unreadableChangeUntil = [];
    public static readonly TimeSpan UnreadableChangeFor = TimeSpan.FromMinutes(15);
    private DateTimeOffset _nextLogin = DateTimeOffset.MinValue;
    private DateTimeOffset _nextPoll = DateTimeOffset.MinValue;
    private DateTimeOffset _nextRefresh = DateTimeOffset.MinValue;
    private int _turn;

    /// <summary>
    /// The kept tokens, or a new device sign-in when there are none (this waits for the user). Hands the token to the
    /// display, which connects.
    /// </summary>
    public async Task SignInAsync(CancellationToken ct)
    {
        _tokens = store.Load();
        if (_tokens is null)
        {
            _tokens = await auth.SignInAsync(ct);
            store.Save(_tokens);
        }
        display.SetToken(_tokens.AccessToken);
    }

    public async Task TurnAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await RenewIfDueAsync(now, ct);
        if (_login is null)
            await ReadLoginAsync(now, ct);
        if (_login is not null && now >= _nextPoll)
            await PollAsync(now, ct);

        // Composed every turn from the last summary: the cards rotate between polls.
        IReadOnlyList<PresenceCard> cards = _summary is null || _composer is null ? [] : _composer.Compose(_summary, time.GetUtcNow(), _changes);
        display.Show(cards.Count == 0 ? null : cards[_turn++ % cards.Count]);
    }

    private async Task RenewIfDueAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (_tokens is null || _tokens.ExpiresAt - now >= RefreshAhead || now < _nextRefresh)
            return;
        try
        {
            TokenSet renewed;
            try
            {
                renewed = await auth.RefreshAsync(_tokens.RefreshToken, ct);
                logger.LogInformation("Renewed the Discord access token");
            }
            catch (SignInRequiredException e)
            {
                logger.LogWarning("{Reason}; signing in again", e.Message);
                store.Delete();
                renewed = await auth.SignInAsync(ct);
            }
            store.Save(renewed);
            _tokens = renewed;
            display.SetToken(renewed.AccessToken);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(e, "Renewing the Discord token failed; trying again in {Delay}", RetryAfterError);
            _nextRefresh = now + RetryAfterError;
        }
    }

    private async Task ReadLoginAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (now < _nextLogin)
            return;
        try
        {
            var (login, scopes) = await github.GetUserAsync(ct);
            _setup = TokenSetup.Evaluate(githubToken, scopes);
            foreach (var warning in _setup.Warnings)
                logger.LogWarning("{Warning}", warning);
            _login = login;
            _composer = new PresenceComposer(login, options.PrivateImageUrl);
            logger.LogInformation("Showing GitHub activity of {Login} ({Kind} token)", login, _setup.Kind);
        }
        // A rejected token is a setup error, not an outage: it stops the service with the reason.
        catch (Exception e) when (e is not TokenRejectedException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(e, "Reading the GitHub user failed; trying again in {Delay}", RetryAfterError);
            _nextLogin = now + RetryAfterError;
        }
    }

    /// <summary>
    /// The languages of the latest pushed commit and merged pull request, from their changed files (public repositories
    /// only: a private one's commit and number aren't kept). One whose files can't be read is asked again after
    /// <see cref="UnreadableChangeFor"/>; a failed call, next poll.
    /// </summary>
    private async Task<ChangeLanguages> ReadChangeLanguagesAsync(ActivitySummary summary, CancellationToken ct)
    {
        string? commit = null, pull = null;
        if (summary.LatestPush is { Head: { } sha, Repo.FullName: { } repo })
            commit = await LanguageOfAsync($"{repo}@{sha}", () => github.GetCommitFilesAsync(repo, sha, ct), ct);
        if (summary.LatestMerge is { Repo.FullName: { } merged } merge)
            pull = await LanguageOfAsync($"{merged}#{merge.Number}", () => github.GetPullRequestFilesAsync(merged, merge.Number, ct), ct);
        return new ChangeLanguages(commit, pull);
    }

    private async Task<string?> LanguageOfAsync(string key, Func<Task<IReadOnlyList<ChangedFile>?>> files, CancellationToken ct)
    {
        if (_changeLanguage.TryGetValue(key, out var known))
            return known;
        var now = time.GetUtcNow();
        if (_unreadableChangeUntil.TryGetValue(key, out var until) && now < until)
            return null;
        try
        {
            if (await files() is not { } read)
            {
                if (_unreadableChangeUntil.Count >= 100)
                    _unreadableChangeUntil.Clear();
                _unreadableChangeUntil[key] = now + UnreadableChangeFor;
                return null;
            }
            _unreadableChangeUntil.Remove(key);
            if (_changeLanguage.Count >= 100)
                _changeLanguage.Clear();
            return _changeLanguage[key] = ChangeLanguage.Of(read);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(e, "Reading the changed files of {Change} failed; its card shows the repository's language", key);
            return null;
        }
    }

    private async Task PollAsync(DateTimeOffset now, CancellationToken ct)
    {
        // Each poll is a trace; its GitHub calls are HTTP client spans under it.
        using var trace = GitHubDiscordPresence.Telemetry.PresenceStatus.Source.StartActivity("Poll GitHub");
        try
        {
            var since = now - ActivitySummarizer.Window;
            var events = await activity.GetAsync(_login!, since, _setup!.Kind, ct);
            var pushes = events.Where(e => e.Push is not null && e.CreatedAt > since);
            var counted = await commits.CountAsync(pushes, _login!, ct);
            _summary = ActivitySummarizer.Summarize(events, counted, now);
            _nextPoll = now + options.MinimumPoll;
            status?.PollSucceeded(_summary);
            _changes = await ReadChangeLanguagesAsync(_summary, ct);
            trace?.SetTag("presence.pushes", _summary.Pushes);
            trace?.SetTag("presence.commits", _summary.Commits);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            status?.PollFailed();
            trace?.SetStatus(System.Diagnostics.ActivityStatusCode.Error, e.Message);
            logger.LogWarning(e, "Polling GitHub failed; keeping the last presence, trying again in {Delay}", RetryAfterError);
            _nextPoll = now + RetryAfterError;
        }
    }
}
