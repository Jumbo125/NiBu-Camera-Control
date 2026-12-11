using System;
using System.Collections.Generic;

namespace Photobox.CameraBridge.Gphoto2.Core;

/// <summary>
/// net8.0-native Kopie von Worker/Photobox.CameraBridge/Core/RingLogger.cs (plattformneutral,
/// keine Windows-Abhängigkeiten im Original - siehe WorkerLinux/plan.md Abschnitt 0).
/// </summary>
public sealed class RingLogger
{
    private readonly object _lock = new object();
    private readonly Queue<string> _lines = new Queue<string>();
    private readonly int _capacity;

    public RingLogger(int capacity = 2000) => _capacity = Math.Max(100, capacity);

    public event Action<string>? LineAppended;

    /// <summary>Structured event for log sinks (e.g. file logging) that need the Exception/stack trace.</summary>
    public event Action<DateTime, string, string, Exception?>? EntryAppended;

    public void Info(string msg) => Append("INFO", msg, null);
    public void Warn(string msg) => Append("WARN", msg, null);
    public void Warn(string msg, Exception? ex) => Append("WARN", msg, ex);
    public void Error(string msg, Exception? ex) => Append("ERROR", msg, ex);

    private void Append(string level, string msg, Exception? ex)
    {
        var ts = DateTime.Now;
        var line = $"{ts:HH:mm:ss} [{level}] {msg}" + (ex != null ? $" | {ex.GetType().Name}: {ex.Message}" : "");
        lock (_lock)
        {
            _lines.Enqueue(line);
            while (_lines.Count > _capacity) _lines.Dequeue();
        }
        EntryAppended?.Invoke(ts, level, msg, ex);
        LineAppended?.Invoke(line);
    }

    public string[] Snapshot()
    {
        lock (_lock) return _lines.ToArray();
    }
}
