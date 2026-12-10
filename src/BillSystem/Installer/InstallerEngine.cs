using System.Diagnostics;
using BillSystem.Models;
using BillSystem.Services;
using BillSystem.Shared;

namespace BillSystem.Installer;

internal sealed class InstallOptions
{
    public required string InstallDir { get; init; }
    public string? LegacySourceDir { get; init; }
    public bool MigrateLegacyData { get; init; }
    public bool CreateDesktopShortcut { get; init; } = true;
    public bool CreateStartMenuShortcut { get; init; } = true;
    public bool StartWithWindows { get; init; }
    public int WaitPid { get; init; }
}

internal readonly record struct InstallProgress(double Fraction, string Message);

/// <summary>
/// 使用原生安装程序解包到临时目录的主程序完成安装和升级。
/// </summary>
internal static class InstallerEngine
{
    public static async Task<string> InstallAsync(
        InstallOptions opts,
        IProgress<InstallProgress>? progress,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(opts.InstallDir))
            throw new InvalidOperationException("请先选择一个有效的安装目录。");

        string? sourceExe = Environment.ProcessPath;
        if (!string.Equals(Path.GetFileName(sourceExe), InstallLocator.ExecutableName, StringComparison.OrdinalIgnoreCase)
            || File.Exists(Path.ChangeExtension(sourceExe, ".dll")))
            throw new InvalidOperationException("请运行完整的 BillSystem 安装包。");

        string targetDir = InstallLocator.NormalizeDir(opts.InstallDir);
        string exePath = Path.Combine(targetDir, InstallLocator.ExecutableName);
        ValidateTargetDirectory(targetDir);

        progress?.Report(new InstallProgress(0.08, "正在关闭运行中的宿舍电费助手…"));
        await StopRunningAppAsync(opts.WaitPid, ct).ConfigureAwait(false);

        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(targetDir);

        if (opts.MigrateLegacyData
            && !string.IsNullOrWhiteSpace(opts.LegacySourceDir)
            && !InstallLocator.PathsEqual(opts.LegacySourceDir, targetDir))
        {
            progress?.Report(new InstallProgress(0.20, "正在迁移原有历史电量与配置数据…"));
            MigrateDataDirectory(opts.LegacySourceDir!, targetDir);
        }

        ct.ThrowIfCancellationRequested();
        progress?.Report(new InstallProgress(0.28, "正在写入程序文件…"));
        InstallExecutable(sourceExe!, exePath, ct);

        // 单文件版升级覆盖旧版多文件目录时，清理旧版残留的程序元文件（绝不触碰 data 目录）
        CleanLegacySidecarFiles(targetDir);

        progress?.Report(new InstallProgress(0.88, "正在注册快捷方式与卸载信息…"));
        if (opts.CreateStartMenuShortcut)
            ShortcutHelper.TryCreate(ShortcutHelper.StartMenuShortcutPath, exePath, targetDir, "宿舍电费助手", exePath);

        if (opts.CreateDesktopShortcut)
            ShortcutHelper.TryCreate(ShortcutHelper.DesktopShortcutPath, exePath, targetDir, "宿舍电费助手", exePath);

        InstallLocator.SetStartup(exePath, opts.StartWithWindows);
        InstallLocator.WriteInstallMetadata(targetDir, AppVersion.Current, new FileInfo(exePath).Length);

        progress?.Report(new InstallProgress(1.0, "安装完成"));
        return exePath;
    }

    public static void LaunchApp(string exePath)
    {
        try
        {
            using Process? app = Process.Start(new ProcessStartInfo(exePath)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(exePath)!,
            });
        }
        catch
        {
            // 启动失败不回滚已完成的安装
        }
    }

    private static void ValidateTargetDirectory(string targetDir)
    {
        try
        {
            Directory.CreateDirectory(targetDir);
            string probe = Path.Combine(targetDir, $".install-probe-{Environment.ProcessId}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
        }
        catch (UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                "当前目录需要管理员权限才能写入。建议选择用户目录（如默认路径），或右键以管理员身份运行安装程序。");
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"无法写入目标目录：{ex.Message}", ex);
        }
    }

    private static async Task StopRunningAppAsync(int waitPid, CancellationToken ct)
    {
        InstanceBridge.SignalShutdown();

        if (waitPid > 0 && waitPid != Environment.ProcessId)
        {
            try
            {
                using Process proc = Process.GetProcessById(waitPid);
                if (proc.ProcessName.Equals("BillSystem", StringComparison.OrdinalIgnoreCase))
                    await WaitForExitAsync(proc, 4000, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }
        }

        var deadline = DateTime.UtcNow.AddSeconds(4);
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            Process[] list = Process.GetProcessesByName("BillSystem");
            bool running = false;
            foreach (Process p in list)
            {
                running |= p.Id != Environment.ProcessId;
                p.Dispose();
            }
            if (!running) return;
            await Task.Delay(150, ct).ConfigureAwait(false);
        }

        foreach (Process p in Process.GetProcessesByName("BillSystem"))
        {
            try
            {
                if (p.Id != Environment.ProcessId && !p.HasExited)
                {
                    p.CloseMainWindow();
                    if (!p.WaitForExit(1000))
                        p.Kill(entireProcessTree: true);
                    p.WaitForExit(2000);
                }
            }
            catch
            {
            }
            finally
            {
                p.Dispose();
            }
        }
    }

    private static async Task WaitForExitAsync(Process proc, int maxMs, CancellationToken ct)
    {
        using var timeoutCts = new CancellationTokenSource(maxMs);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        try
        {
            await proc.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
        }
    }

    private static void MigrateDataDirectory(string legacyRoot, string targetRoot)
    {
        string srcData = Path.Combine(legacyRoot, "data");
        if (!Directory.Exists(srcData)) return;

        string dstData = Path.Combine(targetRoot, "data");
        Directory.CreateDirectory(dstData);

        foreach (string file in Directory.EnumerateFiles(srcData, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(srcData, file);
            string dest = Path.Combine(dstData, rel);
            string? parent = Path.GetDirectoryName(dest);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

            // 不覆盖目标目录中已存在的数据文件，保护用户数据
            if (!File.Exists(dest))
                File.Copy(file, dest, overwrite: false);
        }
    }

    private static void InstallExecutable(string sourceExe, string targetExe, CancellationToken ct)
    {
        if (InstallLocator.PathsEqual(sourceExe, targetExe)) return;
        string staged = $"{targetExe}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(sourceExe, staged);
            ct.ThrowIfCancellationRequested();
            WriteWithRetry(() => File.Move(staged, targetExe, overwrite: true), ct);
        }
        finally
        {
            try { File.Delete(staged); } catch { }
        }
    }

    private static void CleanLegacySidecarFiles(string targetDir)
    {
        string[] legacyFiles =
        {
            "BillSystem.dll",
            "BillSystem.deps.json",
            "BillSystem.runtimeconfig.json",
            "BillSystem.pdb",
        };

        foreach (string name in legacyFiles)
        {
            string p = Path.Combine(targetDir, name);
            if (!File.Exists(p)) continue;
            try { File.Delete(p); } catch { }
        }
    }

    private static void WriteWithRetry(Action write, CancellationToken ct)
    {
        for (int attempt = 0; attempt < 6; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                write();
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 5)
            {
                Thread.Sleep(180 * (attempt + 1));
            }
        }
    }
}
