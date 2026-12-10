using System.Drawing.Drawing2D;

namespace BillSystem.UI;

/// <summary>
/// 液态玻璃进度条：半透明玻璃轨道 + 主色高光液体填充 + 顶部反光，
/// 支持确定进度（平滑插值）与不确定进度（往复微光扫过）。
/// </summary>
internal sealed class UiProgress : Control
{
    private readonly Anim _valA;
    private readonly System.Windows.Forms.Timer _pulse = new() { Interval = 16 };
    private double _target;
    private bool _indeterminate;
    private float _phase;
    private Color _barColor = Theme.Accent;

    public UiProgress()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
        BackColor = Theme.Bg;
        Height = 14;
        _valA = new Anim(this, 0, 180);
        _pulse.Tick += (_, _) =>
        {
            _phase = (_phase + 0.022f) % 1f;
            Invalidate();
        };
    }

    public double Value
    {
        get => _target;
        set
        {
            double clamped = Math.Clamp(value, 0, 1);
            if (Math.Abs(clamped - _target) < 1e-6 && !_indeterminate) return;
            _target = clamped;
            Indeterminate = false;
            _valA.To(clamped);
        }
    }

    public void SetInstant(double value)
    {
        _target = Math.Clamp(value, 0, 1);
        Indeterminate = false;
        _valA.Set(_target);
        Invalidate();
    }

    public bool Indeterminate
    {
        get => _indeterminate;
        set
        {
            if (_indeterminate == value) return;
            _indeterminate = value;
            _pulse.Enabled = value && Visible;
            Invalidate();
        }
    }

    public Color BarColor
    {
        get => _barColor;
        set
        {
            if (_barColor == value) return;
            _barColor = value;
            Invalidate();
        }
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        _pulse.Enabled = _indeterminate && Visible;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _pulse.Dispose();
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Theme.PaintBackdrop(g, this);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var track = new RectangleF(Theme.Bleed, Math.Max(2f, (Height - 8f) / 2f),
            Math.Max(12f, Width - Theme.Bleed * 2f), Math.Min(8f, Math.Max(6f, Height - 4f)));
        float rad = track.Height / 2f;

        Theme.Glass(g, track, rad, 0.08f, 1.05f, shadow: false);

        if (_indeterminate)
        {
            float segW = Math.Max(28f, track.Width * 0.34f);
            float travel = track.Width + segW;
            float x = track.Left - segW + travel * _phase;

            using GraphicsPath clip = Theme.RoundedRect(track, rad);
            Region oldClip = g.Clip;
            g.SetClip(clip, CombineMode.Intersect);
            var bar = new RectangleF(x, track.Top, segW, track.Height);
            using (var brush = new LinearGradientBrush(RectangleF.Inflate(bar, 1f, 1f),
                       Color.FromArgb(0, _barColor), Color.FromArgb(0, _barColor), LinearGradientMode.Horizontal))
            {
                brush.InterpolationColors = new ColorBlend
                {
                    Colors = new[]
                    {
                        Color.FromArgb(0, _barColor),
                        Color.FromArgb(235, Theme.Mix(_barColor, Color.White, 0.25f)),
                        Color.FromArgb(215, _barColor),
                        Color.FromArgb(0, _barColor),
                    },
                    Positions = new[] { 0f, 0.42f, 0.72f, 1f },
                };
                g.FillRectangle(brush, bar);
            }
            g.Clip = oldClip;
            oldClip.Dispose();
            return;
        }

        float v = (float)Math.Clamp(_valA.Value, 0, 1);
        if (v <= 0.002f) return;

        float fillW = Math.Max(track.Height, track.Width * v);
        var fill = new RectangleF(track.Left, track.Top, Math.Min(track.Width, fillW), track.Height);
        using (GraphicsPath fp = Theme.RoundedRect(fill, rad))
        using (var brush = new LinearGradientBrush(RectangleF.Inflate(fill, 1f, 1f),
                   Theme.Mix(_barColor, Color.White, 0.24f),
                   Theme.Mix(_barColor, Color.Black, 0.08f),
                   LinearGradientMode.Vertical))
            g.FillPath(brush, fp);

        Theme.Gloss(g, fill, rad, 0.35f, 0.9f);
    }
}