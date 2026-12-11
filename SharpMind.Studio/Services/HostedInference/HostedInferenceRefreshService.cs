using Microsoft.Extensions.Options;

namespace SharpMind.Studio.Services.HostedInference;

/// <summary>
/// Keeps <see cref="HostedInferenceService"/> up to date: once at startup, on
/// every sign-in/out, and on a timer. No restart is needed when an operator
/// flips the registry feature.
/// </summary>
public sealed class HostedInferenceRefreshService : BackgroundService
{
    private readonly HostedInferenceService _hosted;
    private readonly Registry.RegistrySession _session;
    private readonly HostedInferenceOptions _options;

    /// <summary>Create the refresh loop.</summary>
    public HostedInferenceRefreshService(
        HostedInferenceService hosted,
        Registry.RegistrySession session,
        IOptions<HostedInferenceOptions> options)
    {
        _hosted = hosted;
        _session = session;
        _options = options.Value;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _session.Changed += OnSessionChanged;

        try
        {
            await _hosted.RefreshAsync(stoppingToken).ConfigureAwait(false);

            int minutes = Math.Clamp(_options.PollMinutes, 1, 60);
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(minutes));
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
                await _hosted.RefreshAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        finally
        {
            _session.Changed -= OnSessionChanged;
        }
    }

    private void OnSessionChanged(object? sender, EventArgs args) =>
        _ = _hosted.RefreshAsync();
}
