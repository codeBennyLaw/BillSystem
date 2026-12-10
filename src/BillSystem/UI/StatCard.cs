using System.Drawing.Drawing2D;

namespace BillSystem.UI;

/// <summary>顶部那几张数字卡片：标题 + 大数字 + 单位 + 一行小字。</summary>
internal sealed class StatCard : Control
{
    private string _title = "";
    private string _value = "--";
    private string _unit = "";
    private string _sub = "";
    private Color _valueColor = Theme.Text;
    private Color _colorFrom = Theme.Text;

    // 数字变了就滚过去，不是直接换掉
    private readonly Anim _valA;
    private int _decimals;

    /// <summary>入场（淡入 + 微微上浮）、悬停抬起、数字换色，三样都是渐变。</summary>
    private readonly Anim _enterA, _hoverA, _colorA;

    public StatCard()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
        _valA = new Anim(this, 0, 420);
        _enterA = new Anim(this, 1, 380);
        _hoverA = new Anim(this, 0, 140);
        _colorA = new Anim(this, 1, 260);
        BackColor = Theme.Bg;
        Height = 104;
    }

    public bool Primary { get; init; }

    /// <summary>
    /// 从下往上淡入一次。<paramref name="delayMs"/> 让同一排的卡片依次错开，
    /// 看着像"铺开"而不是"一起蹦出来"。
    /// </summary>
    public void Reveal(int delayMs)
    {
        _enterA.Set(0);
        _enterA.To(1, delayMs);
    }

    /// <summary>鼠标进 / 出。主窗口靠它决定要不要贴那张"折成多少钱"的小窗。</summary>
    public event Action<StatCard, bool>? Hovered;

    private PointF? _mouse;

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hoverA.To(1);
        Hovered?.Invoke(this, true);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _mouse = e.Location;
        if (_hoverA.Value > 0.01) Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hoverA.To(0);
        Hovered?.Invoke(this, false);
    }

    public string Title { get => _title; set { _title = value; SyncAccessible(); Invalidate(); } }
    public string Unit { get => _unit; set { _unit = value; SyncAccessible(); Invalidate(); } }

    /// <summary>换颜色也是滑过去的：绿→黄→红那一下跳变很扎眼。</summary>
    private void SetColor(Color c)
    {
        if (c.ToArgb() == _valueColor.ToArgb()) return;
        _colorFrom = Painted;
        _valueColor = c;
        _colorA.Set(0);
        _colorA.To(1);
        Invalidate();
    }

    /// <summary>眼下真正画出来的那个颜色（换色动画的中间值）。</summary>
    private Color Painted => Theme.Mix(_colorFrom, _valueColor, (float)_colorA.Value);

    public void Set(string value, string? sub = null, Color? color = null)
    {
        if (value != _value)
        {
            // 两头都是数字才滚；"--" 这种就直接换
            if (double.TryParse(_value, out double from) && double.TryParse(value, out double to))
            {
                _decimals = Decimals(value);
                // 上一次还在滚就从当下的数接着滚，别先跳回旧值再重新出发
                if (!_valA.Running) _valA.Set(from);
                _valA.To(to);
            }
            else
            {
                _valA.Set(double.TryParse(value, out double v) ? v : 0);
            }
            _value = value;
        }

        if (sub is not null) _sub = sub;
        if (color is not null) SetColor(color.Value);
        SyncAccessible();
        Invalidate();
    }

    /// <summary>卡片是自绘的，读屏软件只能靠这两个字段知道上面写了什么。</summary>
    private void SyncAccessible()
    {
        AccessibleRole = AccessibleRole.StaticText;
        AccessibleName = _unit.Length > 0 ? $"{_title} {_value} {_unit}" : $"{_title} {_value}";
        AccessibleDescription = _sub;
    }

    private static int Decimals(string s)
    {
        int dot = s.IndexOf('.');
        return dot < 0 ? 0 : s.Length - dot - 1;
    }

    private const TextFormatFlags Flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Theme.PaintBackdrop(g, this);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        float en = (float)_enterA.Value;         // 0 = 还没入场，1 = 到位
        if (en <= 0.004f) return;                // 一点没进来就只剩背景，别留个影子
        float hv = (float)_hoverA.Value;
        bool compact = Height < LogicalToDeviceUnits(146);

        // 文字画不了半透明（TextRenderer 不认 alpha），只能往背景色里兑
        Color Fade(Color c) => Theme.Mix(Theme.Bg, c, en);

        int dy = (int)Math.Round((1f - en) * 7f);
        Color value = Fade(Painted);

        RectangleF box = Theme.Inner(this);
        box.Y += dy;
        Theme.Glass(g, box, Primary ? 20f : 13f, (Primary ? 0.26f : 0.06f) + 0.64f * hv, 1f, true,
            Primary || hv > 0.01f ? Painted : null, en, hv > 0.01f ? _mouse : null);
        if (Primary)
        {
            var highlight = new RectangleF(box.Right - 42f, box.Top + 17f, 22f, 3f);
            using GraphicsPath shape = Theme.RoundedRect(highlight, 1.5f);
            using var ink = new SolidBrush(value);
            g.FillPath(ink, shape);
        }

        int x = LogicalToDeviceUnits(Primary ? 20 : 16);
        int titleY = LogicalToDeviceUnits(Primary ? 18 : 11) + dy;
        TextRenderer.DrawText(g, _title, Primary ? Theme.FontBold : Theme.FontSmall,
            new Point(x, titleY), Fade(Primary ? Theme.Text : Theme.TextSub), Flags);

        Font vf = Primary ? Theme.FontDisplay : Theme.FontBig;
        string shown = _valA.Running ? _valA.Value.ToString("F" + _decimals) : _value;
        Size vs = TextRenderer.MeasureText(g, shown, vf, Size.Empty, Flags);
        int vy = LogicalToDeviceUnits(Primary ? (compact ? 48 : 61) : 28) + dy;
        TextRenderer.DrawText(g, shown, vf, new Point(x, vy), value, Flags);

        int valueRight = x + vs.Width;
        if (_unit.Length > 0)
        {
            Size us = TextRenderer.MeasureText(g, _unit, Theme.FontSmall, Size.Empty, Flags);
            TextRenderer.DrawText(g, _unit, Theme.FontSmall,
                new Point(valueRight + 5, vy + vs.Height - us.Height - 3), Fade(Theme.TextSub), Flags);
            valueRight += us.Width + 5;
        }

        if (_sub.Length > 0)
        {
            int metaX = Primary ? x : valueRight + LogicalToDeviceUnits(8);
            int metaY = Primary ? Height - LogicalToDeviceUnits(compact ? 29 : 36) + dy : vy;
            TextRenderer.DrawText(g, _sub, Theme.FontSmall,
                new Rectangle(metaX, metaY, Math.Max(0, Width - metaX - x), Primary ? LogicalToDeviceUnits(20) : vs.Height),
                Fade(Theme.TextSub), Flags | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter
                | (Primary ? TextFormatFlags.Left : TextFormatFlags.Right));
        }
    }
}
