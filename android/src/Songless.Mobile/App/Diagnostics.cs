using System.Globalization;
using System.Text;
using OpenMusic.Core.Support;

namespace Songless.Mobile.App;

/// <summary>What happened lately, for Settings › About › Diagnostics Log: the newest 600 lines in memory, and in the cache,
/// so a crash leaves what led up to it. Never with tokens or cookies (DiagnosticsLog.swift). Any thread.</summary>
public static class Diagnostics
{
    /// <param name="Earlier">From the run before this one.</param>
    public sealed record Line(int Id, string Text, bool Earlier);

    private const int Limit = 600, FileLimit = 256_000;
    private static readonly object Gate = new();
    private static readonly List<Line> Lines = [];
    private static readonly StringBuilder Waiting = new();
    private static string? _path;
    private static int _next;
    private static bool _writes;

    /// <summary>Called first of all, with the folder for the file; null keeps it in memory.</summary>
    public static void Start(string? folder)
    {
        if (folder is null) return;
        lock (Gate)
        {
            _path = Path.Combine(folder, "diagnostics.log");
            try
            {
                if (File.Exists(_path)) Lines.InsertRange(0, File.ReadLines(_path).TakeLast(200).Select(text => new Line(_next++, text, true)).ToList());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _path = null; }
        }
    }

    /// <summary>The text with anything shaped like a secret taken out, noted.</summary>
    public static string Note(string text)
    {
        text = LogRedaction.Redact(text);
        lock (Gate)
        {
            var line = $"{DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)} {text}";
            Lines.Add(new Line(_next++, line, false));
            if (Lines.Count > Limit) Lines.RemoveRange(0, Lines.Count - Limit);
            if (_path is null) return text;
            Waiting.Append(line).Append('\n');
            if (_writes) return text;
            _writes = true;
        }
        // A burst of lines is written together, off the caller's thread.
        _ = Task.Delay(500).ContinueWith(_ => Flush(), TaskScheduler.Default);
        return text;
    }

    public static void Flush()
    {
        lock (Gate)
        {
            _writes = false;
            if (_path is null || Waiting.Length == 0) return;
            try
            {
                File.AppendAllText(_path, Waiting.ToString());
                // Kept small: past the limit it starts over with what is in memory.
                if (new FileInfo(_path).Length > FileLimit) File.WriteAllLines(_path, Lines.Select(l => l.Text));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            Waiting.Clear();
        }
    }

    public static IReadOnlyList<Line> Snapshot { get { lock (Gate) return [.. Lines]; } }

    /// <summary>All of it, oldest first, for Copy and Share.</summary>
    public static string Text { get { lock (Gate) return string.Join('\n', Lines.Select(l => l.Text)); } }

    public static void Clear()
    {
        lock (Gate)
        {
            Lines.Clear();
            Waiting.Clear();
            try { if (_path is not null) File.Delete(_path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
