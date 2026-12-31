using System.Text;
using System.Text.RegularExpressions;

namespace SilverLauncher;

public sealed record LogLine(int N, string? Time, string Level, string Text);

/// <summary>Follows one log file and keeps its last lines.</summary>
public sealed partial class LogTail(string file)
{
    private const int MaxLines = 2000, MaxLength = 4000, MaxRead = 1 << 20;

    private readonly Lock _gate = new();
    private readonly Queue<LogLine> _lines = [];
    private DateTime _created;
    private long _position;
    private int _count;
    private string? _time, _header;
    private string _level = "INF";
    private bool _drop;

    /// <summary>The kept lines after line number `after`. Next is the number to pass the next time.</summary>
    public (List<LogLine> Lines, int Next) Read(int after)
    {
        lock (_gate)
        {
            Poll();
            if (after > _count) after = 0; // the numbers are from an earlier run of the launcher
            return ([.. _lines.Where(line => line.N > after)], _count);
        }
    }

    private void Poll()
    {
        if (!File.Exists(file)) return;
        using var log = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var created = File.GetCreationTimeUtc(file);
        if (created != _created || log.Length < _position)
        {
            _created = created;
            _position = 0;
            _lines.Clear();
            (_time, _header, _level, _drop) = (null, null, "INF", false);
        }

        var skipped = log.Length - _position > MaxRead;
        log.Position = skipped ? log.Length - MaxRead : _position;
        var buffer = new byte[log.Length - log.Position];
        var read = log.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        var start = skipped ? buffer.AsSpan(0, read).IndexOf((byte)'\n') + 1 : 0;
        var end = buffer.AsSpan(0, read).LastIndexOf((byte)'\n') + 1;
        _position = log.Position - read + end;
        if (end > start)
            foreach (var line in Encoding.UTF8.GetString(buffer, start, end - start - 1).Split('\n')) Add(Ansi().Replace(line.TrimEnd('\r'), ""));
    }

    private void Add(string line)
    {
        if (Host().Match(line) is { Success: true } host)
        {
            // The host's logger writes "info: Category[0]" and puts the message on the next line. They become one line here.
            (_time, _level, _header, _drop) = (null, LevelOf(host.Groups[1].Value), host.Groups[2].Value, false);
            return;
        }
        if (Server().Match(line) is { Success: true } server)
        {
            (_time, _level, _header) = (server.Groups[1].Value, server.Groups[2].Value, null);
            line = server.Groups[3].Value;
            _drop = IsNoise(line);
        }
        else if (Client().Match(line) is { Success: true } client)
        {
            (_time, _level, _header, _drop) = (client.Groups[1].Success ? client.Groups[1].Value.Replace('.', ':') : null, LevelOf(client.Groups[3].Value), null, false);
            line = client.Groups[2].Value;
        }
        else if (_header is not null)
        {
            line = $"{_header} {line.TrimStart()}";
            _header = null;
            _drop = IsNoise(line);
        }
        if (_drop) return;

        if (line.Length > MaxLength) line = line[..MaxLength] + "...";
        _lines.Enqueue(new LogLine(++_count, _time, _level, line));
        if (_lines.Count > MaxLines) _lines.Dequeue();
    }

    // The status code line names no address. Only heartbeats and the client's telemetry write it.
    private bool IsNoise(string line) => _level == "INF" &&
        (line.Contains("/heartbeat") || line.Contains("InstancesController.Heartbeat") || line.Contains("action = \"Heartbeat\"") || line.Contains("Mvc.StatusCodeResult[1]"));

    private static string LevelOf(string word) => word switch {
        "warn" or "Warning" => "WRN",
        "fail" or "Error" => "ERR",
        "crit" or "Fatal" => "CRT",
        "dbug" or "trce" or "Verbose" or "VeryVerbose" => "DBG",
        _ => "INF"
    };

    [GeneratedRegex(@"\x1b\[[0-9;?]*[A-Za-z]")]
    private static partial Regex Ansi();

    [GeneratedRegex(@"^(trce|dbug|info|warn|fail|crit): (\S+\[-?\d+\])$")]
    private static partial Regex Host();

    [GeneratedRegex(@"^(\d\d:\d\d:\d\d)(?:\.\d+)? ([A-Z]{3}) (.*)$")]
    private static partial Regex Server();

    [GeneratedRegex(@"^(?:\[[\d.]+-(\d\d\.\d\d\.\d\d):\d+\]\[ *\d+\])?(Log\w+: (?:(Fatal|Error|Warning|Display|Verbose|VeryVerbose): )?.*)$")]
    private static partial Regex Client();
}
