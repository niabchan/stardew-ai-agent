using System;

namespace SunnyP2Capture;

internal sealed class PilotAdmission
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromMinutes(2);
    private (string Load, long FarmerId)? _evidence;
    private TimeSpan? _requestedAt;

    internal bool Closed { get; private set; }

    internal void Record(int screen, string? load, long? soleSavedFarmhand, TimeSpan now)
    {
        if (screen != 0 || !Check(now))
            return;

        if (_evidence is not null || string.IsNullOrEmpty(load) || soleSavedFarmhand is null or 0)
            Close();
        else
            _evidence = (load, soleSavedFarmhand.Value);
    }

    internal bool Request(int screen, bool scopeReady, TimeSpan now)
    {
        if (screen != 0 || !Check(now))
            return false;

        if (_requestedAt is not null || _evidence is null || !scopeReady)
        {
            Close();
            return false;
        }

        _requestedAt = now;
        return true;
    }

    internal (string Load, long FarmerId)? Take(int screen, TimeSpan now)
    {
        if (screen != CaptureWindow.P2Screen || !Check(now) || _requestedAt is null)
            return null;

        var evidence = _evidence;
        Close();
        return evidence;
    }

    internal bool Check(TimeSpan now)
    {
        if (now >= WaitLimit || now < TimeSpan.Zero ||
            (_requestedAt is TimeSpan requested && (now < requested || now - requested > CaptureWindow.MaxAge)))
            Close();
        return !Closed;
    }

    internal void Close()
    {
        Closed = true;
        _evidence = null;
        _requestedAt = null;
    }
}
