using System.Drawing.Drawing2D;
using BillSystem.Models;
using BillSystem.Services;
using BillSystem.Shared;

namespace BillSystem.UI;

/// <summary>
/// 设置窗口，分五页：宿舍 / 提醒 / 组件 / 数据 / 关于。所有改动先记在一份配置副本上，
/// 点"保存"才写回真正的配置并立刻生效——窗口留在原来那一页上，接着改接着存。
///
/// 提醒页上只有发件邮箱是几间共用的，<b>什么时候提醒、怎么提醒都是按间配的</b>。
/// 每页的东西都是切页时重新摆的，输入控件本身是常驻字段（切页只从 Controls 里摘下来，
/// 不销毁），填的值一直留着。分组卡画在窗口底图上（见 <see cref="Theme.IBackdropHost"/>），
/// 里面的控件贴的就是这张合成图，接缝才对得上。
/// </summary>
internal sealed class SettingsForm : Form, Theme.IBackdropHost
{
    private const int W = 584;
    private const int ViewHeight = 636;
    private const int CardX = 14;
    private const int CardR = W - CardX - 18;   // 预留滚动条位置
    private const int LabelX = CardX + 14;
    private const int InputX = 148;
    private const int RightX = CardR - 14;
    private const int TestBtnW = 104;
    private const int DelBtnW = 60;
    private const int ContentTop = 65;

    private enum Page
    {
        Dorms,
        Alert,
        Widget,
        Data,
        About,
    }

    private readonly AppConfig _cfg;
    private readonly AppConfig _draft;
    private readonly ElectricityApi _api;
    private readonly TaskbarWidget? _widget;

    /// <summary>按房号取那一间眼下的汇总数字（试邮件里带上）。查不到就是还没数据。</summary>
    private readonly Func<string, Summary?>? _summaryOf;

    private readonly Segment _tabs = new() { AccessibleName = "设置分页" };
    private readonly SettingsViewport _viewport = new();
    private readonly PageCanvas _canvas;
    private readonly UiButton _btnSave = new("保存", BtnKind.Primary);
    private readonly UiButton _btnClose = new("关闭");

    /// <summary>存过之后在按钮栏上留一句"已保存 HH:mm"，不然窗口不关就看不出存没存。</summary>
    private readonly UiLabel _saved = new()
    {
        Font = Theme.FontSmall,
        ForeColor = Theme.Good,
        TextAlign = ContentAlignment.MiddleRight,
    };

    private readonly UiText _newB = new()
        { DigitsOnly = true, MaxLength = 4, Placeholder = "楼栋", TextAlign = HorizontalAlignment.Center };

    private readonly UiText _newR = new()
        { DigitsOnly = true, MaxLength = 5, Placeholder = "房号", TextAlign = HorizontalAlignment.Center };

    private readonly UiButton _btnAddDorm = new("添加", BtnKind.Primary) { Radius = 6f };
    private readonly UiLabel _dormMsg = new();

    private readonly UiSpin _threshold = new() { Minimum = 0, Maximum = 1000, Decimals = 1, Step = 0.5 };
    private readonly UiSpin _daysLeft = new() { Minimum = 0, Maximum = 30, Decimals = 1, Step = 0.5 };
    private readonly UiText _mailFrom = new() { MaxLength = 64, Placeholder = "QQ 邮箱" };
    private readonly UiText _mailCode = new() { PasswordChar = '●', MaxLength = 64, Placeholder = "16 位授权码" };

    /// <summary>提醒页上"配哪一间"的切换器。通知 / 邮件 / 收件人都是跟着它换的。</summary>
    private readonly Segment _segAlertDorm = new() { AccessibleName = "配置哪一间" };

    /// <summary>正在配哪一间（<see cref="Dorm.Key"/>）。那一间被删了就落回第一间。</summary>
    private string _alertKey = "";

    /// <summary>
    /// 两个阈值输入框眼下显示的是哪一间的。<see cref="UiSpin"/> 没有"值变了"的事件，
    /// 所以只能在重摆页面和保存之前主动收一次（<see cref="StoreAlertSpins"/>），
    /// 不然换个宿舍、加个收件人，刚调好的阈值就跟着重摆没了。
    /// </summary>
    private string _spinsKey = "";

    private readonly UiToggle _tglNotify = new("Windows 通知");
    private readonly UiButton _btnNotifyTest = new("测试通知");
    private readonly UiToggle _tglMail = new("邮件提醒");
    private readonly UiButton _btnMailTest = new("测试邮件");
    private readonly UiLabel _mailResult = new();
    private readonly UiText _newMail = new() { MaxLength = 64, Placeholder = "收件邮箱" };
    private readonly UiButton _btnAddMail = new("添加", BtnKind.Primary) { Radius = 6f };

    private readonly UiToggle _tglWidget = new("在任务栏显示剩余电量");
    private readonly UiToggle _tglExtra = new("显示今日用电与日均用电");
    private readonly UiSlider _widgetPosition = new()
    {
        AccessibleName = "组件位置",
        AccessibleDescription = "横向任务栏从左到右，竖向任务栏从上到下。Home 和 End 键可直接贴边。",
    };
    private readonly UiLabel _widgetPositionValue = new() { TextAlign = ContentAlignment.MiddleRight };
    private readonly UiToggle _tglAutoStart = new("开机自动启动");

    private readonly UpdateService _updater = new();
    private readonly UiButton _btnCheckUpdate = new("检查更新", BtnKind.Primary) { Radius = 6f };
    private readonly UiButton _btnCancelUpdate = new("取消下载") { Radius = 6f, Visible = false };
    private readonly UiButton _btnOpenRelease = new("发布页") { Radius = 6f };
    private readonly UiProgress _updateProgress = new() { Visible = false };
    private readonly UiLabel _updateStatus = new()
    {
        Text = "有新版本时会自动下载并安装。",
        Font = Theme.FontSmall,
        ForeColor = Theme.TextSub,
    };
    private readonly UiLabel _updateNotes = new()
    {
        Font = Theme.FontSmall,
        ForeColor = Theme.TextDim,
        Wrap = true,
    };
    private CancellationTokenSource? _updateCts;
    private bool _updating;
    private string _latestReleaseUrl = UpdateService.ReleasesPageUrl;

