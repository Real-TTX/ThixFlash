using System.Diagnostics;
using ThixFlash.Core.Models;

namespace ThixFlash.Core.Imaging;

/// <summary>
/// The progress of one step: bytes done of a total, the speed over the last seconds, at most five reports a second (and always the last one).
/// </summary>
internal sealed class ProgressMeter
{
    private readonly IProgress<JobProgress> _progress;
    private readonly JobPhase _phase;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Queue<(double Seconds, long Done)> _window = new();
    private long _total;
    private double _lastReport = -1;

    public ProgressMeter(IProgress<JobProgress> progress, JobPhase phase, long total, string message)
    {
        _progress = progress;
        _phase = phase;
        _total = total;
        Message = message;
        _progress.Report(new JobProgress(phase, 0, total, 0, message));
    }

    public string Message { get; set; }

    public long Total
    {
        get => _total;
        set => _total = value;
    }

    public void Report(long done, bool force = false)
    {
        var now = _clock.Elapsed.TotalSeconds;
        if (!force && now - _lastReport < 0.2)
        {
            return;
        }

        _lastReport = now;
        _window.Enqueue((now, done));
        while (_window.Count > 2 && now - _window.Peek().Seconds > 4)
        {
            _window.Dequeue();
        }

        var (startSeconds, startDone) = _window.Peek();
        var speed = now - startSeconds > 0.3 ? (done - startDone) / (now - startSeconds) : 0;
        _progress.Report(new JobProgress(_phase, done, _total, Math.Max(0, speed), Message));
    }
}
