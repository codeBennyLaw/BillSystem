using System.Drawing.Drawing2D;
using BillSystem.Models;
using BillSystem.Shared;
using BillSystem.UI;

namespace BillSystem.Installer;

/// <summary>
/// 液态玻璃安装向导窗口：
/// <list type="bullet">
/// <item>首次安装或旧版绿色包升级：自动检测现有安装目录并优先预填，保留历史数据，支持自定义目录与数据迁移。</item>
/// <item>应用内自动更新（<c>--update</c>）：展示紧凑更新进度，等待旧进程退出后原地替换并自动重启。</item>
/// </list>
/// </summary>
internal sealed class InstallerForm : Form, Theme.IBackdropHost
{
    private const int W = 560;
    private const int Pad = 18;

    private readonly InstallerArgs _args;
    private readonly DetectedInstall? _detected;
    private readonly int _height;

    private readonly UiLabel _title = new();
    private readonly UiLabel _subtitle = new();
    private readonly UiLabel _detectBadge = new();
    private readonly UiText _txtDir = new() { Placeholder = "选择安装目录" };
    private readonly UiButton _btnBrowse = new("浏览…") { Radius = 7f };
    private readonly UiToggle _tglMigrate = new("迁移旧目录的历史电量与配置到新位置");
    private readonly UiLabel _dirHint = new() { Font = Theme.FontSmall, ForeColor = Theme.TextDim };

    private readonly UiToggle _tglDesktop = new("创建桌面快捷方式");
    private readonly UiToggle _tglStartMenu = new("创建开始菜单快捷方式");
    private readonly UiToggle _tglStartup = new("开机自动启动");
    private readonly UiToggle _tglLaunch = new("安装完成后立即启动");

    private readonly UiProgress _progress = new() { Visible = false };
    private readonly UiLabel _status = new();
    private readonly UiButton _btnInstall;
    private readonly UiButton _btnClose = new("取消");

    private readonly List<RectangleF> _cards = new();
    private Bitmap? _backdrop;
    private CancellationTokenSource? _cts;
    private bool _busy;
    private bool _done;

    public InstallerForm(InstallerArgs args)
    {
        _args = args;
        _detected = InstallLocator.DetectExisting(args.InstallDir);
        _height = args.UpdateMode ? 248 : 492;

        bool isUpgrade = _detected is not null;
        _btnInstall = new UiButton(isUpgrade ? "立即升级" : "立即安装", BtnKind.Primary);

        Text = args.UpdateMode
            ? $"更新宿舍电费助手 {AppVersion.Current}"
            : $"宿舍电费助手 {AppVersion.Current} 安装程序";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        MinimizeBox = false;
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.FontBase;
        DoubleBuffered = true;
        ClientSize = new Size(W, _height);
        Theme.ApplyDarkChrome(this);

        if (args.UpdateMode) BuildUpdateLayout();
        else BuildWizardLayout();

        Fade.In(this);

        if (args.UpdateMode)
            Shown += async (_, _) => await StartInstallAsync();
    }

    public Bitmap BackdropImage => _backdrop ??= BuildBackdrop();

    private Bitmap BuildBackdrop()
    {
        var bmp = new Bitmap(Theme.Backdrop(new Size(W, _height)));
        using Graphics g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        // 顶部液态玻璃闪电徽章
        var badge = new RectangleF(Pad + 2, 18, 44, 44);
        Theme.Glass(g, badge, 12f, 0.25f, 1.05f, shadow: true, glow: Theme.Accent);
        Glyphs.DrawBolt(g, new RectangleF(badge.X + 11, badge.Y + 8, 22, 28), Theme.Accent);

        foreach (RectangleF card in _cards)
            Theme.Glass(g, card, 14f, 0.08f, 1.05f, shadow: false);

        using var line = new Pen(Color.FromArgb(26, 255, 255, 255));
        g.DrawLine(line, 0, _height - 62 + 0.5f, W, _height - 62 + 0.5f);
        return bmp;
    }