    /// <summary>切页时只摘不销毁的那些（填过的值、试出来的结果都留着）。</summary>
    private readonly HashSet<Control> _keep = new();

    /// <summary>当前页上摆着的控件，切页时整批收走。</summary>
    private readonly List<Control> _shown = new();

    /// <summary>点"试一条通知"时发出，由托盘那边真的弹一条，用来确认系统通知没被关掉。</summary>
    public event Action<Dorm>? TestNotifyRequested;

    /// <summary>点了保存、配置已经写回去了。外面靠它立刻让新设置生效（窗口还开着）。</summary>
    public event Action? Saved;

    /// <summary>自动下载安装包完成并拉起更新安装程序后发出，通知主程序优雅退出。</summary>
    public event Action? UpdateInstallLaunched;

    /// <summary>每组卡片的位置（画进底图用），以及正在排的那一组从哪儿开始。</summary>
    private readonly List<RectangleF> _cards = new();

    private int _y;
    private int _cardTop = -1;
    private int _barY;
    private Bitmap? _backdrop;

    /// <summary>眼下摆的是哪一页。换页才做那下交接动画，同一页重摆不做。</summary>
    private Page _page = Page.Dorms;

    /// <summary>正在淡的那张交接图。</summary>
    private PageSwap? _swap;

    public SettingsForm(AppConfig cfg, ElectricityApi api, Func<string, Summary?>? summaryOf = null,
        TaskbarWidget? widget = null)
    {
        _cfg = cfg;
        _draft = cfg.Clone();
        _api = api;
        _summaryOf = summaryOf;
        _widget = widget;
        _canvas = new PageCanvas(this);
        _alertKey = _draft.CurrentDorm;

        Text = "设置";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.FontBase;
        DoubleBuffered = true;
        ClientSize = new Size(W, ViewHeight);
        Theme.ApplyDarkChrome(this);

        foreach (Control c in new Control[]
                 {
                     _newB, _newR, _btnAddDorm, _dormMsg,
                     _threshold, _daysLeft, _mailFrom, _mailCode,
                     _segAlertDorm, _tglNotify, _btnNotifyTest,
                     _tglMail, _btnMailTest, _mailResult, _newMail, _btnAddMail,
                     _tglWidget, _tglExtra, _widgetPosition, _widgetPositionValue, _tglAutoStart,
                     _btnCheckUpdate, _btnCancelUpdate, _btnOpenRelease, _updateProgress, _updateStatus, _updateNotes,
                 })
            _keep.Add(c);

        BuildFrame();
        LoadValues();
        WireEvents();
        ShowPage(Page.Dorms);
        Fade.In(this);
    }

    /// <summary>分页条和底部按钮栏是一直在的，只有中间那块跟着页换。</summary>
    private void BuildFrame()
    {
        foreach ((string text, Page p) in new[]
                 {
                     ("宿舍", Page.Dorms), ("提醒", Page.Alert),
                     ("组件", Page.Widget), ("数据", Page.Data), ("关于", Page.About),
                 })
            _tabs.Add(text, p);
        _tabs.SetBounds(CardX, 14, W - CardX * 2, 38);
        _tabs.TabIndex = 0;
        _tabs.SelectionChanged += tag => ShowPage((Page)tag);
        Controls.Add(_tabs);

        _viewport.TabIndex = 1;
        _viewport.Controls.Add(_canvas);
        Controls.Add(_viewport);
        _btnClose.TabIndex = 2;
        _btnSave.TabIndex = 3;
        _btnSave.Click += (_, _) => Apply();
        Controls.Add(_btnSave);

        _btnClose.Click += (_, _) => Close();
        Controls.Add(_btnClose);

        Controls.Add(_saved);
        LayoutFrame();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Rectangle work = Screen.FromControl(this).WorkingArea;
        int available = work.Height - (Height - ClientSize.Height) - 32;
        ClientSize = new Size(W, Math.Min(ViewHeight, Math.Max(240, available)));
        if (StartPosition != FormStartPosition.Manual)
            Top = Math.Clamp(Top, work.Top, Math.Max(work.Top, work.Bottom - Height));
        LayoutFrame();
        FitCanvas(_y);
    }

    /// <summary>保存：值写回真配置、外面立刻跟上，<b>窗口留在当前页</b>。</summary>
    private void Apply()
    {
        if (!SaveValues()) return;

        _saved.Flash($"已保存 {DateTime.Now:HH:mm}", Theme.Good, 3200);
        Saved?.Invoke();
    }

    private void WireEvents()
    {
        // 通知 / 邮件这两个开关是按间存的：拨一下就写进副本，换到另一间才不会丢
        _tglNotify.CheckedChanged += _ =>
        {
            if (AlertDorm is { } d) d.NotifyEnabled = _tglNotify.Checked;
            SyncEnabled();
        };
        _tglMail.CheckedChanged += _ =>
        {
            if (AlertDorm is { } d) d.MailEnabled = _tglMail.Checked;
            SyncEnabled();
        };
        _tglWidget.CheckedChanged += _ =>
        {
            SyncEnabled();
            PreviewWidgetPosition();
        };
        _widgetPosition.Changed += value =>
        {
            _draft.WidgetPosition = value;
            PreviewWidgetPosition();
            ShowWidgetPosition();
        };

        _segAlertDorm.SelectionChanged += tag =>
        {
            if (tag is not string key || key == _alertKey) return;
            _alertKey = key;
            ShowPage(Page.Alert);
        };

        _btnAddDorm.Click += (_, _) => AddDorm();
        _newB.Submitted += AddDorm;
        _newR.Submitted += AddDorm;

        _btnAddMail.Click += (_, _) => AddMail();
        _newMail.Submitted += AddMail;

        _btnNotifyTest.Click += (_, _) =>
        {
            if (AlertDorm is { } d) TestNotifyRequested?.Invoke(d);
        };
        _btnMailTest.Click += async (_, _) => await TestMailAsync();
        _btnCheckUpdate.Click += async (_, _) => await CheckAndUpdateAsync();
        _btnCancelUpdate.Click += (_, _) => _updateCts?.Cancel();
        _btnOpenRelease.Click += (_, _) => UpdateService.OpenUrl(_latestReleaseUrl);
    }

