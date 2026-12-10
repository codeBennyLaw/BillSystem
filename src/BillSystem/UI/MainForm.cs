using BillSystem.Models;
using BillSystem.Services;

namespace BillSystem.UI;

internal sealed class MainForm : Form
{
    private readonly StatCard _cardRemain = new() { Primary = true };
    private readonly StatCard _cardToday = new();
    private readonly StatCard _cardMonth = new();
    private readonly StatCard _cardAvg = new();
    private readonly StatCard _cardLeft = new();
    private readonly ChartControl _chart = new();

    private readonly UiLabel _title = new();
    private readonly UiLabel _room = new();
    private readonly UiLabel _status = new();
    private readonly UiLabel _history = new() { Text = "用电趋势", Font = Theme.FontMid };

    private readonly UiButton _btnRecharge = new("充值", BtnKind.Primary);
    private readonly UiButton _btnSettings = new("设置");
    private readonly UiButton _btnRefresh = new("刷新");
    private readonly UiButton _btnLatest = new("回到最新", BtnKind.Quiet) { Visible = false };
    private readonly Segment _segG = new();

    /// <summary>鼠标停在卡片上时贴出来的那张"折成多少钱"。</summary>
    private readonly CardTip _tip = new();

    /// <summary>每张卡片对应小窗里写什么。没得算（比如只有一条读数）的那张就不摆。</summary>
    private readonly Dictionary<StatCard, (string Title, List<CardTip.Row> Rows)> _tips = new();

    /// <summary>宿舍切换器。只记录一间时不摆（没什么可切的），那时候写一行房间名。</summary>
    private readonly Segment _segDorm = new() { AccessibleName = "宿舍" };

    /// <summary>
    /// 摆的是切换器还是那行房间名。<b>不能拿 <c>_segDorm.Visible</c> 判断</b>：
    /// 窗口还没 Show 出来时，子控件的 Visible 读回来一律是 false，
    /// 那时候排版就会摆错，切换器留在左上角 (0,0) 压着标题。
    /// </summary>
    private bool _manyDorms;

    private AppConfig _cfg;

    /// <summary>正在看哪一间。一间都没加时是 null——图表和卡片照样画得出来，只是没有数。</summary>
    private DormSession? _cur;

    private PollStatus _status0 = new();

    /// <summary>
    /// 只为了把"已更新 · 刚刚"这句话写对：查询是半小时一次的，中间这句话会越来越不准。
    /// 窗口收起来就停，不白转。
    /// </summary>
    private readonly System.Windows.Forms.Timer _ageTick = new() { Interval = 30_000 };

    public event Action? RechargeRequested;
    public event Action? SettingsRequested;
    public event Action? RefreshRequested;

    /// <summary>切换器上点了另一间宿舍。</summary>
    public event Action<DormSession>? DormSwitched;

    public MainForm(AppConfig cfg)
    {
        _cfg = cfg;

        Text = "宿舍电费助手";
        ClientSize = new Size(1080, 700);
        MinimumSize = new Size(780, 620);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.FontBase;
        DoubleBuffered = true;
        Theme.ApplyDarkChrome(this);

        Build();
        Layout1();
        TabOrder();
        RefreshData();

        _ageTick.Tick += (_, _) => ApplyStatusText();
        VisibleChanged += (_, _) =>
        {
            _ageTick.Enabled = Visible;
            // 收窗口时鼠标正停在卡片上的话不会有 MouseLeave，小窗得自己收，不然下次打开还挂着
            _tip.HideTip();
            if (!Visible) return;
            ApplyStatusText();
            RevealCards();
        };
    }

    /// <summary>
    /// 窗口每次露脸时让五张卡片依次浮上来。隐藏着的时候动画会自己跳到终值，不白转。
    /// </summary>
    private void RevealCards()
    {
        StatCard[] cards = Cards;
        for (int i = 0; i < cards.Length; i++) cards[i].Reveal(i * 55);
    }

    /// <summary>
    /// 卡片不进 Tab 环。图表只有能滚动时才接 Tab。
    /// </summary>
    private void TabOrder()
    {
        Control[] order = { _btnRefresh, _btnSettings, _btnRecharge, _segDorm, _btnLatest, _segG };
        for (int i = 0; i < order.Length; i++)
        {
            order[i].TabStop = true;
            order[i].TabIndex = i;
        }
        _chart.TabIndex = order.Length;
    }

