using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace PoeAncientsPriceHelper.Campaign;

// One zone change read from the game's Client.txt. AreaId is the internal id ("G4_2_2"), which is
// the same in every client language; Name is the English scene name when the log gives it.
internal sealed record AreaEvent(string AreaId, int Level, string Name, DateTime When);

// Parses the two lines PoE2 writes on every zone change:
//   2026/12/26 20:33:21 14745453 2caa061b [DEBUG Client 23352] Generating level 49 area "G4_2_2" with seed 1075562055
//   2026/12/26 20:33:22 14745968 775ae813 [INFO Client 23352] [SCENE] Set Source [Journey's End]
internal static partial class ClientLogParser
{
    [GeneratedRegex(@"^(\d{4}/\d\d/\d\d \d\d:\d\d:\d\d) \d+ [0-9a-f]+ \[\w+ Client \d+\] Generating level (\d+) area ""([^""]+)""")]
    private static partial Regex GeneratingRx();

    [GeneratedRegex(@"^\S+ \S+ \d+ [0-9a-f]+ \[\w+ Client \d+\] \[SCENE\] Set Source \[(.+)\]\s*$")]
    private static partial Regex SceneRx();

    public static (string AreaId, int Level, DateTime When)? Generating(string line)
    {
        var m = GeneratingRx().Match(line);
        if (!m.Success) return null;
        DateTime.TryParseExact(m.Groups[1].Value, "yyyy/MM/dd HH:mm:ss", null,
            System.Globalization.DateTimeStyles.AssumeLocal, out var when);
        return (m.Groups[3].Value, int.Parse(m.Groups[2].Value), when);
    }

    public static string? Scene(string line)
    {
        var m = SceneRx().Match(line);
        if (!m.Success) return null;
        var name = m.Groups[1].Value.Trim();
        return name is "(null)" or "(unknown)" or "" ? null : name;
    }

    // Feeds lines in order and returns the zone changes they contain. A "Generating" line opens an
    // event; the next scene name (within a few lines) fills in its English name.
    public sealed class Reader
    {
        private (string Id, int Level, DateTime When)? _open;
        private int _since;
        private DateTime _openedAt;

        public AreaEvent? Feed(string line, out AreaEvent? flushed)
        {
            flushed = null;
            if (Generating(line) is { } g)
            {
                if (_open is { } prev) flushed = new AreaEvent(prev.Id, prev.Level, "", prev.When);
                _open = g;
                _since = 0;
                _openedAt = DateTime.UtcNow;
                return null;
            }
            if (_open is not { } o) return null;
            if (Scene(line) is { } name)
            {
                _open = null;
                return new AreaEvent(o.Id, o.Level, name, o.When);
            }
            // No scene name soon after: report the zone by id alone.
            if (++_since > 40)
            {
                _open = null;
                return new AreaEvent(o.Id, o.Level, "", o.When);
            }
            return null;
        }

        // Reports the open zone by id when its scene name has not shown up for a while.
        public AreaEvent? FlushIfStale(TimeSpan age) =>
            _open is not null && DateTime.UtcNow - _openedAt > age ? Flush() : null;

        public AreaEvent? Flush()
        {
            if (_open is not { } o) return null;
            _open = null;
            return new AreaEvent(o.Id, o.Level, "", o.When);
        }
    }

    // Every zone change in a block of text, in order.
    public static List<AreaEvent> All(IEnumerable<string> lines)
    {
        var r = new Reader();
        var list = new List<AreaEvent>();
        foreach (var line in lines)
        {
            var ev = r.Feed(line, out var flushed);
            if (flushed is not null) list.Add(flushed);
            if (ev is not null) list.Add(ev);
        }
        if (r.Flush() is { } last) list.Add(last);
        return list;
    }
}

