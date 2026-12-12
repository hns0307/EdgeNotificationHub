namespace EdgeNotificationHub;

// A reversal starts from the currently displayed value instead of either endpoint.
internal readonly record struct EdgeMotion(double From, double To, long StartedAt)
{
    internal double Duration => Math.Max(40, Math.Abs(To - From) * (To > From ? 180 : 145));

    internal bool Finished(long now) => now - StartedAt >= Duration;

    internal double At(long now)
    {
        double t = Math.Clamp((now - StartedAt) / Duration, 0, 1);
        double easing = t * t * (3 - 2 * t);
        return From + (To - From) * easing;
    }

    internal static (double X, double Y) Offset(DockEdge edge, double progress)
    {
        double amount = 24 * (1 - Math.Clamp(progress, 0, 1));
        return edge switch
        {
            DockEdge.Left => (-amount, 0), DockEdge.Right => (amount, 0),
            DockEdge.Top => (0, -amount), DockEdge.Bottom => (0, amount), _ => (0, 0)
        };
    }
}
