using System.Globalization;
using System.Text;

namespace WiFiAutoRenew.Core;

public enum LogLevel { Debug, Info, Warn, Error }

public interface IAppLog
{
    void Write(LogLevel level, string message);
}

public static class AppLogExtensions
{
    public static void Debug(this IAppLog log, string message) => log.Write(LogLevel.Debug, message);
    public static void Info(this IAppLog log, string message) => log.Write(LogLevel.Info, message);
    public static void Warn(this IAppLog log, string message) => log.Write(LogLevel.Warn, message);
    public static void Error(this IAppLog log, string message) => log.Write(LogLevel.Error, message);
}

/// <summary>每日一檔的文字 Log。所有訊息都先經過 <see cref="SensitiveDataRedactor"/>。</summary>
public sealed class LogManager(string directory, SensitiveDataRedactor redactor, TimeProvider? time = null) : IAppLog
{
    private const string DateFormat = "yyyy-MM-dd";
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _lock = new();
    private DateOnly _lastPurge;

    public string DirectoryPath => directory;
    public int RetentionDays { get; set; } = 30;
    public bool Verbose { get; set; }

    public void Write(LogLevel level, string message)
    {
        if (level == LogLevel.Debug && !Verbose)
        {
            return;
        }

        var now = _time.GetLocalNow();
        var line = string.Create(CultureInfo.InvariantCulture,
            $"{now:yyyy-MM-dd HH:mm:ss} {level.ToString().ToUpperInvariant()} {redactor.Redact(message)}{Environment.NewLine}");

        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(directory);
                PurgeOncePerDay(DateOnly.FromDateTime(now.DateTime));
                using var stream = new FileStream(PathFor(now), FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                stream.Write(Encoding.UTF8.GetBytes(line));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Log 寫不進去（磁碟滿、檔案被鎖）不應讓常駐程式停止運作。
            }
        }
    }

    /// <summary>由新到舊列出 Log 檔。</summary>
    public IReadOnlyList<string> ListFiles() =>
        Directory.Exists(directory)
            ? Directory.GetFiles(directory, "*.log").Where(f => TryGetDate(f, out _)).OrderDescending(StringComparer.Ordinal).ToArray()
            : [];

    public static string Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    public void Clear() => DeleteWhere(_ => true);

    public void Purge()
    {
        var oldest = DateOnly.FromDateTime(_time.GetLocalNow().DateTime).AddDays(-RetentionDays);
        DeleteWhere(date => date < oldest);
    }

    private string PathFor(DateTimeOffset now) =>
        Path.Combine(directory, now.ToString(DateFormat, CultureInfo.InvariantCulture) + ".log");

    private void PurgeOncePerDay(DateOnly today)
    {
        if (_lastPurge != today)
        {
            _lastPurge = today;
            Purge();
        }
    }

    private void DeleteWhere(Func<DateOnly, bool> predicate)
    {
        lock (_lock)
        {
            foreach (var file in ListFiles())
            {
                if (!TryGetDate(file, out var date) || !predicate(date))
                {
                    continue;
                }

                try
                {
                    File.Delete(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 檔案被其他程式開啟時略過，下次清理再處理。
                }
            }
        }
    }

    private static bool TryGetDate(string path, out DateOnly date) =>
        DateOnly.TryParseExact(Path.GetFileNameWithoutExtension(path), DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
}