    private void Build()
    {
        _title.Font = Theme.FontHeading;
        _title.ForeColor = Theme.Text;
        _title.Text = "用电概览";
        Controls.Add(_title);

        _room.ForeColor = Theme.TextSub;
        Controls.Add(_room);

        _segDorm.Visible = false;
        _segDorm.SelectionChanged += tag =>
        {
            if (tag is DormSession s && !ReferenceEquals(s, _cur)) DormSwitched?.Invoke(s);
        };
        Controls.Add(_segDorm);

        _status.ForeColor = Theme.TextSub;
        _status.Font = Theme.FontSmall;
        _status.TextAlign = ContentAlignment.MiddleRight;
        Controls.Add(_status);

        foreach ((string text, Granularity g) in new[]
                 {
                     ("小时", Granularity.Hour), ("日", Granularity.Day),
                     ("月", Granularity.Month), ("年", Granularity.Year),
                 })
            _segG.Add(text, g);
        _segG.Select(_cfg.Granularity);
        _segG.SelectionChanged += tag =>
        {
            _cfg.Granularity = (Granularity)tag;
            _cfg.Save();
            _chart.ScrollToEnd();
            RefreshData();
        };
        Controls.Add(_segG);
        Controls.Add(_history);

        _btnRefresh.Click += (_, _) => RefreshRequested?.Invoke();
        _btnRecharge.Click += (_, _) =>
        {
            if (_cur is null) SettingsRequested?.Invoke();
            else RechargeRequested?.Invoke();
        };
        _btnSettings.Click += (_, _) => SettingsRequested?.Invoke();
        _btnLatest.Click += (_, _) => _chart.ScrollToEnd();

        foreach (UiButton b in new[] { _btnRefresh, _btnSettings, _btnRecharge, _btnLatest })
            Controls.Add(b);

        foreach (StatCard c in Cards)
        {
            c.Hovered += CardHovered;
            Controls.Add(c);
        }

        _chart.Granularity = _cfg.Granularity;
        _chart.PinnedChanged += pinned => _btnLatest.Visible = !pinned;
        Controls.Add(_chart);

        Controls.Add(_tip);

        Resize += (_, _) => { _tip.HideTip(); Layout1(); Invalidate(true); };
    }

    /// <summary>卡片上那几个度数折成钱：算得出来才贴小窗，贴的时候顺手把它挪到卡片底下。</summary>
    private void CardHovered(StatCard card, bool on)
    {
        if (!on) { _tip.HideTip(); return; }
        if (!_tips.TryGetValue(card, out (string Title, List<CardTip.Row> Rows) t)) { _tip.HideTip(); return; }
        _tip.ShowFor(card, t.Title, t.Rows);
    }

    private static string Money(double kwh) => Fmt.Money(kwh);

    /// <summary>
    /// 出图用：把某张卡片的"折成多少钱"小窗贴出来（没法在离屏渲染里真去悬停）。
    /// 返回小窗本身——<see cref="Control.DrawToBitmap"/> 不认 z 序，出图那边得让它最后再画一遍。
    /// </summary>
    internal Control DevShowTip(int card)
    {
        CardHovered(Cards[Math.Clamp(card, 0, Cards.Length - 1)], true);
        return _tip;
    }

    /// <summary>五张卡片，顺序就是界面上从左到右。拖窗口时每一帧都要遍历它，别每次都新开一个数组。</summary>
    private StatCard[] Cards => _cards ??= new[] { _cardRemain, _cardToday, _cardMonth, _cardAvg, _cardLeft };

    private StatCard[]? _cards;

