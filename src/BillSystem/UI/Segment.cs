using System.Drawing.Drawing2D;

namespace BillSystem.UI;

/// <summary>
/// 分段选择器（小时 | 日 | 月 | 年 这种一整条的胶囊按钮）。
/// 点击或拖动胶囊选择一格，松手时应用选择。
/// Tab 走过来之后左右方向键也能切，Home / End 直接跳两头。
/// </summary>
internal sealed class Segment : Control
{
    private readonly List<(string Text, object Tag)> _items = new();
    private int _index;
    private int _hover = -1;

    private int _pressedCell = -1;
    private bool _dragging;
    private int _pressX;
    private float _grabDx;   // 按下时光标离滑块左边缘多远，拖动时保持这个距离

    // 选中的胶囊滑过去，而不是瞬间挪位置；hover 底色、按下的回弹和焦点环也是淡入的
    private readonly Anim _posA, _hoverA, _pressA, _focusA;

    public Segment()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        _posA = new Anim(this, 0, 200);
        _hoverA = new Anim(this, 0, 120);
        _pressA = new Anim(this, 0, 90);
        _focusA = new Anim(this, 0, 120);
        Font = Theme.FontBase;
        BackColor = Theme.Bg;
        Height = 34;
        TabStop = true;
    }

    protected override void OnCreateControl()
    {
        base.OnCreateControl();
        AccessibleRole = AccessibleRole.PageTabList;
        if (string.IsNullOrEmpty(AccessibleName)) AccessibleName = "统计粒度";
    }

    public event Action<object>? SelectionChanged;

    public void Add(string text, object tag)
    {
        _items.Add((text, tag));
        Invalidate();
    }

    public int Count => _items.Count;

    /// <summary>
    /// 整条换内容，选中的那一格<b>尽量留在原处</b>。
    ///
    /// 宿舍列表变了就得重排，但设置里换个宿舍会把整页重摆一遍，主窗口保存一次设置也会重排一次；
    /// 要是每次都清空再选回来，滑块先弹回第一格再滑回去，看着就是"回弹"。所以内容没变时什么都不动，
    /// 真变了也直接把滑块摆到该在的位置，不让它从旧格子滑过来。
    /// </summary>
    public void SetItems(IEnumerable<(string Text, object Tag)> items, object? select = null)
    {
        var list = items.ToList();
        bool same = list.Count == _items.Count;
        for (int i = 0; same && i < list.Count; i++)
            same = list[i].Text == _items[i].Text && Equals(list[i].Tag, _items[i].Tag);

        if (!same)
        {
            EndPress();
            _items.Clear();
            _items.AddRange(list);
            _hover = -1;
            _hoverA.Set(0);
            _index = Math.Clamp(_index, 0, Math.Max(0, _items.Count - 1));
            _posA.Set(_index);
        }

        int want = select is null ? -1 : _items.FindIndex(x => Equals(x.Tag, select));
        if (want >= 0 && (!same || want != _index))
        {
            EndPress();
            _index = want;
            if (same) _posA.To(want); else _posA.Set(want);
        }

        Invalidate();
    }

    public object? SelectedTag => _index >= 0 && _index < _items.Count ? _items[_index].Tag : null;

    /// <summary>按 Tag 选中，不触发事件（用来跟配置同步）。</summary>
    public void Select(object tag)
    {
        int i = _items.FindIndex(x => Equals(x.Tag, tag));
        if (i < 0) return;
        if (i != _index) EndPress();
        SelectIndex(i, false);
    }

    /// <summary>按每格宽度自动定宽（两头还要留出玻璃外的投影和内圈的空隙）。</summary>
    public void AutoWidth(int cellWidth) => Width = Math.Max(1, cellWidth * _items.Count) + 10;

    /// <summary>
    /// 按最宽那一格的字定宽。房号长短不齐（"43栋422" 和 "999栋9999" 差一截），
    /// 固定格宽会把字顶到胶囊外面去，所以量一遍再定。
    /// </summary>
    public void FitWidth(int minCell, int pad = 26)
    {
        int widest = 0;
        foreach ((string text, _) in _items)
            widest = Math.Max(widest, TextRenderer.MeasureText(text, Font).Width);
        AutoWidth(Math.Max(minCell, widest + pad));
    }

    /// <summary>某一格（可以给小数，滑块滑到一半时用）在控件里的位置。</summary>
    private RectangleF CellRect(float i)
    {
        RectangleF track = Theme.Inner(this);
        track.Inflate(-2f, -2f);
        float cw = track.Width / Math.Max(1, _items.Count);
        return new RectangleF(track.X + cw * i, track.Y, Math.Max(1f, cw), Math.Max(1f, track.Height));
    }

    private float CellWidth => Math.Max(1f, (Theme.Inner(this).Width - 4f) / Math.Max(1, _items.Count));

    private int HitTest(Point p)
    {
        if (_items.Count == 0 || !ClientRectangle.Contains(p)) return -1;
        return Math.Clamp((int)((p.X - CellRect(0).Left) / CellWidth), 0, _items.Count - 1);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_pressedCell >= 0)
        {
            if (HasDragDistance(e.X))
            {
                _dragging = true;
                Cursor = Cursors.SizeWE;
                SetHover(-1);
                _posA.Set(DragPosition(e.X));
                Invalidate();
            }
            return;
        }

        UpdatePointer(e.Location);
    }

    private bool HasDragDistance(int x) => _items.Count > 1 && (_dragging || Math.Abs(x - _pressX) >= 4);

    private float DragPosition(int x)
        => Math.Clamp((x - _grabDx - CellRect(0).Left) / CellWidth, 0, _items.Count - 1);

    private void UpdatePointer(Point p)
    {
        int h = Enabled ? HitTest(p) : -1;
        Cursor = h < 0 ? Cursors.Default
            : _items.Count > 1 && CellRect((float)_posA.Value).Contains(p) ? Cursors.SizeWE
            : Cursors.Hand;
        SetHover(h);
    }

    private void SetHover(int h)
    {
        if (h == _hover) return;
        _hover = h;
        _hoverA.Set(0);
        if (h >= 0) _hoverA.To(1);
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_pressedCell >= 0) return;
        SetHover(-1);
        Cursor = Cursors.Default;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || !Enabled) return;

        int i = HitTest(e.Location);
        if (i < 0) return;

        Focus();
        float shown = (float)_posA.Value;
        RectangleF thumb = CellRect(shown);
        _pressedCell = i;
        _pressX = e.X;
        // 过渡动画还在跑时，从屏幕上实际摸到的滑块位置开始。
        _grabDx = e.X - (thumb.Contains(e.Location) ? thumb.Left : CellRect(i).Left);
        _posA.Set(shown);
        _pressA.To(1);
        Capture = true;
    }

    private void SelectIndex(int index, bool notify)
    {
        bool changed = index != _index;
        _index = index;
        if (_pressedCell < 0) _posA.To(index);
        if (changed && notify) SelectionChanged?.Invoke(_items[index].Tag);
    }

    /// <summary>点出来的焦点不画环，只有 Tab 走过来才画。</summary>
    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        _focusA.To(MouseButtons == MouseButtons.None ? 1 : 0);
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        _focusA.To(0);
    }

    /// <summary>方向键换一格，Home / End 跳到两头。</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_items.Count == 0 || _pressedCell >= 0) return;

        int? want = e.KeyCode switch
        {
            Keys.Left or Keys.Up => _index - 1,
            Keys.Right or Keys.Down => _index + 1,
            Keys.Home => 0,
            Keys.End => _items.Count - 1,
            _ => null,
        };
        if (want is not { } index) return;
        e.SuppressKeyPress = true;
        SelectIndex(Math.Clamp(index, 0, _items.Count - 1), true);
    }

    protected override bool IsInputKey(Keys keyData)
        => keyData is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End
           || base.IsInputKey(keyData);

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left || _pressedCell < 0) return;

        int hit = HitTest(e.Location);
        int want = HasDragDistance(e.X) ? (int)Math.Floor(DragPosition(e.X) + 0.5f)
            : hit == _pressedCell ? hit : _index;
        EndPress();
        UpdatePointer(e.Location);
        SelectIndex(want, true);
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture) EndPress();
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        if (Enabled) return;
        EndPress();
        SetHover(-1);
        Cursor = Cursors.Default;
    }

    private void EndPress()
    {
        if (_pressedCell < 0) return;
        _pressedCell = -1;
        _dragging = false;
        _pressA.To(0);
        _posA.To(_index);
        Cursor = Cursors.Default;
        Capture = false;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Theme.PaintBackdrop(g, this);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        RectangleF box = Theme.Inner(this);
        float rad = box.Height / 2f;
        Theme.Glass(g, box, rad, _hover >= 0 ? 0.25f : 0.1f);

        Theme.FocusRing(g, box, rad, (float)_focusA.Value);

        // 悬停底色画在滑块下面，不然滑块经过时会被盖住
        if (_hover >= 0 && _hoverA.Value > 0.01)
        {
            RectangleF hr = CellRect(_hover);
            using GraphicsPath hp = Theme.RoundedRect(hr, hr.Height / 2f);
            using var hb = new SolidBrush(Color.FromArgb((int)(34 * _hoverA.Value), 255, 255, 255));
            g.FillPath(hb, hp);
        }

        float pos = (float)_posA.Value;
        RectangleF sel = CellRect(pos);
        // 按下时那颗胶囊缩一点点，手底下有反应；拖着的时候不缩，不然像被捏住了
        float press = _dragging ? 0f : (float)_pressA.Value;
        if (press > 0.004f) sel.Inflate(-1.2f * press, -1.2f * press);
        if (_items.Count > 0 && sel.Width >= 1 && sel.Height >= 1)
        {
            // 选中那颗是"有颜色的玻璃"：主色渐变打底，再套一层亮边和顶上的反光
            Theme.Shadow(g, sel, sel.Height / 2f, 0.9f - 0.35f * press);
            using (GraphicsPath sp = Theme.RoundedRect(sel, sel.Height / 2f))
            using (var brush = new LinearGradientBrush(RectangleF.Inflate(sel, 1f, 1f),
                       Theme.Mix(Theme.Accent, Color.White, 0.16f),
                       Theme.Mix(Theme.Accent, Color.Black, 0.08f), LinearGradientMode.Vertical))
                g.FillPath(brush, sp);
            Theme.Gloss(g, sel, sel.Height / 2f, 0.4f + 0.25f * press);
        }

        for (int i = 0; i < _items.Count; i++)
        {
            // 滑块盖住多少，文字就有多白——滑动过程中两边的字自然交接
            float cover = 1f - Math.Min(1f, Math.Abs(i - pos));
            Color baseColor = i == _hover ? Theme.Mix(Theme.TextSub, Theme.Text, (float)_hoverA.Value) : Theme.TextSub;
            TextRenderer.DrawText(g, _items[i].Text, Font, Rectangle.Round(CellRect(i)),
                Theme.Mix(baseColor, Color.White, cover),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
                | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }
}
