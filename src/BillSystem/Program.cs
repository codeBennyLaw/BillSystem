using BillSystem.Dev;
using BillSystem.Installer;
using BillSystem.Models;
using BillSystem.Services;
using BillSystem.UI;

namespace BillSystem;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length > 0 && args[0].Equals("--setup", StringComparison.OrdinalIgnoreCase))
        {
            Environment.ExitCode = InstallerCommand.Run(args[1..]);
            return;
        }

        if (args.Any(a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase)))
        {
            AppConfig.UseSandbox(Sandbox("selftest"));
            Environment.ExitCode = SelfTest.Run();
            return;
        }

        int shot = Array.FindIndex(args, a => a.Equals("--screenshot", StringComparison.OrdinalIgnoreCase));
        if (shot >= 0)
        {
            ApplicationConfiguration.Initialize();
            AppConfig.UseSandbox(Sandbox("devshot"));
            string dir = shot + 1 < args.Length && !args[shot + 1].StartsWith('-')
                ? args[shot + 1]
                : Path.Combine(Path.GetTempPath(), "billsystem-shots");
            Environment.ExitCode = DevShot.Run(dir);
            return;
        }


        if (args.Any(a => a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase)))
        {
            bool quiet = args.Any(a => a.Equals("--silent", StringComparison.OrdinalIgnoreCase));
            if (quiet)
            {
                Environment.ExitCode = UninstallForm.RunSilent();
                return;
            }

            ApplicationConfiguration.Initialize();
            using var dlg = new UninstallForm();
            Application.Run(dlg);
            return;
        }

        bool silent = args.Any(a => a.Equals("--tray", StringComparison.OrdinalIgnoreCase));

        using var mutex = new Mutex(true, InstanceBridge.SingleInstanceMutexName, out bool created);
        if (!created)
        {
            if (!silent && !InstanceBridge.SignalShowMain())
            {
                MessageBox.Show("宿舍电费助手已经在运行了（看任务栏左侧或托盘图标）。", "宿舍电费助手",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            return;
        }

        ApplicationConfiguration.Initialize();

        // 滚轮按鼠标位置派给图表 / 记录列表，不跟着键盘焦点走
        Wheel.Install();

        // 让托盘气泡以"宿舍电费助手"的身份进 Windows 通知中心
        Interop.Win32.SetAppId("BillSystem.WyuElectricity");

        Application.ThreadException += (_, e) => Crash(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Crash(e.ExceptionObject as Exception);

        Application.Run(new TrayContext(silent));
    }

    /// <summary>
    /// 自检 / 出图各用一个空数据目录，摆在 exe 旁边（截图里不会带上用户名），每次跑之前清一遍——
    /// 这两个开关碰不到用户真实的 jsonl 和 config.json。
    /// </summary>
    private static string Sandbox(string what)
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "dev-" + what);
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch
        {
            // 清不掉就接着用，反正里头都是假数据
        }
        return dir;
    }

    private static void Crash(Exception? ex)
    {
        if (ex is null) return;
        try
        {
            Directory.CreateDirectory(AppConfig.DataDir);
            File.AppendAllText(Path.Combine(AppConfig.DataDir, "error.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch
        {
            // 记不下来就算了
        }

        MessageBox.Show($"出错了：{ex.Message}\n\n详细信息写到了 {AppConfig.DataDir}\\error.log",
            "宿舍电费助手", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}
