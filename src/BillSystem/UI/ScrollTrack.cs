using System.Drawing.Drawing2D;

namespace BillSystem.UI;

/// <summary>滚动条的绘制和命中共用一套坐标。轨道比画出来的滑块更容易点中。</summary>
internal readonly struct ScrollTrack
{
    private readonly Rectangle _bounds;
    private readonly bool _horizontal;
    private readonly float _length, _thumbLength, _thumbStart;

    public ScrollTrack(Rectangle bounds, bool horizontal, double visibleFraction, double position)
    {
        _bounds = bounds;
        _horizontal = horizontal;
        _length = horizontal ? bounds.Width : bounds.Height;
        _thumbLength = Math.Max(Math.Min(30f, _length / 2f), _length * (float)visibleFraction);
        _thumbStart = (_length - _thumbLength) * (float)Math.Clamp(position, 0, 1);
    }

    public bool Contains(Point p) => _bounds.Contains(p);

    private float Along(Point p) => _horizontal ? p.X - _bounds.Left : p.Y - _bounds.Top;

    /// <summary>抓着滑块时保留指针与它的距离，点轨道时把滑块居中移到指针下。</summary>
    public float GrabOffset(Point p, out bool onThumb)
    {
        float offset = Along(p) - _thumbStart;
        onThumb = offset >= 0 && offset <= _thumbLength;
        return onThumb ? offset : _thumbLength / 2f;
    }

    public double PositionAt(Point p, float offset)
        => Math.Clamp((Along(p) - offset) / Math.Max(1f, _length - _thumbLength), 0, 1);

    public void Draw(Graphics g, bool hot, bool dragging)
    {
        RectangleF rail = Strip(0, _length, 5f);
        using (GraphicsPath path = Theme.RoundedRect(rail, 2.5f))
        using (var brush = new SolidBrush(Color.FromArgb(hot || dragging ? 42 : 24, Theme.Text)))
            g.FillPath(brush, path);

        float thickness = hot || dragging ? 9f : 7f;
        RectangleF thumb = Strip(_thumbStart, _thumbLength, thickness);
        Color fill = Theme.Mix(Theme.Accent, Theme.Text, dragging ? 0.45f : hot ? 0.25f : 0.08f);
        using (GraphicsPath path = Theme.RoundedRect(thumb, thickness / 2f))
        using (var brush = new LinearGradientBrush(RectangleF.Inflate(thumb, 1f, 1f),
                   fill, Theme.Mix(fill, Theme.Bg, 0.18f),
                   _horizontal ? LinearGradientMode.Vertical : LinearGradientMode.Horizontal))
            g.FillPath(brush, path);
    }

    private RectangleF Strip(float start, float length, float thickness) => _horizontal
        ? new RectangleF(_bounds.Left + start, _bounds.Top + (_bounds.Height - thickness) / 2f, length, thickness)
        : new RectangleF(_bounds.Left + (_bounds.Width - thickness) / 2f, _bounds.Top + start, thickness, length);
}
