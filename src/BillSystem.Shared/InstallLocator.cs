using System.Diagnostics;
using Microsoft.Win32;

namespace BillSystem.Shared;

/// <summary>识别到的旧版或现有安装目录。</summary>
internal sealed record DetectedInstall(string Directory, string Source, bool HasData);

/// <summary>
/// 安装目录定位与元数据注册表读写。
/// 优先兼容旧版绿色压缩包用户（无注册表安装记录），依次从安装记录、运行中进程、开机自启项、
/// 快捷方式目标与常见目录探测已有安装位置。
/// </summary>
internal static class InstallLocator
{
    public const string AppRegistryPath = @"Software\BillSystem";
    public const string UninstallRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\BillSystem";
    public const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string RunValueName = "BillSystem";
    public const string ExecutableName = "BillSystem.exe";
    public const string RepoUrl = "https://github.com/codeBennyLaw/BillSystem";

    public static string DefaultInstallDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BillSystem");

    /// <summary>按优先级检测本地已有的 BillSystem 安装目录。</summary>
    public static DetectedInstall? DetectExisting(string? preferredDir = null)
    {
        if (TryAccept(preferredDir, "指定目录") is { } explicitHit)
            return explicitHit;

        if (TryAccept(ReadRegString(Registry.CurrentUser, AppRegistryPath, "InstallDir"), "安装记录") is { } regHit)
            return regHit;

        if (TryAccept(ReadRegString(Registry.CurrentUser, AppRegistryPath, "LastRunDir"), "最近运行目录") is { } lastHit)
            return lastHit;

        if (TryAccept(ReadRegString(Registry.CurrentUser, UninstallRegistryPath, "InstallLocation"), "卸载项记录") is { } uninstHit)
            return uninstHit;

        if (TryAccept(ReadRegString(Registry.LocalMachine, UninstallRegistryPath, "InstallLocation"), "系统安装记录") is { } lmHit)
            return lmHit;

        if (DetectFromRunningProcess() is { } procHit)
            return procHit;

        string? runCmd = ReadRegString(Registry.CurrentUser, RunRegistryPath, RunValueName);
        string? runExe = ParseExecutablePathFromCommand(runCmd);
        if (runExe is not null && TryAccept(Path.GetDirectoryName(runExe), "开机自启项") is { } runHit)
            return runHit;

        foreach (string lnk in ShortcutHelper.CandidateShortcutPaths())
        {
            string? target = ShortcutHelper.TryResolveTarget(lnk);
            if (target is null) continue;
            if (!Path.GetFileName(target).Equals(ExecutableName, StringComparison.OrdinalIgnoreCase)) continue;
            if (TryAccept(Path.GetDirectoryName(target), "现有快捷方式") is { } lnkHit)
                return lnkHit;
        }

        foreach (string dir in CommonCandidateDirs())
        {
            if (TryAccept(dir, "默认安装位置") is { } commonHit)
                return commonHit;
        }

        return null;
    }

    /// <summary>主程序当前运行目录（去除末尾分隔符）。</summary>
    public static string CurrentAppDir() => NormalizeDir(AppContext.BaseDirectory);

    public static bool HasUserData(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return false;
        string dataDir = Path.Combine(dir, "data");
        if (!Directory.Exists(dataDir)) return false;
        if (File.Exists(Path.Combine(dataDir, "config.json"))) return true;
        try
        {
            return Directory.EnumerateFiles(dataDir, "*.jsonl").Any();
        }
        catch
        {
            return false;
        }
    }

    /// <summary>从带引号或不带引号的命令行中提取可执行文件路径。</summary>
    public static string? ParseExecutablePathFromCommand(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return null;
        string s = commandLine.Trim();
        if (s.StartsWith('"'))
        {
            int end = s.IndexOf('"', 1);
            if (end > 1) return s[1..end].Trim();
            return null;
        }

        int exeIdx = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exeIdx > 0)
            return s[..(exeIdx + 4)].Trim();

