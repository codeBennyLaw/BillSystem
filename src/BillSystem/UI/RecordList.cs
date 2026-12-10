using System.Drawing.Drawing2D;
using BillSystem.Models;

namespace BillSystem.UI;

/// <summary>
/// 充值记录列表。条目不多（一年一百来条），自己画一整块 + 手动滚动就够了，
/// 用 ListView 反而要跟深色主题打一架。
/// </summary>
internal sealed class RecordList : Control, IWheelScroll
{
    private const int RowH = 34;
    private const int HeadH = 26;
    private const int BottomInset = 6;

    private List<RechargeRecord> _items = new();
    private double _scroll;     // 已经滚过去多少像素（目标值）
    private int _hover = -1;
    private bool _trackHot, _dragging;
    private float _thumbOffset;

    private readonly Anim _hoverA, _scrollA;

    public RecordList()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        _hoverA = new Anim(this, 0, 120);
        _scrollA = new Anim(this, 0, 180);
        BackColor = Theme.Bg;
        TabStop = false;
    }

    protected override void OnCreateControl()
    {
        base.OnCreateControl();
        AccessibleRole = AccessibleRole.List;
        AccessibleName = "充值记录";
        AccessibleDescription = "滚轮、拖动滚动条或上下键查看记录";
    }

    public void SetItems(List<RechargeRecord> items, bool reset = false)
    {
        if (reset)
        {
            EndDrag();
            _scroll = 0;
        }
        else if (_scroll > 0 && _items.Count > 0)
        {
            // 新纪录插到顶部时，保留眼下正在看的订单。
            int first = Math.Min((int)(_scroll / RowH), _items.Count - 1);
            string code = _items[first].OrderCode;
            int next = items.FindIndex(r => r.OrderCode == code);
            if (next >= 0) _scroll += (next - first) * RowH;
        }

        _items = items;
        _hover = -1;
        ClampScroll();
    }

    private int ContentH => _items.Count * RowH;

    public static int FitHeight(int available)
        => HeadH + BottomInset + Math.Max(1, (available - HeadH - BottomInset) / RowH) * RowH;

    private int ViewportH => Math.Max(1, Height - HeadH - BottomInset);

    private int MaxScroll => Math.Max(0, ContentH - ViewportH);

    /// <summary>画出来的位置（动画中的中间值），命中判定也用它，跟眼睛看到的对得上。</summary>
    private int Shown => (int)Math.Round(_scrollA.Value);

    private ScrollTrack Track => new(new Rectangle(Width - 24, HeadH + 4, 20, Math.Max(1, ViewportH - 8)),
        false, (double)ViewportH / Math.Max(ViewportH, ContentH), _scrollA.Value / Math.Max(1, MaxScroll));

    /// <summary>滚轮上下滑，一下走两行。滚轮是 <see cref="Wheel"/> 按鼠标位置派过来的。</summary>
    public void ScrollByWheel(int delta)
    {
        if (MaxScroll <= 0 || _dragging) return;
        SetScroll(_scroll - delta / 120.0 * RowH * 2, false);
    }

    private void SetScroll(double value, bool instant)
    {
        _scroll = Math.Clamp(value, 0, MaxScroll);
        if (instant)
        {
            _scrollA.Set(_scroll);
            Invalidate();
        }
        else _scrollA.To(_scroll);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || MaxScroll <= 0) return;

        Focus();
        ScrollTrack track = Track;
        if (!track.Contains(e.Location)) return;
        _thumbOffset = track.GrabOffset(e.Location, out bool onThumb);
        _dragging = _trackHot = true;
        _hover = -1;
        Cursor = Cursors.SizeNS;
        Capture = true;
        SetScroll(onThumb ? _scrollA.Value : track.PositionAt(e.Location, _thumbOffset) * MaxScroll, true);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging) DragTo(e.Location);
        else UpdatePointer(e.Location);
    }

    private void DragTo(Point p) => SetScroll(Track.PositionAt(p, _thumbOffset) * MaxScroll, true);

    private void UpdatePointer(Point p)
    {
        bool hot = MaxScroll > 0 && Track.Contains(p);
        if (_trackHot != hot)
        {
            _trackHot = hot;
            Cursor = hot ? Cursors.SizeNS : Cursors.Default;
            Invalidate();
        }
        int h = hot || !ClientRectangle.Contains(p) || p.Y < HeadH || p.Y >= HeadH + ViewportH
            ? -1 : (p.Y - HeadH + Shown) / RowH;
        if (h >= _items.Count) h = -1;
        if (h == _hover) return;
        _hover = h;
        _hoverA.Set(0);
        if (h >= 0) _hoverA.To(1); else Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (!_dragging) UpdatePointer(new Point(-1, -1));
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left || !_dragging) return;
        DragTo(e.Location);
        EndDrag();
        UpdatePointer(e.Location);
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture && _dragging)
        {
            EndDrag();
            UpdatePointer(PointToClient(MousePosition));
        }
    }

    private void EndDrag()
    {
        if (!_dragging) return;
        _dragging = false;
        Capture = false;
        Invalidate();
    }

    protected override bool IsInputKey(Keys keyData)
        => keyData is Keys.Up or Keys.Down or Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End
           || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (MaxScroll <= 0 || _dragging) return;
        double? target = e.KeyCode switch
        {
            Keys.Up => _scroll - RowH,
            Keys.Down => _scroll + RowH,
            Keys.PageUp => _scroll - ViewportH,
            Keys.PageDown => _scroll + ViewportH,
            Keys.Home => 0,
            Keys.End => MaxScroll,
            _ => null,
        };
        if (target is not { } value) return;
        e.SuppressKeyPress = true;
        SetScroll(value, false);
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }

    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible) return;
        EndDrag();
        UpdatePointer(new Point(-1, -1));
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        ClampScroll();
    }

    private void ClampScroll()
    {
        TabStop = MaxScroll > 0;
        if (!TabStop)
        {
            EndDrag();
            _trackHot = false;
            Cursor = Cursors.Default;
        }
        SetScroll(_scroll, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Theme.PaintBackdrop(g, this);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        RectangleF card = Theme.Inner(this);
        Theme.Glass(g, card, 14f, 0.05f);
        if (Focused && ShowFocusCues) Theme.FocusRing(g, card, 14f, 0.75f);

        // 四列：时间 / 金额 / 方式 / 状态。金额那列要装"30 元 · 45.0 度"两个数，留宽一点
        int x0 = 14, x3 = Width - 26;
        int cAmount = x0 + Math.Max(120, (int)((x3 - x0) * 0.34));
        int cMethod = cAmount + 150;
        int cState = Math.Max(cMethod + 70, x3 - 66);

        Head(g, "时间", x0, cAmount - x0);
        Head(g, "金额", cAmount, cMethod - cAmount, true);
        Head(g, "方式", cMethod + 10, cState - cMethod - 10);
        Head(g, "状态", cState, x3 - cState);

        using (var line = new Pen(Color.FromArgb(30, 255, 255, 255)))
            g.DrawLine(line, x0, HeadH, x3, HeadH);

        if (_items.Count == 0)
        {
            TextRenderer.DrawText(g, "还没有充值记录", Font,
                new Rectangle(0, HeadH, Width, Height - HeadH), Theme.TextDim,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            return;
        }

        g.SetClip(new Rectangle((int)card.X + 1, HeadH + 1,
            Math.Max(1, (int)card.Width - 2), Math.Max(1, ViewportH - 1)));

        int shown = Shown;
        int first = Math.Max(0, shown / RowH);
        int last = Math.Min(_items.Count - 1, (shown + ViewportH - 1) / RowH);
        for (int i = first; i <= last; i++)
        {
            RechargeRecord r = _items[i];
            int top = HeadH + i * RowH - shown;
            var row = new Rectangle(x0 - 6, top, x3 - x0 + 12, RowH);

            if (i == _hover && _hoverA.Value > 0.01)
            {
                float hv = (float)_hoverA.Value;
                // 卡片是透的，指到的那行只加一层白，不铺实色
                using (GraphicsPath hp = Theme.RoundedRect(row, 8f))
                using (var hb = new SolidBrush(Color.FromArgb((int)(30 * hv), 255, 255, 255)))
                    g.FillPath(hb, hp);

                // 左边一小条主色，指着的是哪一行更清楚
                using var bar = new SolidBrush(Color.FromArgb((int)(220 * hv), Theme.Accent));
                using GraphicsPath bp = Theme.RoundedRect(
                    new RectangleF(row.X + 1f, row.Y + 7f, 2.5f, Math.Max(2f, RowH - 14f)), 1.25f);
                g.FillPath(bar, bp);
            }
            else if (i % 2 == 1)
            {
                using var zb = new SolidBrush(Color.FromArgb(11, 255, 255, 255));
                g.FillRectangle(zb, row);
            }

            Cell(g, r.PayTime.ToString("yyyy-MM-dd HH:mm"), x0, cAmount - x0, top, Theme.Text);
            Cell(g, $"{r.Yuan:0.##} 元 · {r.Kwh:0.0} 度", cAmount, cMethod - cAmount, top, Theme.Remain, true);
            Cell(g, r.MethodLabel, cMethod + 10, cState - cMethod - 10, top, Theme.TextSub);
            Cell(g, r.PayResult.Length == 0 ? "—" : r.PayResult, cState, x3 - cState, top, StateColor(r.PayResult));
        }

        g.ResetClip();

        if (MaxScroll > 0) Track.Draw(g, _trackHot, _dragging);
    }

    private void Head(Graphics g, string text, int x, int w, bool right = false)
        => TextRenderer.DrawText(g, text, Theme.FontSmall, new Rectangle(x, 4, Math.Max(1, w), 18),
            Theme.TextDim,
            (right ? TextFormatFlags.Right : TextFormatFlags.Left)
            | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

    private void Cell(Graphics g, string text, int x, int w, int top, Color color, bool right = false)
        => TextRenderer.DrawText(g, text, Font, new Rectangle(x, top, Math.Max(1, w), RowH), color,
            (right ? TextFormatFlags.Right : TextFormatFlags.Left)
            | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

    /// <summary>状态那一列的颜色。学校那边给的是中文，还没落定的别画成绿的。</summary>
    private static Color StateColor(string state) => state switch
    {
        "已完成" or "成功" => Theme.Good,
        "失败" or "已取消" or "已关闭" => Theme.Bad,
        "" => Theme.TextDim,
        _ => Theme.Warn,
    };
}