    private void BuildHeader(string subtitle)
    {
        _title.Font = Theme.FontTitle;
        _title.Text = $"宿舍电费助手 {AppVersion.Current}";
        _title.SetBounds(Pad + 58, 18, W - Pad * 2 - 60, 26);
        Controls.Add(_title);

        _subtitle.Font = Theme.FontSmall;
        _subtitle.ForeColor = Theme.TextSub;
        _subtitle.Text = subtitle;
        _subtitle.SetBounds(Pad + 58, 44, W - Pad * 2 - 60, 18);
        Controls.Add(_subtitle);
    }

    private void BuildUpdateLayout()
    {
        BuildHeader("正在自动更新并保留原有历史电量与配置");

        _cards.Add(new RectangleF(Pad, 80, W - Pad * 2, 92));

        string target = !string.IsNullOrWhiteSpace(_args.InstallDir)
            ? InstallLocator.NormalizeDir(_args.InstallDir)
            : _detected?.Directory ?? InstallLocator.DefaultInstallDir;
        _txtDir.Text = target;

        var dirLabel = new UiLabel
        {
            Text = $"更新目录：{target}",
            Font = Theme.FontSmall,
            ForeColor = Theme.TextSub,
            PathEllipsis = true,
        };
        dirLabel.SetBounds(Pad + 14, 94, W - Pad * 2 - 28, 20);
        Controls.Add(dirLabel);

        _progress.Visible = true;
        _progress.SetBounds(Pad + 14, 122, W - Pad * 2 - 28, 14);
        Controls.Add(_progress);

        _status.Font = Theme.FontSmall;
        _status.ForeColor = Theme.Text;
        _status.Text = "准备更新…";
        _status.SetBounds(Pad + 14, 142, W - Pad * 2 - 28, 20);
        Controls.Add(_status);

        _btnClose.SetBounds(W - Pad - 88, _height - 48, 88, 34);
        _btnClose.Click += (_, _) => CancelOrClose();
        Controls.Add(_btnClose);
    }

