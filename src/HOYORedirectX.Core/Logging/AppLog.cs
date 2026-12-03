using System.Text;
using System.Text.RegularExpressions;

namespace HOYORedirectX.Core.Logging;

/// <summary>
/// Thread-safe, size-capped logger with automatic sensitive token redaction.
/// Never throws to callers.
/// </summary>
public static partial class AppLog
{
    private static readonly object Gate = new();
    private const long MaxBytes = 512 * 1024;
    private const int KeepTailBytes = 256 * 1024;

    private static string? _filePath;

    public static string FilePath
    {
        get
        {
            if (_filePath is not null) return _filePath;
            string dir = AppContext.BaseDirectory.TrimEnd('\\');
            return Path.Combine(dir, AppInfo.LogFile);
        }
    }

    public static void Init(string? directory = null)
    {
        string dir = string.IsNullOrWhiteSpace(directory)
            ? AppContext.BaseDirectory.TrimEnd('\\')
            : directory.TrimEnd('\\');
        _filePath = Path.Combine(dir, AppInfo.LogFile);
    }

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? ex = null)
        => Write("ERR ", ex is null ? message : $"{message}: {Describe(ex)}");

    public static string Describe(Exception ex)
        => $"{ex.GetType().Name}: {ex.Message}";

    /// <summary>
    /// Redacts sensitive query/argument values such as login_auth_ticket before writing to disk.
    /// </summary>
    public static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        return SensitiveTokenRegex().Replace(text, "$1[REDACTED]");
    }

    [GeneratedRegex(@"(login_auth_ticket=|auth_ticket=|access_token=|token=)([^\s""|]+)", RegexOptions.IgnoreCase)]
    private static partial Regex SensitiveTokenRegex();

    private static void Write(string level, string message)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {Redact(message)}\r\n";
        string path = FilePath;

        lock (Gate)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    string? dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                    TrimIfOversized(path);
                    File.AppendAllText(path, line, Encoding.UTF8);
                    return;
                }
                catch (IOException) when (attempt < 2)
                {
                    Thread.Sleep(25 * (attempt + 1));
                }
                catch
                {
                    return;
                }
            }
        }
    }

    private static void TrimIfOversized(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length <= MaxBytes) return;

            byte[] tail = new byte[KeepTailBytes];
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                fs.Seek(-KeepTailBytes, SeekOrigin.End);
                int read = fs.Read(tail, 0, tail.Length);
                int nl = Array.IndexOf(tail, (byte)'\n');
                int start = nl >= 0 && nl + 1 < read ? nl + 1 : 0;
                byte[] trimmed = tail[start..read];
                fs.Close();
                File.WriteAllBytes(path, trimmed);
            }
        }
        catch
        {
            // Ignore trim failures; logging must never crash the app.
        }
    }
}
