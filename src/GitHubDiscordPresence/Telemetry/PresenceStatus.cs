using System.Diagnostics;
using System.Diagnostics.Metrics;
using GitHubDiscordPresence.Activity;

namespace GitHubDiscordPresence.Telemetry;

/// <summary>
/// What the service is doing right now, for its health checks and its own metrics and traces: whether a Discord
/// sign-in is waiting, whether the Discord client is ready, and how the last GitHub poll went.
/// </summary>
public sealed class PresenceStatus : IDisposable
{
    /// <summary>The app's meter and activity source (traces), registered with OpenTelemetry.</summary>
    public const string Name = "GitHubDiscordPresence";

    public static readonly ActivitySource Source = new(Name);

    private readonly Meter _meter = new(Name);
    private readonly Counter<long> _polls;
    private readonly TimeProvider _time;
    private volatile string? _signInLink;
    private volatile string _discordStatus = "Disconnected";
    private volatile bool _discordReady;
    // Read by the metrics exporter's and health checks' threads: the time as ticks (0 = never), written atomically.
    private long _lastPollOkTicks;
    private volatile ActivitySummary? _summary;

    public PresenceStatus(TimeProvider time)
    {
        _time = time;
        _polls = _meter.CreateCounter<long>("presence.github.polls", description: "GitHub polls, by result (ok or error)");
        _meter.CreateObservableGauge("presence.discord.ready", () => _discordReady ? 1 : 0,
            description: "1 while the Discord client is connected and ready");
        _meter.CreateObservableGauge("presence.discord.sign_in_waiting", () => _signInLink is null ? 0 : 1,
            description: "1 while a Discord sign-in waits for the owner's approval");
        _meter.CreateObservableGauge("presence.github.last_poll_age", () => LastPollAge?.TotalSeconds ?? -1, unit: "s",
            description: "Seconds since the last successful GitHub poll (-1 before the first)");
        _meter.CreateObservableGauge("presence.github.commits", () => _summary?.Commits ?? 0, description: "Commits counted in the last 24 hours");
        _meter.CreateObservableGauge("presence.github.pushes", () => _summary?.Pushes ?? 0, description: "Pushes counted in the last 24 hours");
        _meter.CreateObservableGauge("presence.github.repos", () => _summary?.Repos ?? 0, description: "Repositories with commits in the last 24 hours");
        _meter.CreateObservableGauge("presence.github.merged_pull_requests", () => _summary?.MergedPullRequests ?? 0,
            description: "Pull requests merged in the last 24 hours");
    }

    /// <summary>This instance's meter (tests tell it from other instances').</summary>
    internal Meter Meter => _meter;

    public string? SignInLink => _signInLink;
    public bool DiscordReady => _discordReady;
    public string DiscordStatus => _discordStatus;
    public DateTimeOffset? LastPollOk => Volatile.Read(ref _lastPollOkTicks) is var t and > 0 ? new DateTimeOffset(t, TimeSpan.Zero) : null;
    public TimeSpan? LastPollAge => LastPollOk is { } at ? _time.GetUtcNow() - at : null;

    public void SignInWaiting(string link) => _signInLink = link;

    public void SignInEnded() => _signInLink = null;

    public void DiscordStatusChanged(string status, bool ready)
    {
        _discordStatus = status;
        _discordReady = ready;
    }

    public void PollSucceeded(ActivitySummary summary)
    {
        _summary = summary;
        Volatile.Write(ref _lastPollOkTicks, _time.GetUtcNow().UtcTicks);
        _polls.Add(1, new KeyValuePair<string, object?>("result", "ok"));
    }

    public void PollFailed() => _polls.Add(1, new KeyValuePair<string, object?>("result", "error"));

    public void Dispose() => _meter.Dispose();
}
