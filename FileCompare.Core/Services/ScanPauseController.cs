namespace FileCompare.Core.Services;

/// <summary>
/// Thread-safe pause/resume gate for long-running file scans.
/// </summary>
public sealed class ScanPauseController : IDisposable
{
    private readonly ManualResetEventSlim _gate = new(initialState: true);

    public bool IsPaused => !_gate.IsSet;

    public void Pause() => _gate.Reset();

    public void Resume() => _gate.Set();

    public void WaitIfPaused(CancellationToken cancellationToken)
    {
        if (!_gate.IsSet)
        {
            _gate.Wait(cancellationToken);
        }
    }

    public void Dispose() => _gate.Dispose();
}
