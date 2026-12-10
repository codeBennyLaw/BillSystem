using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Text;
using BillSystem.Models;
using BillSystem.Services;
using BillSystem.Shared;

namespace BillSystem.UI;

/// <summary>
/// 液态玻璃卸载窗口（由 Windows“已安装的应用”或 <c>BillSystem.exe --uninstall</c> 启动）。
/// 默认保留 <c>data\</c> 目录下的历史电量与配置，防止误删多年用电记录。
/// </summary>
internal sealed class UninstallForm : Form, Theme.IBackdropHost
{
    private const int W = 460;
    private const int H = 300;
    private const int Pad = 18;

    private readonly string _installDir;
    private readonly UiLabel _title = new();
    private readonly UiLabel _sub = new();
    private readonly UiLabel _pathLabel = new();
    private readonly UiToggle _tglRemoveData = new("同时删除历史电量数据与配置（不可恢复）");
    private readonly UiProgress _progress = new() { Visible = false };
    private readonly UiLabel _status = new();
    private readonly UiButton _btnUninstall = new("卸载", BtnKind.Primary);
    private readonly UiButton _btnCancel = new("取消");
    private Bitmap? _backdrop;
    private bool _running;

    public UninstallForm()
    {
        _installDir = InstallLocator.CurrentAppDir();

        Text = "卸载宿舍电费助手";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        MinimizeBox = false;
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.FontBase;
        DoubleBuffered = true;
        ClientSize = new Size(W, H);
        Theme.ApplyDarkChrome(this);

        BuildUi();
        Fade.In(this);
    }

    public Bitmap BackdropImage => _backdrop ??= BuildBackdrop();

    private Bitmap BuildBackdrop()
    {
        var bmp = new Bitmap(Theme.Backdrop(new Size(W, H)));
        using Graphics g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Theme.Glass(g, new RectangleF(Pad, 74, W - Pad * 2, 148), 14f, 0.08f, 1.05f, shadow: false);
        return bmp;
    }

    private void BuildUi()
    {
        _title.Font = Theme.FontTitle;
        _title.Text = $"卸载宿舍电费助手 {AppVersion.Current}";
        _title.SetBounds(Pad + 4, 18, W - Pad * 2, 28);
        Controls.Add(_title);

        _sub.Font = Theme.FontSmall;
        _sub.ForeColor = Theme.TextSub;
        _sub.Text = "将移除程序文件、快捷方式和系统注册记录";
        _sub.SetBounds(Pad + 4, 46, W - Pad * 2, 18);
        Controls.Add(_sub);

        var dirCap = new UiLabel { Text = "安装目录", Font = Theme.FontSmall, ForeColor = Theme.TextDim };
        dirCap.SetBounds(Pad + 14, 88, W - Pad * 2 - 28, 18);
        Controls.Add(dirCap);

        _pathLabel.Font = Theme.FontSmall;
        _pathLabel.ForeColor = Theme.Text;
        _pathLabel.PathEllipsis = true;
        _pathLabel.Text = _installDir;
        _pathLabel.SetBounds(Pad + 14, 108, W - Pad * 2 - 28, 22);
        Controls.Add(_pathLabel);

        _tglRemoveData.SetSilently(false);
        _tglRemoveData.SetBounds(Pad + 14, 140, W - Pad * 2 - 28, 28);
        Controls.Add(_tglRemoveData);

        _progress.SetBounds(Pad + 14, 178, W - Pad * 2 - 28, 14);
        Controls.Add(_progress);

        _status.Font = Theme.FontSmall;
        _status.ForeColor = Theme.TextSub;
        _status.Text = "提示：不勾选上方开关时，将完整保留 data 目录中的历史数据";
        _status.SetBounds(Pad + 14, 196, W - Pad * 2 - 28, 20);
        Controls.Add(_status);

        _btnUninstall.SetBounds(W - Pad - 94, H - 52, 94, 34);
        _btnUninstall.Click += async (_, _) => await RunUninstallAsync();
        Controls.Add(_btnUninstall);

        _btnCancel.SetBounds(_btnUninstall.Left - 10 - 84, H - 52, 84, 34);
        _btnCancel.Click += (_, _) => Close();
        Controls.Add(_btnCancel);
    }

