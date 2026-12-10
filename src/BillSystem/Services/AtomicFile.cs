using System.Text;

namespace BillSystem.Services;

/// <summary>
/// 原子写文件：先写入同目录临时文件再替换目标，并对 Windows 下安全软件/索引器导致的瞬时占用做短重试。
/// </summary>
internal static class AtomicFile
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    public static void WriteAllText(string path, string content, string? backupPath = null)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        string tmp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tmp, content, Utf8NoBom);

            if (!string.IsNullOrEmpty(backupPath) && File.Exists(path))
            {
                try { File.Copy(path, backupPath, overwrite: true); }
                catch { /* 备份失败不阻断保存 */ }
            }

            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    File.Move(tmp, path, overwrite: true);
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 3)
                {
                    Thread.Sleep(25 * (attempt + 1));
                }
            }
        }
        finally
        {
            try
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }
            catch
            {
                // 临时文件清不掉就算了
            }
        }
    }
}