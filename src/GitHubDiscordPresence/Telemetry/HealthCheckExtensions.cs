using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace GitHubDiscordPresence.Telemetry;

public static class HealthCheckExtensions
{
    /// <summary>Checks that must pass for the pod to read ready.</summary>
    public const string ReadyTag = "ready";

    /// <summary>About 75% of the chart's default 256Mi limit; deployments set it per limit.</summary>
    public const int DefaultMaxAllocatedMegabytes = 192;

    /// <summary>A successful GitHub poll older than this reports Degraded (polls run every minute).</summary>
    public static readonly TimeSpan GitHubStaleAfter = TimeSpan.FromMinutes(10);

    /// <summary>
    /// <list type="bullet">
    /// <item><b>ready</b>: the host started and not stopping, and no Discord sign-in waiting. A waiting sign-in takes
    /// the pod out of ready, which is what alerts the owner to approve it (GitHubPresenceSignInNeeded).</item>
    /// <item><b>not gating</b>, Degraded at worst: the Discord client connected, a recent GitHub poll, managed
    /// memory.</item>
    /// </list>
    /// Every result is also published as <c>dotnet.health_check.*</c> metrics.
    /// </summary>
    public static IHealthChecksBuilder AddAppHealthChecks(this IServiceCollection services, IConfiguration configuration)
    {
        var maxAllocated = configuration.GetValue("HealthChecks:MaxAllocatedMegabytes", DefaultMaxAllocatedMegabytes);
        services.TryAddSingleton(HealthCheckPaths.FromConfiguration(configuration));

        var checks = services.AddHealthChecks()
            .AddApplicationLifecycleHealthCheck(ReadyTag)
            .AddCheck<DiscordSignInHealthCheck>("discord_sign_in", HealthStatus.Unhealthy, [ReadyTag])
            .AddCheck<DiscordHealthCheck>("discord", HealthStatus.Degraded)
            .AddCheck<GitHubPollHealthCheck>("github", HealthStatus.Degraded)
            .AddProcessAllocatedMemoryHealthCheck(maxAllocated, "memory", HealthStatus.Degraded);

        services.AddTelemetryHealthCheckPublisher(options => options.LogOnlyUnhealthy = true);
        return checks;
    }

    /// <summary>
    /// <c>/health/live</c> runs no checks; <c>/health/ready</c> runs the <see cref="ReadyTag"/> ones; <c>/health</c>
    /// runs all. Status word only: never the sign-in link or any detail.
    /// </summary>
    public static IEndpointRouteBuilder MapAppHealthChecks(this IEndpointRouteBuilder endpoints)
    {
        var paths = endpoints.ServiceProvider.GetService<HealthCheckPaths>()
            ?? HealthCheckPaths.FromConfiguration(endpoints.ServiceProvider.GetRequiredService<IConfiguration>());
        endpoints.MapHealthChecks(paths.Live, new HealthCheckOptions { Predicate = _ => false });
        endpoints.MapHealthChecks(paths.Ready, new HealthCheckOptions { Predicate = check => check.Tags.Contains(ReadyTag) });
        endpoints.MapHealthChecks(paths.Health);
        return endpoints;
    }
}

/// <summary>Unhealthy while a Discord sign-in waits for the owner: the pod reads not ready.</summary>
public sealed class DiscordSignInHealthCheck(PresenceStatus status) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default) =>
        Task.FromResult(status.SignInLink is null
            ? HealthCheckResult.Healthy()
            : new HealthCheckResult(context.Registration.FailureStatus, "waiting for a Discord sign-in"));
}

/// <summary>Degraded while the Discord client isn't connected and ready.</summary>
public sealed class DiscordHealthCheck(PresenceStatus status) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default) =>
        Task.FromResult(status.DiscordReady
            ? HealthCheckResult.Healthy()
            : new HealthCheckResult(context.Registration.FailureStatus, $"Discord client {status.DiscordStatus}"));
}

/// <summary>Degraded when GitHub hasn't been polled successfully for a while (or yet).</summary>
public sealed class GitHubPollHealthCheck(PresenceStatus status) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default) =>
        Task.FromResult(status.LastPollAge is { } age && age < HealthCheckExtensions.GitHubStaleAfter
            ? HealthCheckResult.Healthy()
            : new HealthCheckResult(context.Registration.FailureStatus, "no recent successful GitHub poll"));
}