    private async Task RunUninstallAsync()
    {
        if (_running) return;
        _running = true;
        _btnUninstall.Enabled = false;
        _btnCancel.Enabled = false;
        _tglRemoveData.Enabled = false;
        _progress.Visible = true;
        _progress.Value = 0.15;
        _status.Say("正在关闭运行中的宿舍电费助手…", Theme.Accent);

        bool removeData = _tglRemoveData.Checked;
        try
        {
            await Task.Run(() => ExecuteUninstall(_installDir, removeData, progress =>
            {
                if (!IsDisposed && IsHandleCreated)
                    BeginInvoke(() => _progress.Value = progress);
            }));

            _progress.Value = 1.0;
            _status.Say(removeData ? "卸载已完成，历史数据已一并清理" : "卸载已完成，已保留 data 目录中的历史数据", Theme.Good);
            await Task.Delay(500);
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            _running = false;
            _btnUninstall.Enabled = true;
            _btnCancel.Enabled = true;
            _tglRemoveData.Enabled = true;
            _status.Say($"卸载出错：{ex.Message}", Theme.Bad);
        }
    }

    public static int RunSilent()
    {
        try
        {
            ExecuteUninstall(InstallLocator.CurrentAppDir(), removeData: false, null);
            return 0;
        }
        catch
        {
            return 1;
        }
    }

    internal static void ExecuteUninstall(string installDir, bool removeData, Action<double>? report)
    {
        StopOtherInstances();
        report?.Invoke(0.40);

        ShortcutHelper.RemoveAppShortcuts();
        report?.Invoke(0.60);

        InstallLocator.RemoveInstallMetadata();
        report?.Invoke(0.80);

        ScheduleCleanupScript(installDir, removeData);
        report?.Invoke(1.0);
    }

    private static void StopOtherInstances()
    {
        InstanceBridge.SignalShutdown();
        int myPid = Environment.ProcessId;
        var deadline = DateTime.UtcNow.AddSeconds(4);

        while (DateTime.UtcNow < deadline)
        {
            Process[] others = Process.GetProcessesByName("BillSystem")
                .Where(p => p.Id != myPid)
                .ToArray();
            foreach (Process p in others) p.Dispose();
            if (others.Length == 0) return;
            Thread.Sleep(150);
        }

        foreach (Process p in Process.GetProcessesByName("BillSystem"))
        {
            try
            {
                if (p.Id != myPid) p.Kill(entireProcessTree: true);
            }
            catch { }
            finally { p.Dispose(); }
        }
    }

    private static void ScheduleCleanupScript(string installDir, bool removeData)
    {
        string norm = InstallLocator.NormalizeDir(installDir);
        string? root = Path.GetPathRoot(norm);
        if (string.IsNullOrWhiteSpace(norm)
            || string.Equals(norm, root, StringComparison.OrdinalIgnoreCase)
            || !Directory.Exists(norm))
            return;

        string scriptPath = Path.Combine(Path.GetTempPath(), $"billsystem-uninstall-{Environment.ProcessId}.cmd");
        var sb = new StringBuilder();
        sb.AppendLine("@echo off");
        sb.AppendLine("chcp 65001 >nul");
        sb.AppendLine("ping 127.0.0.1 -n 3 >nul");

        if (removeData)
        {
            sb.AppendLine($"rmdir /s /q \"{norm}\" >nul 2>&1");
        }
        else
        {
            // 保留 data 目录，仅移除安装目录下的程序文件与非 data 子目录
            sb.AppendLine($"for %%F in (\"{norm}\\*\") do del /f /q \"%%F\" >nul 2>&1");
            sb.AppendLine($"for /d %%D in (\"{norm}\\*\") do if /i not \"%%~nxD\"==\"data\" rmdir /s /q \"%%D\" >nul 2>&1");
        }

        sb.AppendLine($"del /f /q \"{scriptPath}\" >nul 2>&1");
        File.WriteAllText(scriptPath, sb.ToString(), new UTF8Encoding(false));

        Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{scriptPath}\"")
        {
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            UseShellExecute = false,
        });
    }

    protected override void OnPaintBackground(PaintEventArgs e)
        => e.Graphics.DrawImageUnscaled(BackdropImage, 0, 0);

    protected override void Dispose(bool disposing)
    {
        if (disposing) _backdrop?.Dispose();
        base.Dispose(disposing);
    }
}