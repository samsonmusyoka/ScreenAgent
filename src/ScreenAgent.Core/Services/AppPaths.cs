using System.Text;
using System.Text.Json;
using ScreenAgent.Core.Models;

namespace ScreenAgent.Core.Services;

public sealed class AppPaths
{
    public string RootDirectory { get; }
    public string LogsDirectory => Path.Combine(RootDirectory, "logs");
    public string ModelsDirectory => Path.Combine(RootDirectory, "models");
    public string SettingsFile => Path.Combine(RootDirectory, "settings.json");
    public string JobsFile => Path.Combine(RootDirectory, "jobs.json");
    public string ScreenshotsDirectory => Path.Combine(RootDirectory, "screenshots");

    public AppPaths(string? rootDirectory = null)
    {
        RootDirectory = rootDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ScreenAgent");
    }

    public void EnsureCreated()
    {
        Directory.CreateDirectory(RootDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(ModelsDirectory);
        Directory.CreateDirectory(ScreenshotsDirectory);
    }
}

public sealed class LogService : IDisposable
{
    public const long MaxBytesPerDay = 10 * 1024 * 1024;

    private readonly string _logDirectory;
    private readonly object _gate = new();
    private DateOnly _currentDay;
    private long _currentSize;
    private bool _capWarningLogged;

    public event Action<LogEntry>? EntryAdded;

    public LogService(string logDirectory)
    {
        _logDirectory = logDirectory;
        Directory.CreateDirectory(_logDirectory);
    }

    public string CurrentLogFile
    {
        get
        {
            var now = DateTimeOffset.Now;
            return Path.Combine(_logDirectory, $"{now:yyyy-MM-dd}.log");
        }
    }

    public void Info(string message, string category = "app") => Write(new LogEntry { Level = LogLevels.Info, Category = category, Message = message });
    public void Warn(string message, string category = "app") => Write(new LogEntry { Level = LogLevels.Warn, Category = category, Message = message });
    public void Error(string message, string category = "app") => Write(new LogEntry { Level = LogLevels.Error, Category = category, Message = message });

    public void Action(string actionType, bool success, string? error, string? observedState, long durationMs, string message, string category = "action")
    {
        Write(new LogEntry
        {
            Level = LogLevels.Action,
            Category = category,
            ActionType = actionType,
            Success = success,
            Error = error,
            ObservedState = observedState,
            DurationMs = durationMs,
            Message = message
        });
    }

    public void Write(LogEntry entry)
    {
        if (entry.TimestampUtc == default) entry.TimestampUtc = DateTimeOffset.UtcNow;
        EntryAdded?.Invoke(entry);

        try
        {
            lock (_gate)
            {
                Directory.CreateDirectory(_logDirectory);
                var today = DateOnly.FromDateTime(DateTime.Now);
                var file = Path.Combine(_logDirectory, $"{today:yyyy-MM-dd}.log");
                if (today != _currentDay)
                {
                    _currentDay = today;
                    _currentSize = File.Exists(file) ? new FileInfo(file).Length : 0;
                    _capWarningLogged = false;
                }

                var line = JsonSerializer.Serialize(entry, ActionJson.Options) + Environment.NewLine;
                var bytes = Encoding.UTF8.GetByteCount(line);
                if (_currentSize + bytes > MaxBytesPerDay)
                {
                    if (!_capWarningLogged)
                    {
                        _capWarningLogged = true;
                        EntryAdded?.Invoke(new LogEntry
                        {
                            Level = LogLevels.Warn,
                            Category = "log",
                            Message = $"Daily log cap of {MaxBytesPerDay / (1024 * 1024)} MB reached; further entries are shown in the UI only."
                        });
                    }
                    return;
                }

                File.AppendAllText(file, line, Encoding.UTF8);
                _currentSize += bytes;
            }
        }
        catch
        {
            // Logging must never take the app down.
        }
    }

    public void Dispose()
    {
        // Nothing to dispose; kept for symmetry with the runtime container.
    }
}
