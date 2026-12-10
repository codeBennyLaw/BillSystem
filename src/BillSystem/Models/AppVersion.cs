using System.Reflection;

namespace BillSystem.Models;

/// <summary>
/// 语义化版本（<c>x.y.z</c>）解析与比较。
/// 2.0.0 起统一采用三段版本号、弃用 <c>vx.y</c> 前缀格式；解析时向后兼容历史 Release 的 <c>v1.0</c> / <c>v1.2</c> 标签。
/// </summary>
public readonly struct SemVer : IComparable<SemVer>, IEquatable<SemVer>
{
    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }
    public string PreRelease { get; }

    public SemVer(int major, int minor, int patch, string preRelease = "")
    {
        Major = major;
        Minor = minor;
        Patch = patch;
        PreRelease = preRelease ?? "";
    }

    public bool IsPreRelease => PreRelease.Length > 0;

    public string Normalized => IsPreRelease
        ? $"{Major}.{Minor}.{Patch}-{PreRelease}"
        : $"{Major}.{Minor}.{Patch}";

    public int CompareTo(SemVer other)
    {
        int c = Major.CompareTo(other.Major);
        if (c != 0) return c;
        c = Minor.CompareTo(other.Minor);
        if (c != 0) return c;
        c = Patch.CompareTo(other.Patch);
        if (c != 0) return c;

        // 正式版高于同号预发布版（2.0.0 > 2.0.0-rc.1）
        if (!IsPreRelease && !other.IsPreRelease) return 0;
        if (!IsPreRelease) return 1;
        if (!other.IsPreRelease) return -1;

        string[] a = PreRelease.Split('.');
        string[] b = other.PreRelease.Split('.');
        int n = Math.Min(a.Length, b.Length);
        for (int i = 0; i < n; i++)
        {
            bool ai = int.TryParse(a[i], out int an);
            bool bi = int.TryParse(b[i], out int bn);
            c = ai && bi ? an.CompareTo(bn)
                : ai ? -1
                : bi ? 1
                : string.CompareOrdinal(a[i], b[i]);
            if (c != 0) return c;
        }

        return a.Length.CompareTo(b.Length);
    }

    public bool Equals(SemVer other) => CompareTo(other) == 0;
    public override bool Equals(object? obj) => obj is SemVer other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch, PreRelease);
    public override string ToString() => Normalized;

    public static bool operator >(SemVer a, SemVer b) => a.CompareTo(b) > 0;
    public static bool operator <(SemVer a, SemVer b) => a.CompareTo(b) < 0;
    public static bool operator >=(SemVer a, SemVer b) => a.CompareTo(b) >= 0;
    public static bool operator <=(SemVer a, SemVer b) => a.CompareTo(b) <= 0;
    public static bool operator ==(SemVer a, SemVer b) => a.Equals(b);
    public static bool operator !=(SemVer a, SemVer b) => !a.Equals(b);
}

public static class AppVersion
{
    public const string FallbackVersion = "2.0.0";

    private static string? _current;

    /// <summary>当前程序集的三段版本号（不含 v 前缀与构建元数据），例如 <c>2.0.0</c>。</summary>
    public static string Current => _current ??= ReadAssemblyVersion(typeof(AppVersion).Assembly);

    internal static string ReadAssemblyVersion(Assembly assembly)
    {
        string? info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (TryParse(info, out SemVer parsed))
            return parsed.Normalized;

        Version? v = assembly.GetName().Version;
        if (v is not null && (v.Major > 0 || v.Minor > 0 || v.Build > 0))
            return new SemVer(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build)).Normalized;

        return FallbackVersion;
    }

    /// <summary>
    /// 解析版本号：标准格式 <c>x.y.z</c>（可带 <c>-prerelease</c> 与 <c>+build</c>），
    /// 同时兼容历史标签 <c>v1.0</c>、<c>v1.2</c>（补齐第三段为 0）。
    /// </summary>
    public static bool TryParse(string? raw, out SemVer version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        string s = raw.Trim();
        if (s.StartsWith('v') || s.StartsWith('V')) s = s[1..];

        int plus = s.IndexOf('+');
        if (plus >= 0) s = s[..plus];

        string pre = "";
        int dash = s.IndexOf('-');
        if (dash >= 0)
        {
            pre = s[(dash + 1)..].Trim();
            s = s[..dash];
        }

        string[] parts = s.Split('.');
        if (parts.Length is < 2 or > 4) return false;

        if (!int.TryParse(parts[0], out int major) || major < 0) return false;
        if (!int.TryParse(parts[1], out int minor) || minor < 0) return false;

        int patch = 0;
        if (parts.Length >= 3 && (!int.TryParse(parts[2], out patch) || patch < 0))
            return false;

        version = new SemVer(major, minor, patch, pre);
        return true;
    }

    /// <summary>将任意合法版本标签规范化为不含 <c>v</c> 前缀的三段形式。</summary>
    public static string Normalize(string? raw) =>
        TryParse(raw, out SemVer v) ? v.Normalized : (raw ?? "").Trim();

    /// <summary><paramref name="candidate"/> 是否严格高于 <paramref name="current"/>。</summary>
    public static bool IsNewer(string? candidate, string? current = null)
    {
        if (!TryParse(candidate, out SemVer next)) return false;
        if (!TryParse(current ?? Current, out SemVer cur)) return false;
        return next > cur;
    }
}