    /// <summary>换页时只重排内容，分页条和保存区留在原位。</summary>
    private void ShowPage(Page p)
    {
        StoreAlertSpins();        // 重摆之前先把阈值收进副本，不然刚调的数就没了
        if (_page == Page.Widget && p != Page.Widget) _widget?.PreviewPosition(null);

        // 留着不销毁的那两条提示（上一页填错的话、上一封试信的结果）别跟着带到新页上
        _dormMsg.Text = "";
        _mailResult.Text = "";

        bool samePage = p == _page;
        bool turning = !samePage && Visible;
        _swap?.Kill();
        _swap = null;
        Bitmap? before = turning ? RenderPage() : null;
        int scroll = samePage ? -_viewport.AutoScrollPosition.Y : 0;
        bool keepPicker = samePage && p == Page.Alert && _draft.Dorms.Count > 1;

        _canvas.SuspendLayout();
        _viewport.SuspendLayout();
        _tabs.Select(p);

        foreach (Control c in _shown)
        {
            if (keepPicker && c == _segAlertDorm) continue;
            _canvas.Controls.Remove(c);
            if (!_keep.Contains(c)) c.Dispose();
        }
        _shown.Clear();
        _cards.Clear();
        _cardTop = -1;
        _y = 0;
        _page = p;

        switch (p)
        {
            case Page.Dorms: BuildDorms(); break;
            case Page.Alert: BuildAlert(); break;
            case Page.Widget: BuildWidget(); break;
            case Page.Data: BuildData(); break;
            default: BuildAbout(); break;
        }

        _y += 6;
        CloseCard();
        FitCanvas(_y);
        SyncEnabled();
        _canvas.ResumeLayout();
        _viewport.ResumeLayout();
        _viewport.AutoScrollPosition = new Point(0, scroll);
        Invalidate(true);

        if (before is not null)
            _swap = PageSwap.Play(this, _viewport.Bounds, before, RenderPage());
    }

    private Bitmap? RenderPage()
    {
        if (_viewport.Width < 1 || _viewport.Height < 1) return null;
        var bmp = new Bitmap(_viewport.Width, _viewport.Height);
        try
        {
            _viewport.DrawToBitmap(bmp, new Rectangle(Point.Empty, bmp.Size));
            return bmp;
        }
        catch
        {
            bmp.Dispose();
            return null;
        }
    }

    private void Put(Control c)
    {
        _shown.Add(c);
        c.TabIndex = _shown.Count;
        if (c.Parent != _canvas) _canvas.Controls.Add(c);
    }

    /// <summary>出图用：切到第几页（0 宿舍 / 1 提醒 / 2 组件 / 3 数据 / 4 关于）。</summary>
    internal void DevShowPage(int index) => ShowPage((Page)Math.Clamp(index, 0, 4));

    private void FitCanvas(int contentHeight)
    {
        _backdrop?.Dispose();
        _backdrop = null;
        _viewport.AutoScrollPosition = Point.Empty;
        int gutter = Math.Max(18, SystemInformation.VerticalScrollBarWidth);
        _canvas.Bounds = new Rectangle(0, 0, W - gutter, Math.Max(contentHeight, _viewport.Height));
        _viewport.AutoScrollMinSize = new Size(0, contentHeight);
    }

    private void LayoutFrame()
    {
        _barY = ClientSize.Height - 56;
        _viewport.SetBounds(0, ContentTop, W, Math.Max(1, _barY - ContentTop));
        _btnSave.SetBounds(W - 20 - 96, _barY + 9, 96, 38);
        _btnClose.SetBounds(_btnSave.Left - 8 - 84, _barY + 9, 84, 38);
        _saved.SetBounds(LabelX, _barY + 15, _btnClose.Left - 12 - LabelX, 24);
    }

    // ---------- 宿舍 ----------

    private void BuildDorms()
    {
        if (_draft.Dorms.Count > 0)
        {
            Section("已添加的宿舍");
            foreach (Dorm d in _draft.Dorms.ToList()) DormRow(d);
        }

        Section("添加宿舍");
        AddDormRow();
    }

    /// <summary>一间一行：房号 + 查一下（真去接口试一次）+ 删除。</summary>
    private void DormRow(Dorm d)
    {
        var name = new UiLabel { Text = d.Label, ForeColor = Theme.Text };
        name.SetBounds(LabelX, _y, 136, 26);
        Put(name);

        var result = new UiLabel
        {
            Text = AlertSummary(d),
            Font = Theme.FontSmall,
            ForeColor = Theme.TextDim,
        };
        result.SetBounds(LabelX + 142, _y + 1, RightX - DelBtnW - 8 - 68 - 8 - LabelX - 142, 24);
        Put(result);

        var del = new UiButton("删除") { Radius = 6f };
        del.SetBounds(RightX - DelBtnW, _y - 3, DelBtnW, 32);
        del.Click += (_, _) => RemoveDorm(d);
        Put(del);

        var test = new UiButton("查询") { Radius = 6f };
        test.SetBounds(del.Left - 8 - 68, _y - 3, 68, 32);
        test.Click += async (_, _) => await TestDormAsync(d, test, result);
        Put(test);

        _y += 36;
    }