    private void BuildWizardLayout()
    {
        BuildHeader("五邑大学宿舍电费监控、历史曲线与扫码充值工具");

        // 卡片 1：安装目录与旧版识别
        var dirCard = new RectangleF(Pad, 80, W - Pad * 2, 138);
        _cards.Add(dirCard);

        var sec1 = new UiLabel { Text = "安装位置", Font = Theme.FontBold, ForeColor = Theme.Accent };
        sec1.SetBounds(Pad + 14, 92, 160, 18);
        Controls.Add(sec1);

        _detectBadge.Font = Theme.FontSmall;
        _detectBadge.SetBounds(Pad + 14, 114, W - Pad * 2 - 28, 20);
        if (_detected is not null)
        {
            _detectBadge.ForeColor = Theme.Good;
            _detectBadge.Text = _detected.HasData
                ? $"已识别现有安装目录（{_detected.Source}），原地升级将完整保留历史电量与配置"
                : $"已识别现有安装目录（{_detected.Source}），默认将原地更新";
        }
        else
        {
            _detectBadge.ForeColor = Theme.TextSub;
            _detectBadge.Text = "默认安装到当前用户目录，无需管理员权限，也可自定义任意路径";
        }
        Controls.Add(_detectBadge);

        _txtDir.Text = !string.IsNullOrWhiteSpace(_args.InstallDir)
            ? InstallLocator.NormalizeDir(_args.InstallDir)
            : _detected?.Directory ?? InstallLocator.DefaultInstallDir;
        _txtDir.SetBounds(Pad + 14, 142, W - Pad * 2 - 28 - 88, 32);
        _txtDir.TextEdited += _ => RefreshDirectoryState();
        Controls.Add(_txtDir);

        _btnBrowse.SetBounds(_txtDir.Right + 8, 142, 80, 32);
        _btnBrowse.Click += (_, _) => BrowseDirectory();
        Controls.Add(_btnBrowse);

        _tglMigrate.SetSilently(true);
        _tglMigrate.SetBounds(Pad + 14, 182, W - Pad * 2 - 28, 28);
        Controls.Add(_tglMigrate);

        _dirHint.SetBounds(Pad + 14, 184, W - Pad * 2 - 28, 22);
        Controls.Add(_dirHint);

        // 卡片 2：安装选项
        var optCard = new RectangleF(Pad, 232, W - Pad * 2, 148);
        _cards.Add(optCard);

        var sec2 = new UiLabel { Text = "安装选项", Font = Theme.FontBold, ForeColor = Theme.Accent };
        sec2.SetBounds(Pad + 14, 244, 160, 18);
        Controls.Add(sec2);

        _tglDesktop.SetSilently(true);
        _tglDesktop.SetBounds(Pad + 14, 268, 240, 28);
        Controls.Add(_tglDesktop);

        _tglStartMenu.SetSilently(true);
        _tglStartMenu.SetBounds(Pad + 266, 268, 240, 28);
        Controls.Add(_tglStartMenu);

        _tglStartup.SetSilently(InstallLocator.IsStartupEnabled());
        _tglStartup.SetBounds(Pad + 14, 304, 240, 28);
        Controls.Add(_tglStartup);

        _tglLaunch.SetSilently(true);
        _tglLaunch.SetBounds(Pad + 266, 304, 240, 28);
        Controls.Add(_tglLaunch);

        var hint = new UiLabel
        {
            Text = "可在 Windows“已安装的应用”中随时卸载，卸载默认保留历史数据",
            Font = Theme.FontSmall,
            ForeColor = Theme.TextDim,
        };
        hint.SetBounds(Pad + 14, 344, W - Pad * 2 - 28, 20);
        Controls.Add(hint);

        // 进度条与状态
        _progress.SetBounds(Pad, 394, W - Pad * 2, 14);
        Controls.Add(_progress);

        _status.Font = Theme.FontSmall;
        _status.ForeColor = Theme.TextSub;
        _status.SetBounds(Pad + 2, 410, W - Pad * 2 - 4, 18);
        Controls.Add(_status);

        // 底部操作栏
        _btnInstall.SetBounds(W - Pad - 104, _height - 48, 104, 34);
        _btnInstall.Click += async (_, _) => await StartInstallAsync();
        Controls.Add(_btnInstall);

        _btnClose.SetBounds(_btnInstall.Left - 10 - 84, _height - 48, 84, 34);
        _btnClose.Click += (_, _) => CancelOrClose();
        Controls.Add(_btnClose);

        RefreshDirectoryState();
    }

    private void RefreshDirectoryState()
    {
        if (_args.UpdateMode) return;
        string current = (_txtDir.Text ?? "").Trim();
        bool showMigrate = _detected is { HasData: true }
                           && current.Length > 0
                           && !InstallLocator.PathsEqual(current, _detected.Directory);
        _tglMigrate.Visible = showMigrate;
        _dirHint.Visible = !showMigrate;

        bool inPlace = _detected is not null && InstallLocator.PathsEqual(current, _detected.Directory);
        _btnInstall.Text = inPlace ? "立即升级" : "立即安装";
        if (!showMigrate)
        {
            _dirHint.Text = inPlace
                ? "原地覆盖程序文件，现有 data 目录中的历史电量与配置保持不变"
                : "历史电量与配置将保存在安装目录下的 data 文件夹中";
        }
    }

    private void BrowseDirectory()
    {
        using var dlg = new FolderBrowserDialog
        {
            Description = "选择宿舍电费助手的安装目录",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
        };

        string cur = (_txtDir.Text ?? "").Trim();
        if (Directory.Exists(cur)) dlg.SelectedPath = cur;

        if (dlg.ShowDialog(this) != DialogResult.OK || string.IsNullOrWhiteSpace(dlg.SelectedPath))
            return;

        string picked = InstallLocator.NormalizeDir(dlg.SelectedPath);
        // 如果用户选了已有 BillSystem 的目录直接用；否则若选了非空父目录，自动拼一层 BillSystem
        if (!File.Exists(Path.Combine(picked, InstallLocator.ExecutableName))
            && !InstallLocator.HasUserData(picked)
            && !Path.GetFileName(picked).Equals("BillSystem", StringComparison.OrdinalIgnoreCase)
            && Directory.EnumerateFileSystemEntries(picked).Any())
        {
            picked = Path.Combine(picked, "BillSystem");
        }

        _txtDir.Text = picked;
        RefreshDirectoryState();
    }

