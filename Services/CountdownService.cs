using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace BattleMode.Services;

/// <summary>
/// Accurate, non-blocking countdown. Runs as an async loop on the UI context (awaiting Task.Delay),
/// so the UI thread is never blocked. Cancelling the token stops it immediately.
/// </summary>
public sealed class CountdownService
{
    /// <summary>Raised ~30 times per second: (elapsedSeconds, wholeSecondsRemaining, fraction 0..1).</summary>
    public event Action<double, int, double>? Frame;

    public bool IsRunning { get; private set; }

    /// <returns>true when the countdown reached zero; false if cancelled or already running.</returns>
    public async Task<bool> RunAsync(double totalSeconds, CancellationToken ct)
    {
        if (IsRunning) return false; // prevent duplicate execution
        IsRunning = true;
        try
        {
            var clock = Stopwatch.StartNew();
            while (true)
            {
                double elapsed = clock.Elapsed.TotalSeconds;
                if (elapsed >= totalSeconds)
                {
                    Frame?.Invoke(totalSeconds, 0, 1.0);
                    return true;
                }

                int remaining = (int)Math.Ceiling(totalSeconds - elapsed);
                Frame?.Invoke(elapsed, remaining, elapsed / totalSeconds);
                await Task.Delay(33, ct);
            }
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            IsRunning = false;
        }
    }
}
