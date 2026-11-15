namespace SteamStation.Core;

public sealed record HealthStatus(bool Healthy, string? Reason = null);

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
    private int _failures;

    public HealthMonitor(IHealthCheck check, IAppLogger logger, Func<bool> isTransitionRunning, Func<Task<bool>> isConfigured, TimeSpan? timeout = null)
    {
        _check = check;
        _logger = logger;
        _isTransitionRunning = isTransitionRunning;
        _isConfigured = isConfigured;
        _timeout = timeout ?? TimeSpan.FromSeconds(10);
    }

    public HealthStatus Status { get; private set; } = new(true);
    public event Action<HealthStatus>? Changed;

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
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    public async Task CheckOnceAsync(CancellationToken cancellationToken)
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
        deadline.CancelAfter(_timeout);
        try { result = await _check.CheckAsync(deadline.Token).ConfigureAwait(false); }
        catch (Exception) when (!cancellationToken.IsCancellationRequested) { result = new HealthStatus(false, UnreachableReason); }

        if (_isTransitionRunning()) return;
        if (result.Healthy)
        {
            _failures = 0;
            Apply(new HealthStatus(true));
        }
        else if (++_failures >= FailuresBeforeUnhealthy)
            Apply(new HealthStatus(false, result.Reason ?? UnreachableReason));
    }

    private void Apply(HealthStatus status)
    {
        if (status == Status) return;
        Status = status;
        _logger.Info(status.Healthy ? "HomeAssistantHealthRecovered" : "HomeAssistantHealthDegraded", status.Reason);
        Changed?.Invoke(status);
    }
}