    private async Task StartInstallAsync()
    {
        if (_busy) return;
        if (_done) { Close(); return; }

        string dir = (_txtDir.Text ?? "").Trim();
        if (dir.Length == 0)
        {
            _status.Flash("请先填写或选择安装目录", Theme.Warn, 3000);
            return;
        }

        _busy = true;
        SetInputsEnabled(false);
        _progress.BarColor = Theme.Accent;
        _progress.Visible = true;
        _progress.SetInstant(0.05);
        _status.Say("正在准备安装…", Theme.Accent);
        _cts = new CancellationTokenSource();

        var options = new InstallOptions
        {
            InstallDir = dir,
            LegacySourceDir = _detected?.Directory,
            MigrateLegacyData = !_args.UpdateMode && _tglMigrate.Visible && _tglMigrate.Checked,
            CreateDesktopShortcut = _args.UpdateMode
                ? File.Exists(ShortcutHelper.DesktopShortcutPath)
                : _tglDesktop.Checked,
            CreateStartMenuShortcut = _args.UpdateMode || _tglStartMenu.Checked,
            StartWithWindows = _args.UpdateMode
                ? InstallLocator.IsStartupEnabled()
                : _tglStartup.Checked,
            LaunchAfterInstall = _args.UpdateMode
                ? (_args.Relaunch || !_args.NoLaunch)
                : _tglLaunch.Checked,
            WaitPid = _args.WaitPid,
            PayloadDir = _args.PayloadDir,
        };

        var reporter = new Progress<InstallProgress>(p =>
        {
            if (IsDisposed) return;
            _progress.Value = p.Fraction;
            _status.Say(p.Message, p.Fraction >= 1 ? Theme.Good : Theme.Text);
        });

        try
        {
            await InstallerEngine.InstallAsync(options, reporter, _cts.Token);
            _done = true;
            _busy = false;
            _progress.BarColor = Theme.Good;
            _progress.Value = 1.0;
            _status.Say("安装已完成！", Theme.Good);

            if (_args.UpdateMode)
            {
                await Task.Delay(500);
                Close();
                return;
            }

            _btnInstall.Text = "完成";
            _btnInstall.Enabled = true;
            _btnClose.Visible = false;
        }
        catch (OperationCanceledException)
        {
            _busy = false;
            SetInputsEnabled(true);
            _status.Say("已取消安装", Theme.Warn);
        }
        catch (Exception ex)
        {
            _busy = false;
            SetInputsEnabled(true);
            _progress.BarColor = Theme.Bad;
            _status.Say(ex.Message, Theme.Bad);
            if (_args.UpdateMode)
            {
                _btnClose.Text = "关闭";
                _btnClose.Enabled = true;
            }
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
        }
    }

    private void SetInputsEnabled(bool enabled)
    {
        _txtDir.Enabled = enabled;
        _btnBrowse.Enabled = enabled;
        _tglMigrate.Enabled = enabled;
        _tglDesktop.Enabled = enabled;
        _tglStartMenu.Enabled = enabled;
        _tglStartup.Enabled = enabled;
        _tglLaunch.Enabled = enabled;
        _btnInstall.Enabled = enabled;
        _btnClose.Text = enabled ? "取消" : "中止";
    }

    private void CancelOrClose()
    {
        if (_busy)
        {
            _cts?.Cancel();
            return;
        }
        Close();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape && !_busy)
        {
            Close();
            return true;
        }
        if (keyData == Keys.Enter && !_busy && ActiveControl is not UiText)
        {
            _ = StartInstallAsync();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
        => e.Graphics.DrawImageUnscaled(BackdropImage, 0, 0);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _cts?.Cancel();
            _cts?.Dispose();
            _backdrop?.Dispose();
        }
        base.Dispose(disposing);
    }
}