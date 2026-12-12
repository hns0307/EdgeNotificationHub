using System.Windows;

namespace EdgeNotificationHub;

internal sealed class CardGesture
{
    private Point start;
    private object? target;

    internal void Arm(object item, Point point) { target = item; start = point; }

    internal void Move(Point point, bool pressed, double horizontal, double vertical)
    {
        if (!pressed || Math.Abs(point.X - start.X) >= horizontal || Math.Abs(point.Y - start.Y) >= vertical) Clear();
    }

    internal bool Release(object item, Point point, double horizontal, double vertical)
    {
        Move(point, true, horizontal, vertical);
        bool click = ReferenceEquals(target, item);
        Clear();
        return click;
    }

    internal void Clear() => target = null;
}
