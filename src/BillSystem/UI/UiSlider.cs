using System.Drawing.Drawing2D;

namespace BillSystem.UI;

/// <summary>可点击、拖动和用键盘调整的 0–1 滑杆。</summary>
internal sealed class UiSlider : Control
{
    private bool _dragging;
    private float _grabOffset;
    private double _value;

    public UiSlider()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Theme.Bg;
        Cursor = Cursors.Hand;
        Height = 34;
        TabStop = true;
        AccessibleRole = AccessibleRole.Slider;
    }

    public event Action<double>? Changed;
    public double SmallStep { get; set; } = 0.01;

    public double Value
    {
        get => _value;
        set
        {
            _value = Math.Clamp(value, 0, 1);
            Invalidate();
        }
    }

    private const int Inset = 12;
    private float Travel => Math.Max(1, Width - 2 * Inset);
    private float KnobX => Inset + (float)Value * Travel;

    private void SetFromInput(double value)
    {
        Value = value;
        Changed?.Invoke(Value);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (!Enabled || e.Button != MouseButtons.Left) return;
        Focus();
        _dragging = true;
        _grabOffset = Math.Abs(e.X - KnobX) <= Inset ? e.X - KnobX : 0;
        Capture = true;
        Cursor = Cursors.SizeWE;
        SetFromPointer(e.X);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging) SetFromPointer(e.X);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!_dragging || e.Button != MouseButtons.Left) return;
        SetFromPointer(e.X);
        EndDrag();
    }

    private void SetFromPointer(int x) => SetFromInput(x <= 0 ? 0 : x >= Width - 1 ? 1
        : (x - Inset - _grabOffset) / Travel);

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture) EndDrag();
    }

    private void EndDrag()
    {
        if (!_dragging) return;
        _dragging = false;
        Cursor = Cursors.Hand;
        Capture = false;
        Invalidate();
    }

    protected override bool IsInputKey(Keys keyData)
        => keyData is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End
           || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!Enabled || _dragging) return;
        double? next = e.KeyCode switch
        {
            Keys.Left or Keys.Up => Value - SmallStep,
            Keys.Right or Keys.Down => Value + SmallStep,
            Keys.Home => 0,
            Keys.End => 1,
            _ => null,
        };
        if (next is not { } value) return;
        e.SuppressKeyPress = true;
        SetFromInput(value);
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        if (!Enabled) EndDrag();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Theme.PaintBackdrop(g, this);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        float y = Height / 2f;
        var rail = new RectangleF(Inset, y - 3f, Travel, 6f);
        using (GraphicsPath path = Theme.RoundedRect(rail, 3f))
        using (var track = new SolidBrush(Color.FromArgb(Enabled ? 46 : 22, Theme.Text)))
            g.FillPath(track, path);

        Color accent = Enabled ? Theme.Accent : Theme.TextDim;
        if (KnobX > Inset)
        {
            using var ink = new SolidBrush(accent);
            using GraphicsPath path = Theme.RoundedRect(new RectangleF(Inset, rail.Y, KnobX - Inset, rail.Height), 3f);
            g.FillPath(ink, path);
        }

        float radius = _dragging ? 10f : 8f;
        var knob = new RectangleF(KnobX - radius, y - radius, radius * 2, radius * 2);
        using var handle = new LinearGradientBrush(knob, Enabled ? Theme.Text : Theme.TextSub,
            Theme.Mix(accent, Theme.Text, 0.4f), LinearGradientMode.Vertical);
        Theme.Shadow(g, knob, radius, 0.75f);
        g.FillEllipse(handle, knob);
        if (Focused && ShowFocusCues)
            Theme.FocusRing(g, Theme.Inner(this), 9f, 1f);
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new SliderAccessible(this);

    private sealed class SliderAccessible(UiSlider slider) : ControlAccessibleObject(slider)
    {
        public override string? Value
        {
            get => slider.Value.ToString("P0");
            set
            {
                if (slider.Enabled && value is not null && value.EndsWith('%')
                    && double.TryParse(value[..^1], out double percent) && double.IsFinite(percent))
                    slider.SetFromInput(percent / 100);
            }
        }
    }
}