// Finds Client.txt: an explicit path from config, then the running game's folder, then the usual
// Steam and standalone install folders.
internal static class ClientLogLocator
{
    public static string? Find(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;
        foreach (var dir in GameDirs())
        {
            var p = Path.Combine(dir, "logs", "Client.txt");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    private static IEnumerable<string> GameDirs()
    {
        foreach (var name in new[] { "PathOfExileSteam", "PathOfExile", "PathOfExile_x64", "PathOfExileEGS" })
        {
            Process[] procs;
            try { procs = Process.GetProcessesByName(name); } catch { continue; }
            foreach (var p in procs)
            {
                string? dir = null;
                try { dir = Path.GetDirectoryName(p.MainModule?.FileName); } catch { }
                finally { p.Dispose(); }
                if (dir is not null) yield return dir;
            }
        }
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        yield return Path.Combine(pf86, "Steam", "steamapps", "common", "Path of Exile 2");
        yield return Path.Combine(pf, "Steam", "steamapps", "common", "Path of Exile 2");
        yield return Path.Combine(pf86, "Grinding Gear Games", "Path of Exile 2");
        yield return Path.Combine(pf, "Grinding Gear Games", "Path of Exile 2");
        yield return Path.Combine(pf, "Epic Games", "PathOfExile2");
    }
}

// Tails Client.txt once a second and raises AreaEntered for each new zone. Reads only what the
// game appended since the last poll; never writes to the file or touches the game.
internal sealed class ClientLogWatcher : IDisposable
{
    private readonly Func<string?> _configuredPath;
    private readonly System.Threading.Timer _timer;
    private readonly ClientLogParser.Reader _reader = new();
    private readonly object _gate = new();
    private string? _path;
    private long _pos = -1;
    private string _carry = "";
    private int _missCount;
    private bool _disposed;

    public event Action<AreaEvent>? AreaEntered;

    // The zone the character was in when the watcher started (from the tail of the log), so the
    // page can show "you are here" without raising a reminder for it.
    public AreaEvent? Current { get; private set; }
    public string? LogPath => _path;

    public ClientLogWatcher(Func<string?> configuredPath)
    {
        _configuredPath = configuredPath;
        _timer = new System.Threading.Timer(_ => Poll(), null, 500, 1000);
    }

    private void Poll()
    {
        if (!Monitor.TryEnter(_gate)) return;
        try
        {
            if (_disposed) return;
            if (_path is null || !File.Exists(_path))
            {
                // Looking for the game process is not free; retry every ~10 s while it isn't found.
                if (_missCount++ % 10 != 0) return;
                _path = ClientLogLocator.Find(_configuredPath());
                _pos = -1;
                if (_path is null) return;
                AppPaths.LogActivity($"campaign: reading {_path}");
            }
            using var fs = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (_pos < 0)
            {
                // First look: read the last 256 KB only to learn the current zone.
                long start = Math.Max(0, fs.Length - 256 * 1024);
                fs.Seek(start, SeekOrigin.Begin);
                var tail = ReadAll(fs);
                var events = ClientLogParser.All(tail.Split('\n'));
                if (events.Count > 0) Current = events[^1];
                _pos = fs.Length;
                return;
            }
            if (fs.Length < _pos) { _pos = 0; _carry = ""; }   // the game truncated/rotated the log
            if (fs.Length == _pos)
            {
                // A scene line may never come; report the open zone once it has waited long enough.
                if (_reader.FlushIfStale(TimeSpan.FromSeconds(8)) is { } quiet) Raise(quiet);
                return;
            }
            fs.Seek(_pos, SeekOrigin.Begin);
            var text = _carry + ReadAll(fs);
            _pos = fs.Length;
            int cut = text.LastIndexOf('\n');
            _carry = cut < 0 ? text : text[(cut + 1)..];
            if (cut < 0) return;
            foreach (var line in text[..cut].Split('\n'))
            {
                var ev = _reader.Feed(line.TrimEnd('\r'), out var flushed);
                if (flushed is not null) Raise(flushed);
                if (ev is not null) Raise(ev);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (Exception ex) { AppPaths.LogActivity($"campaign: log read failed {ex.GetType().Name}: {ex.Message}"); }
        finally { Monitor.Exit(_gate); }
    }

    private static string ReadAll(FileStream fs)
    {
        using var sr = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        return sr.ReadToEnd();
    }

    private void Raise(AreaEvent ev)
    {
        Current = ev;
        try { AreaEntered?.Invoke(ev); }
        catch (Exception ex) { AppPaths.LogActivity($"campaign: handler failed {ex.Message}"); }
    }

    public void Dispose()
    {
        lock (_gate) _disposed = true;
        _timer.Dispose();
    }
}
