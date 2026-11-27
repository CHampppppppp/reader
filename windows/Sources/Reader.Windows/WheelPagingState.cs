using System;

namespace Qingdu.Windows;

internal sealed class WheelPagingState
{
    private double accumulated;
    private double lastEvent = double.NegativeInfinity;
    private double lastTurn = double.NegativeInfinity;
    internal void Reset() { accumulated = 0; lastEvent = lastTurn = double.NegativeInfinity; }
    internal void ClearMotion() { accumulated = 0; lastEvent = double.NegativeInfinity; }
    internal int? Consume(int delta, double time, bool eligible)
    {
        if (!eligible || !double.IsFinite(time)) { Reset(); return null; }
        if (delta == 0) return null;
        if (time - lastEvent > 0.35 || accumulated * delta < 0) accumulated = 0;
        lastEvent = time;
        if (time - lastTurn < 0.3) { accumulated = 0; return null; }
        accumulated += delta;
        if (Math.Abs(accumulated) < 120) return null;
        int direction = accumulated < 0 ? 1 : -1;
        accumulated = 0;
        lastTurn = time;
        return direction;
    }
}
