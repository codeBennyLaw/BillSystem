using BillSystem.Shared;

namespace BillSystem.Installer;

internal sealed record InstallerArgs(
    bool UpdateMode,
    bool SilentMode,
    string? InstallDir,
    int WaitPid,
    bool Relaunch,
    bool NoLaunch);

internal static class InstallerCommand
{
    public static int Run(string[] args)
    {
        InstallerArgs parsed = ParseArgs(args);
        using var setup = new Mutex(false, @"Local\BillSystem.Setup", out bool created);
        if (!created)
        {
            if (!parsed.SilentMode)
                MessageBox.Show("已有安装程序正在运行。", "宿舍电费助手", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 1;
        }

        if (parsed.SilentMode) return RunSilent(parsed);

        ApplicationConfiguration.Initialize();
        using var form = new InstallerForm(parsed);
        Application.Run(form);
        if (form.LaunchPath is { } exePath) InstallerEngine.LaunchApp(exePath);
        return form.Succeeded ? 0 : 1;
    }

    private static int RunSilent(InstallerArgs args)
    {
        try
        {
            DetectedInstall? detected = InstallLocator.DetectExisting(args.InstallDir);
            string targetDir = !string.IsNullOrWhiteSpace(args.InstallDir)
                ? InstallLocator.NormalizeDir(args.InstallDir)
                : detected?.Directory ?? InstallLocator.DefaultInstallDir;

            var options = new InstallOptions
            {
                InstallDir = targetDir,
                LegacySourceDir = detected?.Directory,
                MigrateLegacyData = detected is { HasData: true } && !InstallLocator.PathsEqual(detected.Directory, targetDir),
                CreateDesktopShortcut = !args.UpdateMode,
                CreateStartMenuShortcut = true,
                StartWithWindows = InstallLocator.IsStartupEnabled(),
                WaitPid = args.WaitPid,
            };

            string exePath = InstallerEngine.InstallAsync(options, null, CancellationToken.None).GetAwaiter().GetResult();
            if (args.Relaunch || !args.NoLaunch) InstallerEngine.LaunchApp(exePath);
            return 0;
        }
        catch
        {
            return 1;
        }
    }

    private static InstallerArgs ParseArgs(string[] args)
    {
        bool update = false, silent = false, relaunch = false, noLaunch = false;
        string? installDir = null;
        int waitPid = 0;

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (a.Equals("--update", StringComparison.OrdinalIgnoreCase)) update = true;
            else if (a.Equals("--silent", StringComparison.OrdinalIgnoreCase)) silent = true;
            else if (a.Equals("--relaunch", StringComparison.OrdinalIgnoreCase)) relaunch = true;
            else if (a.Equals("--no-launch", StringComparison.OrdinalIgnoreCase)) noLaunch = true;
            else if (a.Equals("--install-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                installDir = args[++i];
            else if (a.Equals("--wait-pid", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length
                     && int.TryParse(args[++i], out int pid))
                waitPid = pid;
        }

        return new InstallerArgs(update, silent, installDir, waitPid, relaunch, noLaunch);
    }
}