    /// <summary>拖窗口改大小时整块一起画完再上屏，不然卡片和图表会各自闪一下。</summary>
    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= Interop.Win32.WS_EX_COMPOSITED;
            return cp;
        }
    }

    /// <summary>
    /// 窗口自己也要铺那张柔光底图：只填实色的话，卡片周围会露出一圈明显的接缝。
    /// </summary>
    protected override void OnPaintBackground(PaintEventArgs e)
        => e.Graphics.DrawImageUnscaled(Theme.Backdrop(ClientSize), 0, 0);

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        Layout1();
        Invalidate(true);
    }

    private void Layout1()
    {
        int w = ClientSize.Width, h = ClientSize.Height;
        bool compact = h < LogicalToDeviceUnits(640);
        int pad = LogicalToDeviceUnits(w < LogicalToDeviceUnits(900) ? 16 : 24);
        int gap = LogicalToDeviceUnits(compact ? 8 : 10), right = w - pad;
        int buttonH = LogicalToDeviceUnits(compact ? 34 : 39);
        int buttonY = LogicalToDeviceUnits(compact ? 10 : 17);
        int rechargeW = LogicalToDeviceUnits(104), actionW = LogicalToDeviceUnits(78);
        _btnRecharge.SetBounds(right - rechargeW, buttonY, rechargeW, buttonH);
        _btnSettings.SetBounds(_btnRecharge.Left - gap - actionW, buttonY, actionW, buttonH);
        _btnRefresh.SetBounds(_btnSettings.Left - gap - actionW, buttonY, actionW, buttonH);

        _title.SetBounds(pad + 3, buttonY, LogicalToDeviceUnits(180), buttonH);
        int roomY = LogicalToDeviceUnits(compact ? 46 : 59);
        int roomH = LogicalToDeviceUnits(compact ? 30 : 34);
        int statusW = (w - 2 * pad) / 3;
        _status.SetBounds(right - statusW, roomY, statusW - 4, roomH);
        int roomW = Math.Max(1, w - 2 * pad - statusW - gap);
        if (_manyDorms)
        {
            _segDorm.FitWidth(LogicalToDeviceUnits(78));
            _segDorm.SetBounds(pad, roomY, Math.Min(_segDorm.Width, roomW), roomH);
        }
        else
        {
            _room.SetBounds(pad + 3, roomY, roomW, roomH);
        }

        int cardsY = LogicalToDeviceUnits(compact ? 83 : 102);
        int tileH = LogicalToDeviceUnits(compact ? 64 : 76);
        int heroW = (w - 2 * pad) * 30 / 100;
        _cardRemain.SetBounds(pad, cardsY, heroW, tileH * 2 + gap);
        int left = _cardRemain.Right + gap;
        int tileW = (right - left - gap) / 2;
        int second = left + tileW + gap;
        int lowerY = cardsY + tileH + gap;
        _cardToday.SetBounds(left, cardsY, tileW, tileH);
        _cardMonth.SetBounds(second, cardsY, right - second, tileH);
        _cardAvg.SetBounds(left, lowerY, tileW, tileH);
        _cardLeft.SetBounds(second, lowerY, right - second, tileH);

        int toolbarY = _cardRemain.Bottom + gap;
        int toolbarH = LogicalToDeviceUnits(compact ? 33 : 37);
        int latestW = LogicalToDeviceUnits(96);
        _history.SetBounds(pad + 4, toolbarY, LogicalToDeviceUnits(128), toolbarH);
        _segG.AutoWidth(LogicalToDeviceUnits(58));
        _segG.SetBounds(right - _segG.Width, toolbarY, _segG.Width, toolbarH);
        _btnLatest.SetBounds(_segG.Left - latestW - gap, toolbarY, latestW, toolbarH);

        int chartTop = toolbarY + toolbarH + LogicalToDeviceUnits(4);
        _chart.SetBounds(pad, chartTop, Math.Max(100, w - 2 * pad), Math.Max(80, h - pad - chartTop));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _ageTick.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>宿舍名单变了（加了、删了、刚启动）就整条重摆切换器。</summary>
    public void SetDorms(IReadOnlyList<DormSession> sessions, DormSession? current)
    {
        // 名单没变就一格都不动：每保存一次设置都重排的话，滑块会先弹回第一格再滑回来
        _segDorm.SetItems(sessions.Select(s => (s.Dorm.Short, (object)s)), current);

        bool many = sessions.Count > 1;
        _manyDorms = many;
        _segDorm.Visible = many;
        _room.Visible = !many;
        Bind(current);
    }

    /// <summary>换到某一间。一间都没加时传 null，界面照样立得住，只是没有数。</summary>
    public void Bind(DormSession? s)
    {
        bool switched = !ReferenceEquals(s, _cur);
        _cur = s;
        if (s is not null) _segDorm.Select(s);

        _status0 = s?.Poll.Status ?? new PollStatus();
        _room.Text = s?.Dorm.Label ?? "";

        _tip.HideTip();
        Layout1();
        _chart.ScrollToEnd();
        ApplyStatusText();
        RefreshData();

        // 换了一间就当重新进来一次：卡片再铺一遍，图表也跟着重新长（换粒度是同一套动效）
        if (switched) RevealCards();
        Invalidate(true);
    }

    /// <summary>把整段历史（有上限）交给图表，之后左右滑动都由图表自己管。</summary>
    public void RefreshData()
    {
        Granularity g = _cfg.Granularity;
        DateTime now = DateTime.Now;
        List<Reading> all = _cur?.Readings.Snapshot() ?? new List<Reading>();

        int span = UsageAggregator.DefaultWindow(g);
        DateTime end = UsageAggregator.Step(UsageAggregator.Floor(now, g), g, 1);

        // 从第一条读数画到现在；至少凑够一屏，也别回看到没边（小时粒度尤其容易爆桶数）
        DateTime start = all.Count > 0 ? UsageAggregator.Floor(all[0].SlotTime, g) : UsageAggregator.Step(end, g, -span);
        DateTime oneScreen = UsageAggregator.Step(end, g, -span);
        if (start > oneScreen) start = oneScreen;

        DateTime limit = g switch
        {
            Granularity.Hour => UsageAggregator.Step(end, g, -24 * 90),
            Granularity.Day => UsageAggregator.Step(end, g, -365 * 3),
            Granularity.Month => UsageAggregator.Step(end, g, -12 * 10),
            _ => UsageAggregator.Step(end, g, -40),
        };
        if (start < limit) start = limit;

        _chart.Granularity = g;
        _chart.Span = span;
        _chart.SeriesKey = $"{_cur?.Dorm.Key}|{g}";
        _chart.EmptyText = _cur is null ? "还没有添加宿舍"
            : all.Count == 0 ? "还没有历史数据"
            : "这段时间没有数据";
        _chart.Data = UsageAggregator.Build(all, g, start, end, _cur?.Recharges.Snapshot());

        UpdateCards(UsageAggregator.Summarize(all, now));
    }

    /// <summary>后台查询状态变化时调用（只有正看着的那一间会传进来）。</summary>
    public void UpdateStatus(PollStatus st)
    {
        _status0 = st;
        ApplyStatusText();
        UpdateCards(UsageAggregator.Summarize(_cur?.Readings.Snapshot() ?? new List<Reading>(), DateTime.Now));
    }

    /// <summary>右上角那句状态。单独拎出来是因为"多久之前"要随时间自己走。</summary>
    private void ApplyStatusText()
    {
        PollStatus st = _status0;
        _btnRecharge.Text = _cur is null ? "添加宿舍" : "充值";
        _btnSettings.Visible = _cur is not null;
        _btnRefresh.Visible = _cur is not null;
        _btnRefresh.Enabled = _cur is not null && !st.Busy;
        _btnRefresh.Text = st.Busy ? "刷新中" : "刷新";
        _status.Say(
            _cur is null ? ""
                : st.Error is not null && !st.Busy ? $"刷新失败 · {Fmt.Clip(st.Error, 34)}"
                : st.LastSuccess is { } t ? $"已更新 · {Fmt.Ago(t)}"
                : st.Busy ? "" : "等待首次查询",
            st.Error is not null && !st.Busy ? Theme.Bad : Theme.TextSub);
    }

    private void UpdateCards(Summary s)
    {
        // 只有一条读数时用电量算不出来（要两条相减），那几格写"--"，别摆个 0.00 让人以为没用电
        bool none = !s.UsageKnown;
        _tips.Clear();

        _cardRemain.Title = "剩余电量";
        _cardRemain.Unit = "度";
        // 查询失败右上角已经写明了，这儿照旧写抄表时间——它说明数据停在哪一刻，
        // 换成"上次更新失败"反倒把唯一有用的那个时间盖掉
        _cardRemain.Set(
            s.Remaining is { } rem ? rem.ToString("0.00") : "--",
            s.MeterTime is { } mt ? $"抄表 {mt:MM-dd HH:mm}" : "",
            // 阈值是这一间自己的
            Theme.LevelColor(s.Remaining, _cur?.Dorm.LowThreshold ?? 0));

        _cardToday.Title = "今日用电";
        _cardToday.Unit = "度";
        _cardToday.Set(none ? "--" : s.Today.ToString("0.00"),
            none ? "" : $"昨日 {s.Yesterday:0.00} 度", Theme.Accent);

        _cardMonth.Title = $"{DateTime.Now.Month} 月用电";
        _cardMonth.Unit = "度";
        _cardMonth.Set(none ? "--" : s.ThisMonth.ToString("0.00"),
            s.TotalUsed is { } tu ? $"累计 {tu:0.0} 度" : "", Theme.Accent);

        _cardAvg.Title = "日均用电";
        _cardAvg.Unit = "度";
        _cardAvg.Set(s.AvgDaily is { } avg ? avg.ToString("0.00") : "--",
            s.AvgDaily is null ? "" : $"近 {s.AvgSpanDays:0.0} 天",
            Theme.Text);

        // 鼠标停上去就把度数折成钱：卡片上写多少度，小窗里就一行一行对着写多少钱
        if (!none)
        {
            _tips[_cardToday] = ("今日电费", new List<CardTip.Row>
            {
                new("今日", Money(s.Today)),
                new("昨日", Money(s.Yesterday)),
            });

            var monthRows = new List<CardTip.Row> { new("本月", Money(s.ThisMonth)) };
            if (s.TotalUsed is { } tu2) monthRows.Add(new CardTip.Row("累计", Money(tu2)));
            _tips[_cardMonth] = ($"{DateTime.Now.Month} 月电费", monthRows);
        }

        if (s.AvgDaily is { } avg2)
            _tips[_cardAvg] = ("日均电费", new List<CardTip.Row>
            {
                new("每天", Money(avg2)),
                new($"近 {s.AvgSpanDays:0.0} 天", Money(avg2 * s.AvgSpanDays)),
            });

        _cardLeft.Title = "预计可用";
        // 不到一天就换成小时说：剩 0.4 天不如"9.6 小时"来得有数
        (string leftValue, string leftUnit) = s.DaysLeftParts ?? ("--", "天");
        _cardLeft.Unit = leftUnit;
        _cardLeft.Set(leftValue,
            s.RunOutDate is { } ro ? $"约到 {ro:MM-dd HH:mm}" : "",
            s.DaysLeft is { } d2 ? (d2 <= 3 ? Theme.Bad : d2 <= 7 ? Theme.Warn : Theme.Good) : Theme.TextDim);
    }

    /// <summary>关窗口只是收进托盘，后台还得继续记用电。</summary>
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }

    /// <summary>Esc 跟点右上角那个 × 一样：收进托盘，不退程序。</summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            Hide();
            return true;
        }
        if (keyData is Keys.F5 or (Keys.Control | Keys.R))
        {
            if (_cur is not null && !_status0.Busy) RefreshRequested?.Invoke();
            return true;
        }
        if (keyData == (Keys.Control | Keys.Oemcomma))
        {
            SettingsRequested?.Invoke();
            return true;
        }
        Granularity? pick = keyData switch
        {
            Keys.D1 or Keys.NumPad1 => Granularity.Hour,
            Keys.D2 or Keys.NumPad2 => Granularity.Day,
            Keys.D3 or Keys.NumPad3 => Granularity.Month,
            Keys.D4 or Keys.NumPad4 => Granularity.Year,
            _ => null,
        };
        if (pick is { } g && g != _cfg.Granularity)
        {
            _cfg.Granularity = g;
            _cfg.Save();
            _segG.Select(g);
            _chart.ScrollToEnd();
            RefreshData();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    public void ShowAndFocus()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        BringToFront();
        Activate();
    }

    /// <summary>设置窗口点了保存之后同步过来。</summary>
    public void ApplyConfig(AppConfig cfg)
    {
        _cfg = cfg;
        _segG.Select(cfg.Granularity);
        _tip.HideTip();
        _chart.ScrollToEnd();
        Layout1();
        RefreshData();
    }
}