    /// <summary>这一间眼下的提醒设置，写在房号后面，不用翻到提醒页去看。</summary>
    private static string AlertSummary(Dorm d)
    {
        var how = new List<string>(2);
        if (d.NotifyEnabled) how.Add("通知");
        if (d.MailEnabled) how.Add($"邮件 {d.MailTo.Count} 个");
        if (how.Count == 0) return "没开提醒";

        // 一行只有 230 像素，写紧一点
        string when = d.LowDaysThreshold > 0
            ? $"低于 {d.LowThreshold:0.##} 度 / {d.LowDaysThreshold:0.##} 天"
            : $"低于 {d.LowThreshold:0.##} 度";
        return $"{when} · {string.Join(" · ", how)}";
    }

    private void AddDormRow()
    {
        var lb = new UiLabel { Text = "楼栋 / 房号", ForeColor = Theme.TextSub };
        lb.SetBounds(LabelX, _y, InputX - LabelX - 8, 26);
        Put(lb);

        _newB.SetBounds(InputX, _y - 2, 76, 30);
        Put(_newB);
        var u1 = new UiLabel { Text = "栋", ForeColor = Theme.TextDim };
        u1.SetBounds(InputX + 82, _y, 20, 26);
        Put(u1);

        _newR.SetBounds(InputX + 106, _y - 2, 88, 30);
        Put(_newR);
        var u2 = new UiLabel { Text = "房间", ForeColor = Theme.TextDim };
        u2.SetBounds(InputX + 200, _y, 40, 26);
        Put(u2);

        _btnAddDorm.SetBounds(RightX - 76, _y - 3, 76, 32);
        Put(_btnAddDorm);
        _y += 36;

        Result(_dormMsg);
    }

    private void AddDorm()
    {
        if (!int.TryParse((_newB.Text ?? "").Trim(), out int b)
            || !int.TryParse((_newR.Text ?? "").Trim(), out int r))
        {
            Warn(_dormMsg, "楼栋和房号都要填");
            return;
        }

        var d = new Dorm(b, r);
        if (!d.Valid)
        {
            Warn(_dormMsg, "这个楼栋或房号不对");
            return;
        }
        if (_draft.Dorms.Any(x => x.Key == d.Key))
        {
            Warn(_dormMsg, "这间已经在名单里了");
            return;
        }

        _draft.Dorms.Add(d);
        if (_draft.CurrentDorm.Length == 0) _draft.CurrentDorm = d.Key;
        _alertKey = d.Key;          // 刚加的这间就是接下来要配提醒的那间
        _newB.Text = "";
        _newR.Text = "";
        BeginInvoke(() => ShowPage(Page.Dorms));
    }

    /// <summary>从名单里去掉一间。<b>它的 jsonl 一个字都不动</b>，要清理到"数据"页里来。</summary>
    private void RemoveDorm(Dorm d)
    {
        _draft.Dorms.RemoveAll(x => x.Key == d.Key);
        if (_draft.CurrentDorm == d.Key)
            _draft.CurrentDorm = _draft.Dorms.Count > 0 ? _draft.Dorms[0].Key : "";
        if (_alertKey == d.Key) _alertKey = _draft.CurrentDorm;
        BeginInvoke(() => ShowPage(Page.Dorms));
    }

    private async Task TestDormAsync(Dorm d, UiButton btn, UiLabel result)
    {
        btn.Enabled = false;
        result.ForeColor = Theme.TextSub;
        result.Text = "查询中…";
        try
        {
            Reading r = await _api.QueryAsync(d.Building, d.Room);
            if (result.IsDisposed) return;
            result.Flash($"剩余 {r.Remaining:0.00} 度 · 抄表 {r.MeterTime:MM-dd HH:mm}", Theme.Good, 6000);
        }
        catch (Exception ex)
        {
            if (result.IsDisposed) return;
            result.Flash(Fmt.Clip(ex.Message, 30), Theme.Bad, 4000);
        }
        finally
        {
            if (!btn.IsDisposed) btn.Enabled = true;
        }
    }

    // ---------- 提醒 ----------

    /// <summary>正在配的那一间。名单空了是 null，那一间被删了就落回第一间。</summary>
    private Dorm? AlertDorm =>
        _draft.Dorms.FirstOrDefault(d => d.Key == _alertKey) ?? _draft.Dorms.FirstOrDefault();

    private void BuildAlert()
    {
        Dorm? d = AlertDorm;
        if (d is null)
        {
            Section("提醒");
            Hint("还没有宿舍");
            MailFromCard();
            return;
        }

        _alertKey = d.Key;
        LoadDormAlert(d);

        Section("触发条件");
        DormPicker(d);
        Row("剩余电量低于", _threshold, "度", 110);
        // 这一项是 0 就不看"还能用几天"
        Row("预计可用不足", _daysLeft, "天", 110);

        Section("提醒方式");
        AddToggle(_tglNotify, _btnNotifyTest);
        AddToggle(_tglMail, _btnMailTest);
        Result(_mailResult);

        foreach (string to in d.MailTo.ToList()) MailRow(d, to);
        AddMailRow();

        MailFromCard();
    }

    /// <summary>发件箱只有一个：一个授权码只对应一个邮箱，几间宿舍都从这儿发出去。</summary>
    private void MailFromCard()
    {
        Section("发件邮箱（几间共用）");
        Row("QQ 邮箱", _mailFrom, null, 250);
        Row("授权码", _mailCode, null, 250);
    }

