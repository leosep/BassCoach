using BassCoach.Core.Audio;

namespace BassCoach.Presentation;

/// <summary>
/// Notices when an audio stream dies. Devices report most failures themselves, but some drivers just stop
/// calling back when they are unplugged, so a stream that makes no progress for a while also counts as dead.
/// Time is counted in UI ticks, not on the clock: waking from sleep or a busy UI thread must not look like a failure.
/// </summary>
internal sealed class AudioWatch
{
    public const int StallTicks = 120; // about 4 seconds at 30 Hz; Bluetooth outputs can take a while to start
    private readonly string _stalledMessage;
    private Exception? _failure;
    private double _lastProgress = double.NaN;
    private int _idleTicks;

    public AudioWatch(string stalledMessage) => _stalledMessage = stalledMessage;

    /// <summary>May be called from any thread.</summary>
    public void ReportFailure(Exception error) => Interlocked.CompareExchange(ref _failure, error, null);

    /// <summary>Call once per UI tick with any value that changes while the stream is alive.</summary>
    public Exception? Check(double progress)
    {
        if (Volatile.Read(ref _failure) is { } failure) return failure;
        if (progress.Equals(_lastProgress))
            return ++_idleTicks >= StallTicks ? new AudioDeviceException(_stalledMessage) : null;
        _lastProgress = progress;
        _idleTicks = 0;
        return null;
    }
}
