using BillSystem.Shared;

namespace BillSystem.Installer;

internal sealed record InstallerArgs(
    bool UpdateMode,
    bool SilentMode,
    string? InstallDir,
    int WaitPid,
    bool Relaunch,
    bool NoLaunch,
    string? PayloadDir);

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        InstallerArgs parsed = ParseArgs(args);

        if (parsed.SilentMode)
        {
            Environment.ExitCode = RunSilent(parsed);
            return;
        }

        ApplicationConfiguration.Initialize();
        using var form = new InstallerForm(parsed);
        Application.Run(form);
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
                LaunchAfterInstall = args.Relaunch || !args.NoLaunch,
                WaitPid = args.WaitPid,
                PayloadDir = args.PayloadDir,
            };

            InstallerEngine.InstallAsync(options, null, CancellationToken.None).GetAwaiter().GetResult();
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
        string? installDir = null, payloadDir = null;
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
            else if (a.Equals("--payload-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                payloadDir = args[++i];
            else if (a.Equals("--wait-pid", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length
                     && int.TryParse(args[++i], out int pid))
                waitPid = pid;
        }

        return new InstallerArgs(update, silent, installDir, waitPid, relaunch, noLaunch, payloadDir);
    }
}