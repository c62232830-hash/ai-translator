using System.Text;

namespace Translator.App.Services;

/// <summary>Minimal thread-safe file logger: %LOCALAPPDATA%\RealtimeTranslator\logs\app-YYYYMMDD.log.
/// Old logs (older than 14 days) are removed at startup.</summary>
public static class Log
{
    private static readonly object Gate = new();

    public static string LogsDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RealtimeTranslator", "logs");

    public static string CurrentFile => Path.Combine(LogsDirectory, $"app-{DateTime.Now:yyyyMMdd}.log");

    public static void Info(string message) => Write("INFO ", message, null);
    public static void Warn(string message, Exception? ex = null) => Write("WARN ", message, ex);
    public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

    public static void Cleanup(int keepDays = 14)
    {
        try
        {
            if (!Directory.Exists(LogsDirectory)) return;
            foreach (var f in Directory.EnumerateFiles(LogsDirectory, "app-*.log"))
            {
                if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-keepDays)) File.Delete(f);
            }
        }
        catch { /* never fail because of logging */ }
    }

    private static void Write(string level, string message, Exception? ex)
    {
        try
        {
            var sb = new StringBuilder();
            sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append(" [").Append(level).Append("] ")
              .Append("[T").Append(Environment.CurrentManagedThreadId).Append("] ").Append(message);
            if (ex != null) sb.AppendLine().Append(ex);
            sb.AppendLine();
            lock (Gate)
            {
                Directory.CreateDirectory(LogsDirectory);
                File.AppendAllText(CurrentFile, sb.ToString(), Encoding.UTF8);
            }
            System.Diagnostics.Debug.Write(sb.ToString());
        }
        catch { /* never fail because of logging */ }
    }
}
