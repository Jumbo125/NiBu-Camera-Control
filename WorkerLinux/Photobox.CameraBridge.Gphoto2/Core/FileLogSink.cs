using System;
using System.IO;

namespace Photobox.CameraBridge.Gphoto2.Core;

/// <summary>
/// net8.0-native Kopie von Worker/Photobox.CameraBridge/Core/FileLogSink.cs (gleiche 5-MB-
/// Rotation mit einem Backup ".1", siehe WorkerLinux/plan.md Abschnitt 0 + Worker-CLAUDE.md
/// Abschnitt "Log-Rotation" für die Begründung der Größenbegrenzung).
/// </summary>
public sealed class FileLogSink : IDisposable
{
    private const long MaxSizeBytes = 5 * 1024 * 1024; // 5 MB

    private readonly object _lock = new object();
    private readonly RingLogger _logger;
    private StreamWriter _writer = null!;
    private bool _disposed;

    public string LogPath { get; }

    public FileLogSink(RingLogger logger, string logPath)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        if (string.IsNullOrWhiteSpace(logPath)) throw new ArgumentNullException(nameof(logPath));

        LogPath = logPath;

        try
        {
            var dir = Path.GetDirectoryName(LogPath);
            if (!string.IsNullOrWhiteSpace(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
        }
        catch { /* best effort */ }

        try
        {
            var fi = new FileInfo(LogPath);
            if (fi.Exists && fi.Length >= MaxSizeBytes)
                RotateFile();
        }
        catch { /* best effort */ }

        OpenWriter();

        WriteRaw($"\n===== START {DateTime.Now:yyyy-MM-dd HH:mm:ss} =====");

        _logger.EntryAppended += OnEntry;
    }

    private void OpenWriter()
    {
        _writer = new StreamWriter(new FileStream(LogPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        {
            AutoFlush = true
        };
    }

    private void RotateFile()
    {
        var backupPath = LogPath + ".1";
        try { if (File.Exists(backupPath)) File.Delete(backupPath); } catch { }
        try { File.Move(LogPath, backupPath); } catch { }
    }

    private void RotateIfOversized()
    {
        long len;
        try { len = _writer.BaseStream.Length; } catch { return; }
        if (len < MaxSizeBytes) return;

        try { _writer.Dispose(); } catch { }

        RotateFile();

        try
        {
            OpenWriter();
            WriteRaw($"===== LOG ROTATED {DateTime.Now:yyyy-MM-dd HH:mm:ss} (older entries in {Path.GetFileName(LogPath)}.1) =====");
        }
        catch { /* best effort */ }
    }

    private void OnEntry(DateTime ts, string level, string msg, Exception? ex)
    {
        if (_disposed) return;

        try
        {
            lock (_lock)
            {
                _writer.WriteLine($"{ts:yyyy-MM-dd HH:mm:ss.fff} [{level}] {msg}");

                if (ex != null)
                    _writer.WriteLine(ex.ToString());

                RotateIfOversized();
            }
        }
        catch
        {
            // Never crash the app because file logging failed.
        }
    }

    private void WriteRaw(string line)
    {
        try
        {
            lock (_lock)
            {
                _writer.WriteLine(line);
            }
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { _logger.EntryAppended -= OnEntry; } catch { }

        WriteRaw($"===== END {DateTime.Now:yyyy-MM-dd HH:mm:ss} =====");

        try { _writer?.Dispose(); } catch { }
    }
}