        int space = s.IndexOf(' ');
        return (space > 0 ? s[..space] : s).Trim();
    }

    public static string NormalizeDir(string path)
    {
        string full = Path.GetFullPath(path.Trim());
        string? root = Path.GetPathRoot(full);
        if (root is not null && string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            return full;
        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public static bool PathsEqual(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        try
        {
            return string.Equals(NormalizeDir(a), NormalizeDir(b), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }

    public static bool IsStartupEnabled()
    {
        string? v = ReadRegString(Registry.CurrentUser, RunRegistryPath, RunValueName);
        return !string.IsNullOrWhiteSpace(v);
    }

    public static void SetStartup(string exePath, bool enabled)
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, true);
        if (key is null) return;
        if (enabled) key.SetValue(RunValueName, $"\"{exePath}\" --tray");
        else key.DeleteValue(RunValueName, false);
    }

    /// <summary>写入安装记录与 Windows“已安装的应用”卸载项。</summary>
    public static void WriteInstallMetadata(string installDir, string version, long installedBytes = 0)
    {
        string normDir = NormalizeDir(installDir);
        string exePath = Path.Combine(normDir, ExecutableName);

        using (RegistryKey appKey = Registry.CurrentUser.CreateSubKey(AppRegistryPath))
        {
            appKey.SetValue("InstallDir", normDir);
            appKey.SetValue("Version", version);
            appKey.SetValue("UpdatedAt", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        }

        using (RegistryKey uninstKey = Registry.CurrentUser.CreateSubKey(UninstallRegistryPath))
        {
            uninstKey.SetValue("DisplayName", "宿舍电费助手");
            uninstKey.SetValue("DisplayVersion", version);
            uninstKey.SetValue("Publisher", "codeBennyLaw");
            uninstKey.SetValue("InstallLocation", normDir);
            uninstKey.SetValue("DisplayIcon", exePath);
            uninstKey.SetValue("UninstallString", $"\"{exePath}\" --uninstall");
            uninstKey.SetValue("QuietUninstallString", $"\"{exePath}\" --uninstall --silent");
            uninstKey.SetValue("URLInfoAbout", RepoUrl);
            uninstKey.SetValue("NoModify", 1, RegistryValueKind.DWord);
            uninstKey.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            if (installedBytes > 0)
                uninstKey.SetValue("EstimatedSize", (int)Math.Max(1, installedBytes / 1024), RegistryValueKind.DWord);
        }
    }

    /// <summary>卸载时清理注册表安装记录、卸载项及开机自启项。</summary>
    public static void RemoveInstallMetadata()
    {
        try
        {
            using RegistryKey? run = Registry.CurrentUser.OpenSubKey(RunRegistryPath, true);
            run?.DeleteValue(RunValueName, false);
        }
        catch { }

        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallRegistryPath, false); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(AppRegistryPath, false); } catch { }
    }

    private static DetectedInstall? DetectFromRunningProcess()
    {
        int myPid = Environment.ProcessId;
        try
        {
            foreach (Process p in Process.GetProcessesByName("BillSystem"))
            {
                try
                {
                    if (p.Id == myPid) continue;
                    string? path = p.MainModule?.FileName;
                    if (string.IsNullOrWhiteSpace(path)) continue;
                    if (TryAccept(Path.GetDirectoryName(path), "正在运行的程序") is { } hit)
                        return hit;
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
        catch
        {
        }
        return null;
    }

    /// <summary>主程序正常启动时记录当前目录，便于后续升级包直接识别便携或自定义位置。</summary>
    public static void RecordLastRunDir()
    {
        try
        {
            string dir = CurrentAppDir();
            if (dir.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase)
                || dir.Contains(@"\obj\", StringComparison.OrdinalIgnoreCase))
                return;

            using RegistryKey appKey = Registry.CurrentUser.CreateSubKey(AppRegistryPath);
            appKey.SetValue("LastRunDir", dir);
        }
        catch
        {
        }
    }

    private static IEnumerable<string> CommonCandidateDirs()
    {
        yield return DefaultInstallDir;
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (!string.IsNullOrWhiteSpace(desktop)) yield return Path.Combine(desktop, "BillSystem");
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(pf)) yield return Path.Combine(pf, "BillSystem");
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrWhiteSpace(pf86)) yield return Path.Combine(pf86, "BillSystem");
    }

    private static DetectedInstall? TryAccept(string? dir, string source)
    {
        if (string.IsNullOrWhiteSpace(dir)) return null;
        string norm;
        try { norm = NormalizeDir(dir); }
        catch { return null; }

        if (!Directory.Exists(norm)) return null;
        if (norm.Contains(@"\obj\", StringComparison.OrdinalIgnoreCase)) return null;

        bool hasExe = File.Exists(Path.Combine(norm, ExecutableName));
        bool hasData = HasUserData(norm);
        if (!hasExe && !hasData) return null;

        return new DetectedInstall(norm, source, hasData);
    }

    private static string? ReadRegString(RegistryKey root, string subKey, string name)
    {
        try
        {
            using RegistryKey? key = root.OpenSubKey(subKey, false);
            return key?.GetValue(name) as string;
        }
        catch
        {
            return null;
        }
    }
}