    /// <summary>配哪一间：两间以上摆切换器，只有一间就写一行房间名。</summary>
    private void DormPicker(Dorm d)
    {
        var label = new UiLabel { Text = "宿舍", ForeColor = Theme.TextSub };
        label.SetBounds(LabelX, _y, InputX - LabelX - 8, 30);
        Put(label);
        if (_draft.Dorms.Count < 2)
        {
            var only = new UiLabel { Text = d.Label, ForeColor = Theme.Text };
            only.SetBounds(InputX, _y, RightX - InputX, 30);
            Put(only);
            _y += 32;
            return;
        }

        // 名单没变就一格都不动：每换一间宿舍这一页都要重摆，清空重来的话滑块会先弹回第一格
        _segAlertDorm.SetItems(_draft.Dorms.Select(x => (x.Short, (object)x.Key)), d.Key);
        _segAlertDorm.FitWidth(84);
        _segAlertDorm.SetBounds(InputX - 4, _y - 2, Math.Min(_segAlertDorm.Width, RightX - InputX + 4), 34);
        Put(_segAlertDorm);
        _y += 38;
    }

    private void LoadDormAlert(Dorm d)
    {
        _threshold.Value = d.LowThreshold;
        _daysLeft.Value = d.LowDaysThreshold;
        _spinsKey = d.Key;
        _tglNotify.SetSilently(d.NotifyEnabled);
        _tglMail.SetSilently(d.MailEnabled);
    }

    /// <summary>
    /// 把两个阈值收回它们属于的那一间：重摆页面前、保存前各收一次
    /// （<see cref="_spinsKey"/> 说了为什么）。
    /// </summary>
    private void StoreAlertSpins()
    {
        if (_draft.Dorms.FirstOrDefault(x => x.Key == _spinsKey) is not { } d) return;

        d.LowThreshold = _threshold.Value;
        d.LowDaysThreshold = _daysLeft.Value;
    }

    private void MailRow(Dorm d, string to)
    {
        var lb = new UiLabel { Text = to, ForeColor = Theme.Text };
        lb.SetBounds(LabelX, _y, RightX - DelBtnW - 12 - LabelX, 26);
        Put(lb);

        var del = new UiButton("删除") { Radius = 6f };
        del.SetBounds(RightX - DelBtnW, _y - 3, DelBtnW, 32);
        del.Click += (_, _) =>
        {
            d.MailTo.RemoveAll(x => string.Equals(x, to, StringComparison.OrdinalIgnoreCase));
            BeginInvoke(() => ShowPage(Page.Alert));
        };
        Put(del);

        _y += 34;
    }

    private void AddMailRow()
    {
        var lb = new UiLabel { Text = "新增收件", ForeColor = Theme.TextSub };
        lb.SetBounds(LabelX, _y, InputX - LabelX - 8, 26);
        Put(lb);

        _newMail.SetBounds(InputX, _y - 2, RightX - 76 - 10 - InputX, 30);
        Put(_newMail);

        _btnAddMail.SetBounds(RightX - 76, _y - 3, 76, 32);
        Put(_btnAddMail);
        _y += 36;
    }

    private void AddMail()
    {
        if (AlertDorm is not { } d) return;

        string s = (_newMail.Text ?? "").Trim();
        if (s.Length == 0) return;

        // 只挡明显不是邮箱的：真的能不能收到，点"试一封邮件"最清楚
        if (s.IndexOf('@') <= 0 || s.IndexOf('.', s.IndexOf('@')) < 0)
        {
            Warn(_mailResult, "这个地址不像邮箱");
            return;
        }
        if (d.MailTo.Any(x => string.Equals(x, s, StringComparison.OrdinalIgnoreCase)))
        {
            Warn(_mailResult, "这个收件人已经有了");
            return;
        }

        d.MailTo.Add(s);
        _newMail.Text = "";
        BeginInvoke(() => ShowPage(Page.Alert));
    }

    /// <summary>拿现在填的发件邮箱和授权码，给正配的这一间真发一封，不用先保存。</summary>
    private async Task TestMailAsync()
    {
        StoreAlertSpins();        // 信里那句"提醒条件"要照眼下调的阈值写
        if (AlertDorm is not { } d) return;

        _btnMailTest.Enabled = false;
        _mailResult.ForeColor = Theme.TextSub;
        _mailResult.Text = "发送中…";

        AppConfig probe = _draft.Clone();
        probe.MailFrom = (_mailFrom.Text ?? "").Trim();
        probe.MailAuthCode = (_mailCode.Text ?? "").Trim();

        try
        {
            await MailAlert.SendTestAsync(probe, d, _summaryOf?.Invoke(d.Key));
            _mailResult.Flash($"已发出 · {d.MailTo.Count} 个收件箱", Theme.Good, 5000);
        }
        catch (Exception ex)
        {
            _mailResult.Flash(Fmt.Clip(ex.Message, 40), Theme.Bad, 5000);
        }
        finally
        {
            _btnMailTest.Enabled = _tglMail.Checked;
        }
    }

    // ---------- 组件 ----------

    private void BuildWidget()
    {
        Section("任务栏组件");
        AddToggle(_tglWidget);
        AddToggle(_tglExtra);

        _widgetPosition.Value = _widget?.PositionFor(_draft) ?? _draft.WidgetPosition ?? 0;
        var label = new UiLabel { Text = "组件位置", ForeColor = Theme.TextSub };
        label.SetBounds(LabelX, _y, InputX - LabelX - 8, 32);
        Put(label);
        _widgetPosition.SetBounds(InputX - 12, _y, RightX - InputX - 58, 32);
        Put(_widgetPosition);
        _widgetPositionValue.SetBounds(RightX - 62, _y, 62, 32);
        Put(_widgetPositionValue);
        _y += 36;
        PreviewWidgetPosition();
        ShowWidgetPosition();

        Section("启动");
        AddToggle(_tglAutoStart);
    }

    private void PreviewWidgetPosition()
        => _widget?.PreviewPosition(_page == Page.Widget && _tglWidget.Checked ? _draft.WidgetPosition : null);

    private void ShowWidgetPosition()
    {
        int travel = _widget?.PlacementTravel ?? 0;
        _widgetPosition.SmallStep = travel > 0 ? 1d / travel : 0.01;
        _widgetPositionValue.Text = travel > 0 ? $"{Math.Round(_widgetPosition.Value * travel):0} px"
            : _widgetPosition.Value.ToString("P0");
    }

