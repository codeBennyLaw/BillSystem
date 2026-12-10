using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using BillSystem.Models;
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
    public bool LaunchAfterInstall { get; init; } = true;
    public int WaitPid { get; init; }
    public string? PayloadDir { get; init; }
}

internal readonly record struct InstallProgress(double Fraction, string Message);

/// <summary>
/// 安装与原地升级引擎：优雅停止旧实例、保留或迁移历史数据、解压新版本程序、
/// 写入快捷方式与系统卸载注册表，并在完成后启动主程序。
/// </summary>
internal static class InstallerEngine
{
    public const string PayloadResourceName = "BillSystem.Installer.payload.zip";
    private const string ShutdownEventName = @"Local\BillSystem.Shutdown";

    public static bool HasEmbeddedPayload() =>
        Assembly.GetExecutingAssembly().GetManifestResourceInfo(PayloadResourceName) is not null;

    public static async Task InstallAsync(
        InstallOptions opts,
        IProgress<InstallProgress>? progress,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(opts.InstallDir))
            throw new InvalidOperationException("请先选择一个有效的安装目录。");

        string targetDir = InstallLocator.NormalizeDir(opts.InstallDir);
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
        long installedBytes = ExtractPayload(targetDir, opts.PayloadDir, p =>
        {
            double frac = 0.28 + p * 0.56;
            progress?.Report(new InstallProgress(frac, $"正在写入程序文件… {(int)(p * 100)}%"));
        }, ct);

        string exePath = Path.Combine(targetDir, InstallLocator.ExecutableName);
        if (!File.Exists(exePath))
            throw new InvalidOperationException("安装包未包含 BillSystem.exe，请重新下载完整安装包。");

        // 单文件版升级覆盖旧版多文件目录时，清理旧版残留的程序元文件（绝不触碰 data 目录）
        CleanLegacySidecarFiles(targetDir, opts.PayloadDir);

        progress?.Report(new InstallProgress(0.88, "正在注册快捷方式与卸载信息…"));
        if (opts.CreateStartMenuShortcut)
            ShortcutHelper.TryCreate(ShortcutHelper.StartMenuShortcutPath, exePath, targetDir, "宿舍电费助手", exePath);

        if (opts.CreateDesktopShortcut)
            ShortcutHelper.TryCreate(ShortcutHelper.DesktopShortcutPath, exePath, targetDir, "宿舍电费助手", exePath);

        InstallLocator.SetStartup(exePath, opts.StartWithWindows);
        InstallLocator.WriteInstallMetadata(targetDir, AppVersion.Current, installedBytes);

        progress?.Report(new InstallProgress(0.96, opts.LaunchAfterInstall ? "安装完成，正在启动宿舍电费助手…" : "安装完成"));

        if (opts.LaunchAfterInstall)
        {
            try
            {
                Process.Start(new ProcessStartInfo(exePath)
                {
                    UseShellExecute = true,
                    WorkingDirectory = targetDir,
                });
            }
            catch
            {
                // 启动失败不回滚已完成的安装
            }
        }

        progress?.Report(new InstallProgress(1.0, "安装完成"));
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
        try
        {
            using EventWaitHandle ev = EventWaitHandle.OpenExisting(ShutdownEventName);
            ev.Set();
        }
        catch
        {
            // 没有注册该事件的旧版进程或当前未运行
        }

        if (waitPid > 0)
        {
            try
            {
                using Process proc = Process.GetProcessById(waitPid);
                await WaitForExitAsync(proc, 4000, ct).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        var deadline = DateTime.UtcNow.AddSeconds(4);
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            Process[] list = Process.GetProcessesByName("BillSystem");
            int count = list.Length;
            foreach (Process p in list) p.Dispose();
            if (count == 0) return;
            await Task.Delay(150, ct).ConfigureAwait(false);
        }

        foreach (Process p in Process.GetProcessesByName("BillSystem"))
        {
            try
            {
                if (!p.HasExited)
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

    private static long ExtractPayload(
        string targetDir,
        string? payloadDir,
        Action<double>? report,
        CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(payloadDir) && Directory.Exists(payloadDir))
            return CopyDirectoryPayload(payloadDir, targetDir, report, ct);

        using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(PayloadResourceName);
        if (stream is null)
            throw new InvalidOperationException("当前安装程序未内嵌发布包（请通过 publish.bat 打包生成完整安装程序）。");

        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        var entries = archive.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToList();
        long totalBytes = 0;
        string rootPrefix = targetDir.EndsWith(Path.DirectorySeparatorChar)
            ? targetDir
            : targetDir + Path.DirectorySeparatorChar;

        for (int i = 0; i < entries.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            ZipArchiveEntry entry = entries[i];

            string normEntry = entry.FullName.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
            // 绝不覆盖用户 data 目录
            if (normEntry.StartsWith("data" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                continue;

            string destPath = Path.GetFullPath(Path.Combine(targetDir, normEntry));
            if (!destPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                continue;

            string? parent = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

            WriteWithRetry(destPath, () =>
            {
                using Stream src = entry.Open();
                using var dst = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None);
                src.CopyTo(dst);
            });

            totalBytes += entry.Length;
            report?.Invoke((double)(i + 1) / Math.Max(1, entries.Count));
        }

        return totalBytes;
    }

    private static long CopyDirectoryPayload(
        string payloadDir,
        string targetDir,
        Action<double>? report,
        CancellationToken ct)
    {
        string[] files = Directory.GetFiles(payloadDir, "*", SearchOption.AllDirectories);
        long totalBytes = 0;

        for (int i = 0; i < files.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            string src = files[i];
            string rel = Path.GetRelativePath(payloadDir, src);
            if (rel.StartsWith("data" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                continue;

            string dest = Path.Combine(targetDir, rel);
            string? parent = Path.GetDirectoryName(dest);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

            WriteWithRetry(dest, () => File.Copy(src, dest, overwrite: true));
            totalBytes += new FileInfo(dest).Length;
            report?.Invoke((double)(i + 1) / Math.Max(1, files.Length));
        }

        return totalBytes;
    }

    private static void CleanLegacySidecarFiles(string targetDir, string? payloadDir)
    {
        // 如果 payloadDir 模式里本身带了 BillSystem.dll（框架依赖调试包），就不清理
        if (!string.IsNullOrWhiteSpace(payloadDir)
            && File.Exists(Path.Combine(payloadDir, "BillSystem.dll")))
            return;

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

    private static void WriteWithRetry(string path, Action write)
    {
        for (int attempt = 0; attempt < 6; attempt++)
        {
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