namespace SteamStation.Core;

public enum HomeAssistantLink { Connected, Unreachable, TokenRejected }

/// <summary>What one check observed: the Home Assistant link and the TV entity state (null when it was not read; <see cref="TvMissing"/> when Home Assistant does not know the entity).</summary>
public sealed record HealthDetail(HomeAssistantLink Link, string? TvEntityId = null, string? TvState = null, bool TvMissing = false);

public sealed record HealthStatus(bool Healthy, string? Reason = null, HealthDetail? Detail = null);

public interface IHealthCheck
{
    Task<HealthStatus> CheckAsync(CancellationToken cancellationToken);
}

public sealed class HealthMonitor
{
    public const string UnreachableReason = "Home Assistant is unreachable";
    private const int FailuresBeforeUnhealthy = 2;
    private readonly IHealthCheck _check;
    private readonly IAppLogger _logger;
    private readonly Func<bool> _isTransitionRunning;
    private readonly Func<Task<bool>> _isConfigured;
    private readonly TimeSpan _timeout;
    private int _running;
    private int _failures;

    public HealthMonitor(IHealthCheck check, IAppLogger logger, Func<bool> isTransitionRunning, Func<Task<bool>> isConfigured, TimeSpan? timeout = null)
    {
        _check = check;
        _logger = logger;
        _isTransitionRunning = isTransitionRunning;
        _isConfigured = isConfigured;
        _timeout = timeout ?? TimeSpan.FromSeconds(50);
    }

    public HealthStatus Status { get; private set; } = new(true);
    /// <summary>The latest completed check as observed, before reachability failures are debounced; null until one completes.</summary>
    public HealthStatus? LatestResult { get; private set; }
    public DateTimeOffset? LatestResultAt { get; private set; }
    public event Action<HealthStatus>? Changed;
    /// <summary>Raised after every completed check, even when <see cref="Status"/> did not change.</summary>
    public event Action<HealthStatus>? ResultUpdated;

    public async Task RunAsync(TimeSpan interval, CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(interval);
        try
        {
            do
            {
                try { await CheckOnceAsync(cancellationToken).ConfigureAwait(false); }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested) { _logger.LogError("HealthCheckFailed", exception); }
            }
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested) { }
    }

    /// <summary>Runs one check unless another is already running or a transition is in progress.</summary>
    public Task CheckOnceAsync(CancellationToken cancellationToken) => CheckOnceAsync(_timeout, cancellationToken);

    /// <summary>Checks only when no result is newer than <paramref name="maxAge"/>.</summary>
    public Task CheckIfStaleAsync(TimeSpan maxAge, TimeSpan timeout, CancellationToken cancellationToken) =>
        LatestResultAt is { } at && DateTimeOffset.UtcNow - at < maxAge ? Task.CompletedTask : CheckOnceAsync(timeout, cancellationToken);

    private async Task CheckOnceAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1) return;
        try { await CheckCoreAsync(timeout, cancellationToken).ConfigureAwait(false); }
        finally { Volatile.Write(ref _running, 0); }
    }

    private async Task CheckCoreAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (_isTransitionRunning()) return;
        if (!await _isConfigured().ConfigureAwait(false))
        {
            _failures = 0;
            Apply(new HealthStatus(true));
            return;
        }

        HealthStatus result;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        try { result = await _check.CheckAsync(deadline.Token).ConfigureAwait(false); }
        catch (Exception) when (!cancellationToken.IsCancellationRequested) { result = new HealthStatus(false, UnreachableReason, new HealthDetail(HomeAssistantLink.Unreachable)); }

        if (_isTransitionRunning()) return;
        LatestResult = result;
        LatestResultAt = DateTimeOffset.UtcNow;
        ResultUpdated?.Invoke(result);
        if (result.Healthy)
        {
            _failures = 0;
            Apply(new HealthStatus(true));
        }
        else if (IsDefiniteFailure(result))
        {
            _failures = 0;
            Apply(result with { Reason = result.Reason ?? UnreachableReason });
        }
        else if (++_failures >= FailuresBeforeUnhealthy)
            Apply(result with { Reason = result.Reason ?? UnreachableReason });
    }

    private static bool IsDefiniteFailure(HealthStatus status) =>
        status.Detail is { } detail &&
        (detail.Link == HomeAssistantLink.TokenRejected ||
         detail.TvMissing ||
         string.Equals(detail.TvState, "unavailable", StringComparison.OrdinalIgnoreCase));

    private void Apply(HealthStatus status)
    {
        if (status == Status) return;
        Status = status;
        _logger.Info(status.Healthy ? "HomeAssistantHealthRecovered" : "HomeAssistantHealthDegraded", status.Reason);
        Changed?.Invoke(status);
    }
}
