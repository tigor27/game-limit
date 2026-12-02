using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using Microsoft.Extensions.Logging;

namespace GameTimeLimiter;

public class FileLoggerProvider : ILoggerProvider
{
    private readonly string _path;
    private readonly object _writeLock = new();
    private readonly ConcurrentDictionary<string, FileLogger> _loggers = new();

    public FileLoggerProvider(string path)
    {
        _path = path;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    }

    public ILogger CreateLogger(string categoryName) =>
        _loggers.GetOrAdd(categoryName, name => new FileLogger(name, _path, _writeLock));

    public void Dispose() => _loggers.Clear();

    private class FileLogger : ILogger
    {
        private readonly string _category;
        private readonly string _path;
        private readonly object _writeLock;

        public FileLogger(string category, string path, object writeLock)
        {
            _category = category;
            _path = path;
            _writeLock = writeLock;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{logLevel}] {_category}: {formatter(state, exception)}";
            if (exception != null) line += Environment.NewLine + exception;

            lock (_writeLock)
            {
                try
                {
                    File.AppendAllText(_path, line + Environment.NewLine);
                }
                catch
                {
                    // best effort logging only
                }
            }
        }
    }
}