    // ---------- 数据 ----------

    private void BuildData()
    {
        Section("没在记录名单里的数据");
        List<DormFiles> orphans = DormFiles.Orphans(_draft);
        if (orphans.Count == 0) Hint("没有多余的记录文件");
        else foreach (DormFiles f in orphans) OrphanRow(f);

        Section("数据目录");
        DirRow();
    }

    private void OrphanRow(DormFiles f)
    {
        var name = new UiLabel { Text = f.Dorm.Label, ForeColor = Theme.Text };
        name.SetBounds(LabelX, _y, 150, 26);
        Put(name);

        var detail = new UiLabel { Text = f.Detail, Font = Theme.FontSmall, ForeColor = Theme.TextDim };
        detail.SetBounds(LabelX + 156, _y + 1, RightX - DelBtnW - 12 - LabelX - 156, 24);
        Put(detail);

        var del = new UiButton("删除") { Radius = 6f };
        del.SetBounds(RightX - DelBtnW, _y - 3, DelBtnW, 32);
        del.Click += (_, _) => DeleteOrphan(f);
        Put(del);

        _y += 34;
    }

    /// <summary>真删文件，删了找不回来，所以先问一句。</summary>
    private void DeleteOrphan(DormFiles f)
    {
        if (MessageBox.Show(this,
                $"删掉 {f.Dorm.Label} 的记录文件？\n{f.Detail}\n删了就找不回来了。",
                "宿舍电费助手", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK)
            return;

        if (!f.TryDelete(out string? err))
            MessageBox.Show(this, $"没删掉：{err}", "宿舍电费助手",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);

        BeginInvoke(() => ShowPage(Page.Data));
    }

    private void DirRow()
    {
        var path = new UiLabel
        {
            Text = AppConfig.DataDir,
            Font = Theme.FontSmall,
            ForeColor = Theme.TextSub,
            PathEllipsis = true,
        };
        path.SetBounds(LabelX, _y, RightX - 76 - 10 - LabelX, 26);
        Put(path);

        var open = new UiButton("打开") { Radius = 6f };
        open.SetBounds(RightX - 76, _y - 3, 76, 32);
        open.Click += (_, _) => DormFiles.OpenDataDir();
        Put(open);

        _y += 36;
    }

    // ---------- 关于 ----------

    private void BuildAbout()
    {
        Section("应用信息");

        var appName = new UiLabel { Text = "宿舍电费助手", Font = Theme.FontMid, ForeColor = Theme.Text };
        appName.SetBounds(LabelX, _y, 260, 24);
        Put(appName);

        var ver = new UiLabel
        {
            Text = $"当前版本 {AppVersion.Current}",
            Font = Theme.FontBold,
            ForeColor = Theme.Accent,
            TextAlign = ContentAlignment.MiddleRight,
        };
        ver.SetBounds(RightX - 160, _y, 160, 24);
        Put(ver);
        _y += 30;

        string installDir = InstallLocator.CurrentAppDir();
        var dirCap = new UiLabel { Text = "安装目录", ForeColor = Theme.TextSub };
        dirCap.SetBounds(LabelX, _y, 76, 26);
        Put(dirCap);

        var dirVal = new UiLabel
        {
            Text = installDir,
            Font = Theme.FontSmall,
            ForeColor = Theme.TextSub,
            PathEllipsis = true,
        };
        dirVal.SetBounds(LabelX + 82, _y, RightX - 76 - 10 - (LabelX + 82), 26);
        Put(dirVal);

        var openDir = new UiButton("打开目录") { Radius = 6f };
        openDir.SetBounds(RightX - 76, _y - 3, 76, 32);
        openDir.Click += (_, _) => OpenFolder(installDir);
        Put(openDir);
        _y += 36;

        Section("版本更新");

        _btnCheckUpdate.SetBounds(LabelX, _y - 2, 114, 32);
        Put(_btnCheckUpdate);

        _btnCancelUpdate.SetBounds(_btnCheckUpdate.Right + 8, _y - 2, 86, 32);
        Put(_btnCancelUpdate);

        _btnOpenRelease.SetBounds(RightX - 76, _y - 2, 76, 32);
        Put(_btnOpenRelease);
        var openRepo = new UiButton("项目主页", BtnKind.Quiet);
        openRepo.SetBounds(_btnOpenRelease.Left - 86, _y - 2, 78, 32);
        openRepo.Click += (_, _) => UpdateService.OpenUrl(InstallLocator.RepoUrl);
        Put(openRepo);
        _y += 38;

        _updateStatus.SetBounds(LabelX, _y, RightX - LabelX, 20);
        Put(_updateStatus);
        _y += 22;

        _updateNotes.TextAlign = ContentAlignment.TopLeft;
        _updateNotes.SetBounds(LabelX, _y, RightX - LabelX, 22);
        Put(_updateNotes);
        _y += 24;

        _updateProgress.SetBounds(LabelX, _y, RightX - LabelX, 12);
        Put(_updateProgress);
        _y += 14;
    }

    private static void OpenFolder(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{dir}\"")
                {
                    UseShellExecute = true,
                });
        }
        catch
        {
        }
    }

    private async Task CheckAndUpdateAsync()
    {
        if (_updating) return;
        _updating = true;
        _updateCts?.Dispose();
        _updateCts = new CancellationTokenSource();
        CancellationToken ct = _updateCts.Token;

        _btnCheckUpdate.Enabled = false;
        _btnCheckUpdate.Text = "检查中…";
        _btnCancelUpdate.Visible = true;
        _updateProgress.BarColor = Theme.Accent;
        _updateProgress.Visible = true;
        _updateProgress.Indeterminate = true;
        _updateStatus.Say("正在连接 GitHub 检查最新版本…", Theme.Accent);

        try
        {
            ReleaseInfo release = await _updater.CheckLatestAsync(ct);
            if (IsDisposed) return;

            _latestReleaseUrl = release.HtmlUrl;

            if (!release.HasUpdate)
            {
                _updateProgress.Indeterminate = false;
                _updateProgress.Visible = false;
                _updateStatus.Say($"已是最新版本（当前 {AppVersion.Current}，线上最新 {release.Version}）", Theme.Good);
                _updateNotes.Say("自动下载最新 .exe 安装包并原地升级，完整保留历史电量与配置。", Theme.TextDim);
                return;
            }

            string summary = SummarizeNotes(release.Body);
            _updateNotes.Say(summary.Length > 0 ? $"新版本 {release.Version} 说明：{summary}" : $"发现新版本 {release.Version}", Theme.TextSub);

            if (release.InstallerAsset is null)
            {
                _updateProgress.Indeterminate = false;
                _updateProgress.Visible = false;
                _updateStatus.Say($"发现新版本 {release.Version}，但暂未提供 .exe 安装包，请点“发布页”查看", Theme.Warn);
                return;
            }

            _btnCheckUpdate.Text = "下载中…";
            _updateProgress.Indeterminate = false;
            _updateProgress.SetInstant(0);
            _updateStatus.Say($"发现新版本 {release.Version}，正在下载 {release.InstallerAsset.Name}…", Theme.Accent);

            var progress = new Progress<DownloadProgress>(p =>
            {
                if (IsDisposed) return;
                if (p.Fraction is { } f)
                {
                    _updateProgress.Value = f;
                    _updateStatus.Say(
                        $"正在下载 {release.Version} · {f * 100:0}%（{FormatBytes(p.BytesReceived)} / {FormatBytes(p.TotalBytes!.Value)}，{FormatSpeed(p.BytesPerSecond)}）",
                        Theme.Accent);
                }
                else
                {
                    _updateProgress.Indeterminate = true;
                    _updateStatus.Say(
                        $"正在下载 {release.Version} · 已接收 {FormatBytes(p.BytesReceived)}（{FormatSpeed(p.BytesPerSecond)}）",
                        Theme.Accent);
                }
            });

            string installerPath = await _updater.DownloadInstallerAsync(release, progress, ct);
            if (IsDisposed) return;

            _updateProgress.Indeterminate = false;
            _updateProgress.Value = 1.0;
            _updateProgress.BarColor = Theme.Good;
            _updateStatus.Say("下载完成并校验通过，正在启动安装程序…", Theme.Good);

            UpdateService.LaunchInstallerForUpdate(installerPath, InstallLocator.CurrentAppDir());
            UpdateInstallLaunched?.Invoke();
            Close();
        }
        catch (OperationCanceledException)
        {
            if (IsDisposed) return;
            _updateProgress.Indeterminate = false;
            _updateProgress.Visible = false;
            _updateStatus.Say("已取消检查或下载", Theme.Warn);
        }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            _updateProgress.Indeterminate = false;
            _updateProgress.Visible = false;
            _updateStatus.Say(Fmt.Clip(ex.Message, 54), Theme.Bad);
        }
        finally
        {
            _updating = false;
            if (!IsDisposed)
            {
                _btnCheckUpdate.Enabled = true;
                _btnCheckUpdate.Text = "检查更新";
                _btnCancelUpdate.Visible = false;
            }
        }
    }

    private static string SummarizeNotes(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "";
        string single = string.Join(" ", body
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim().TrimStart('#', '-', '*', ' '))
            .Where(l => l.Length > 0 && !l.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            .Take(3));
        return Fmt.Clip(single, 110);
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):0.1} MB";
        if (bytes >= 1024) return $"{bytes / 1024.0:0.0} KB";
        return $"{bytes} B";
    }

    private static string FormatSpeed(double bps)
    {
        if (bps >= 1024 * 1024) return $"{bps / (1024.0 * 1024.0):0.1} MB/s";
        if (bps >= 1024) return $"{bps / 1024.0:0} KB/s";
        return $"{bps:0} B/s";
    }

    // ---------- 排版零件 ----------

    private void Section(string title)
    {
        CloseCard();

        var lb = new UiLabel { Text = title, Font = Theme.FontBold, ForeColor = Theme.Text };
        lb.SetBounds(CardX + 12, _y, CardR - CardX - 24, 18);
        Put(lb);

        _y += 24;
        _cardTop = _y;
        _y += 10;                 // 卡内上边距
    }

    /// <summary>把上一组的卡框住：内容排到哪儿，卡就画到哪儿。</summary>
    private void CloseCard()
    {
        if (_cardTop < 0)
        {
            _y += _y == 0 ? 0 : 14;
            return;
        }

        _cards.Add(new RectangleF(CardX, _cardTop, CardR - CardX, _y + 10 - _cardTop));
        _cardTop = -1;
        _y += 10 + 14;            // 卡内下边距 + 两组之间的空隙
    }

    /// <summary>
    /// 一行：标签 + 输入框（+ 单位）。<paramref name="trailing"/> 给了就右对齐摆在同一行末尾。
    /// </summary>
    private void Row(string label, Control input, string? hint, int inputWidth = 120,
        Control? trailing = null)
    {
        var lb = new UiLabel { Text = label, ForeColor = Theme.TextSub };
        lb.SetBounds(LabelX, _y, InputX - LabelX - 8, 26);
        Put(lb);

        // 输入框比这一行的文字高 4 像素，往上挪 2 就跟标签一条中线了
        input.SetBounds(InputX, _y - 2, inputWidth, 30);
        Put(input);

        if (hint is not null)
        {
            var hintLabel = new UiLabel { Text = hint, ForeColor = Theme.TextDim };
            hintLabel.SetBounds(InputX + inputWidth + 10, _y, 72, 26);
            Put(hintLabel);
        }

        if (trailing is not null)
        {
            trailing.SetBounds(RightX - TestBtnW, _y - 3, TestBtnW, 32);
            Put(trailing);
        }

        _y += 36;
    }

    private void AddToggle(UiToggle t, Control? trailing = null)
    {
        int w = trailing is null ? CardR - LabelX - 12 : RightX - TestBtnW - 10 - LabelX;
        t.SetBounds(LabelX, _y, w, 28);
        Put(t);

        if (trailing is not null)
        {
            trailing.SetBounds(RightX - TestBtnW, _y - 2, TestBtnW, 32);
            Put(trailing);
        }

        _y += 32;
    }

    /// <summary>空的时候写一句，别让一张卡里什么都没有。</summary>
    private void Hint(string text)
    {
        var lb = new UiLabel { Text = text, Font = Theme.FontSmall, ForeColor = Theme.TextDim };
        lb.SetBounds(LabelX, _y, RightX - LabelX, 22);
        Put(lb);
        _y += 26;
    }

    /// <summary>"试一下"之后那句结果，挂在上一行下面、跟输入框左对齐。</summary>
    private void Result(UiLabel lb)
    {
        lb.Font = Theme.FontSmall;
        lb.SetBounds(InputX, _y - 7, RightX - InputX, 20);
        Put(lb);
        _y += 16;
    }

    /// <summary>填错时那句话：说完自己淡走，不赖在页面上。</summary>
    private static void Warn(UiLabel lb, string text) => lb.Flash(text, Theme.Warn, 3000);

    // ---------- 底图 / 取值 ----------

    public Bitmap BackdropImage => Theme.Backdrop(ClientSize);

    private Bitmap PageBackdrop => _backdrop ??= BuildBackdrop();

    private Bitmap BuildBackdrop()
    {
        var size = _canvas.Size;
        var bmp = new Bitmap(size.Width, size.Height);
        using Graphics g = Graphics.FromImage(bmp);
        g.Clear(Theme.Bg);
        g.DrawImageUnscaled(BackdropImage, 0, -ContentTop);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        foreach (RectangleF card in _cards) Theme.Glass(g, card, 15f, 0.05f);
        return bmp;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.DrawImageUnscaled(BackdropImage, 0, 0);
        using var line = new Pen(Color.FromArgb(26, 255, 255, 255));
        g.DrawLine(line, 0, _barY + 0.5f, W, _barY + 0.5f);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (_widget is { IsDisposed: false }) _widget.PreviewPosition(null);
            try { _updateCts?.Cancel(); } catch { }
            _updateCts?.Dispose();
            _updater.Dispose();
            _backdrop?.Dispose();
            foreach (Control c in _keep)
                if (c.Parent is null) c.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed class PageCanvas(SettingsForm owner) : Panel, Theme.IBackdropHost
    {
        public Bitmap BackdropImage => owner.PageBackdrop;

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (Width > 0 && Height > 0) e.Graphics.DrawImageUnscaled(BackdropImage, 0, 0);
        }
    }

    private sealed class SettingsViewport : Panel, IWheelScroll
    {
        public SettingsViewport()
        {
            AutoScroll = true;
            BackColor = Color.Transparent;
            TabStop = false;
        }

        public void ScrollByWheel(int delta)
        {
            int max = Math.Max(0, AutoScrollMinSize.Height - ClientSize.Height);
            if (max == 0) return;
            int next = -AutoScrollPosition.Y - (int)Math.Round(delta / 120d * 72);
            AutoScrollPosition = new Point(0, Math.Clamp(next, 0, max));
        }
    }

    /// <summary>关掉的开关下面那些输入框跟着灰掉，免得填了半天不起作用。</summary>
    private void SyncEnabled()
    {
        bool hasDorm = _draft.Dorms.Count > 0;
        _tglNotify.Enabled = hasDorm;
        _tglMail.Enabled = hasDorm;
        _btnNotifyTest.Enabled = hasDorm && _tglNotify.Checked;

        bool mail = hasDorm && _tglMail.Checked;
        _newMail.Enabled = mail;
        _btnAddMail.Enabled = mail;
        _btnMailTest.Enabled = mail;

        bool widget = _tglWidget.Checked;
        _widgetPosition.Enabled = widget;
        _widgetPositionValue.ForeColor = widget ? Theme.TextSub : Theme.TextDim;
        _tglExtra.Enabled = widget;
    }

    private void LoadValues()
    {
        _mailFrom.Text = _draft.MailFrom;
        _mailCode.Text = _draft.MailAuthCode;

        _tglWidget.SetSilently(_draft.ShowWidget);
        _tglExtra.SetSilently(_draft.WidgetShowExtra);
        _tglAutoStart.SetSilently(_draft.StartWithWindows || Startup.IsEnabled());
        if (AlertDorm is { } d) LoadDormAlert(d);
    }

    /// <summary>
    /// 把界面上的值写进副本，再一次性覆盖到真配置。按间存的那几项拨的时候就已经写进副本了，
    /// 两个阈值靠 <see cref="StoreAlertSpins"/> 收。
    /// </summary>
    private bool SaveValues()
    {
        StoreAlertSpins();
        _draft.MailFrom = (_mailFrom.Text ?? "").Trim();
        _draft.MailAuthCode = (_mailCode.Text ?? "").Trim();
        _draft.ShowWidget = _tglWidget.Checked;
        _draft.WidgetShowExtra = _tglExtra.Checked;

        bool wantAutoStart = _tglAutoStart.Checked;
        if (wantAutoStart != Startup.IsEnabled() && !Startup.TrySet(wantAutoStart, out string? err))
            MessageBox.Show(this, $"设置开机自启失败：{err}\n其它设置已经保存。", "宿舍电费助手",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        else
            _draft.StartWithWindows = wantAutoStart;

        _cfg.CopyFrom(_draft);
        _cfg.Save();
        return true;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            Close();
            return true;
        }

        // 回车相当于点保存，但焦点在输入框里时先让它自己收下这一下
        if (keyData == Keys.Enter && ActiveControl is not UiSpin && ActiveControl is not UiText)
        {
            Apply();
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }
}
