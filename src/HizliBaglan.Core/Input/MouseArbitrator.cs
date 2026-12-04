using HizliBaglan.Core.Protocol;

namespace HizliBaglan.Core.Input;

/// <summary>
/// Thread-safe arbitrator giving local customer physical mouse activity priority over remote technician pointer moves.
/// </summary>
public sealed class MouseArbitrator
{
    private static readonly TimeSpan ClickOverrideGracePeriod = TimeSpan.FromMilliseconds(500);

    private readonly object _lock = new();
    private readonly TimeSpan _localPriorityDuration;
    private readonly int _movementThresholdPx;
    private readonly Func<DateTime> _utcNow;

    private bool _hasLastKnownCursor;
    private (int X, int Y) _lastKnownCursor;
    private bool _hasInjectedCursor;
    private (int X, int Y) _lastInjectedCursor;
    private DateTime _localPriorityUntilUtc = DateTime.MinValue;
    private DateTime _lastLocalMoveUtc = DateTime.MinValue;

    public MouseArbitrator(
        TimeSpan? localPriorityDuration = null,
        int movementThresholdPx = 6,
        Func<DateTime>? utcNow = null)
    {
        _localPriorityDuration = localPriorityDuration ?? TimeSpan.FromMilliseconds(1500);
        _movementThresholdPx = Math.Max(0, movementThresholdPx);
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    public bool IsLocalPriorityActive
    {
        get
        {
            lock (_lock)
            {
                return _utcNow() < _localPriorityUntilUtc;
            }
        }
    }

    public void ObserveCursor(int x, int y)
    {
        lock (_lock)
        {
            ObserveCursorLocked(x, y, _utcNow());
        }
    }

    public bool ShouldApplyRemoteMouse(MouseActionKind kind, int currentCursorX, int currentCursorY)
    {
        lock (_lock)
        {
            DateTime now = _utcNow();
            ObserveCursorLocked(currentCursorX, currentCursorY, now);

            if (now < _localPriorityUntilUtc)
            {
                if (kind == MouseActionKind.Move)
                    return false;

                if (now - _lastLocalMoveUtc < ClickOverrideGracePeriod)
                    return false;

                // Explicit technician click/wheel after brief grace period reclaims control.
                _localPriorityUntilUtc = DateTime.MinValue;
            }

            return true;
        }
    }

    public void RecordRemoteInjection(int actualCursorX, int actualCursorY)
    {
        lock (_lock)
        {
            _lastInjectedCursor = (actualCursorX, actualCursorY);
            _lastKnownCursor = (actualCursorX, actualCursorY);
            _hasLastKnownCursor = true;
            _hasInjectedCursor = true;
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _hasLastKnownCursor = false;
            _lastKnownCursor = default;
            _hasInjectedCursor = false;
            _lastInjectedCursor = default;
            _localPriorityUntilUtc = DateTime.MinValue;
            _lastLocalMoveUtc = DateTime.MinValue;
        }
    }

    private void ObserveCursorLocked(int x, int y, DateTime now)
    {
        if (!_hasLastKnownCursor)
        {
            _lastKnownCursor = (x, y);
            _hasLastKnownCursor = true;
            return;
        }

        long thresholdSq = (long)_movementThresholdPx * _movementThresholdPx;
        long dx = x - _lastKnownCursor.X;
        long dy = y - _lastKnownCursor.Y;
        if (dx * dx + dy * dy <= thresholdSq)
            return;

        if (_hasInjectedCursor)
        {
            long injDx = x - _lastInjectedCursor.X;
            long injDy = y - _lastInjectedCursor.Y;
            _hasInjectedCursor = false;
            if (injDx * injDx + injDy * injDy <= thresholdSq)
            {
                _lastKnownCursor = (x, y);
                return;
            }
        }

        _lastKnownCursor = (x, y);
        _lastLocalMoveUtc = now;
        _localPriorityUntilUtc = now + _localPriorityDuration;
    }
}
