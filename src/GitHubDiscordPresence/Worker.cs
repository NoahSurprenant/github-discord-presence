using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace GitHubDiscordPresence;

public sealed class PresenceOptions
{
    /// <summary>The Discord application (its name is the "Playing ..." line). Required.</summary>
    public ulong ApplicationId { get; set; }

    /// <summary>Where the Discord tokens are kept between restarts.</summary>
    public string DataDirectory { get; set; } = "/data";

    /// <summary>How long each card shows before the next.</summary>
    public TimeSpan Rotation { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>Time between GitHub polls: one repository list and one search each, plus the activity of repositories with a new push.</summary>
    public TimeSpan MinimumPoll { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// A file that exists while a Discord sign-in waits for approval (holding its link), for a readiness probe; none
    /// if empty. A leftover one (a restart mid-sign-in) is removed at start.
    /// </summary>
    public string? SignInMarker { get; set; }

    /// <summary>The image shown for a private repository instead of its owner's avatar.</summary>
    public string PrivateImageUrl { get; set; } = "https://github.githubassets.com/images/modules/logos_page/GitHub-Mark.png";
}

/// <summary>
/// Keeps the presence current: signs in to Discord (once; the tokens are then kept and renewed), then turns the loop
/// every <see cref="PresenceOptions.Rotation"/>. Nothing to show (a quiet day) clears the presence.
/// </summary>
public sealed class Worker(PresenceLoop loop, IPresenceDisplay display, IOptions<PresenceOptions> options, TimeProvider time)
    : BackgroundService
{
    /// <summary>Discord takes about 5 presence updates in 20 seconds; this keeps well under it.</summary>
    private static readonly TimeSpan MinimumRotation = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var rotation = options.Value.Rotation < MinimumRotation ? MinimumRotation : options.Value.Rotation;
        display.Start();
        await loop.SignInAsync(ct);
        while (!ct.IsCancellationRequested)
        {
            await loop.TurnAsync(ct);
            await Task.Delay(rotation, time, ct);
        }
    }
}
