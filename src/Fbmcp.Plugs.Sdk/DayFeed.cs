// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Fbmcp.Plugs.Sdk;

/// <summary>What a feed remembers between runs.</summary>
public sealed record FeedCursor
{
    /// <summary>The published version these days came from, when the site names one.</summary>
    public string? Version { get; init; }

    /// <summary>The rows of the whole published file.</summary>
    public long Total { get; init; }

    /// <summary>The next day to hand over, when the last run stopped at its row limit.</summary>
    public string? Next { get; init; }

    /// <summary>A short hash of every day handed over. A day whose hash is the same is not sent again.</summary>
    public SortedDictionary<string, string> Days { get; init; } = new(StringComparer.Ordinal);

    public static FeedCursor? Parse(string? text) =>
        text is { Length: > 0 } ? JsonSerializer.Deserialize(text, SdkJson.Default.FeedCursor) : null;

    public override string ToString() => JsonSerializer.Serialize(this, SdkJson.Default.FeedCursor);
}

/// <summary>
/// Rows on disk, one file per month, so a file of any size and any order becomes days in order. Only one month is in
/// memory at a time. A row without a date is kept under the day "".
/// </summary>
public sealed class DayStore(string dir)
{
    private const char Separator = '\u001f';
    private const int FlushChars = 32 * 1024 * 1024;

    private readonly Dictionary<string, StringBuilder> _open = new(StringComparer.Ordinal);
    private long _buffered;

    public string Dir { get; } = dir;

    /// <summary>Adds a CSV line under its day (yyyy-MM-dd, or "" without one).</summary>
    public void Add(string day, string line)
    {
        ArgumentNullException.ThrowIfNull(day);
        ArgumentNullException.ThrowIfNull(line);
        string month = day.Length == 0 ? "none" : day[..7];
        if (!_open.TryGetValue(month, out StringBuilder? text)) _open[month] = text = new StringBuilder();
        text.Append(day).Append(Separator).Append(line).Append('\n');
        _buffered += day.Length + line.Length + 2;
        if (_buffered >= FlushChars) Flush();
    }

    public void Flush()
    {
        Directory.CreateDirectory(Dir);
        foreach ((string month, StringBuilder text) in _open)
        {
            using var file = new StreamWriter(Path.Combine(Dir, month + ".rows"), append: true, new UTF8Encoding(false));
            file.Write(text);
        }
        _open.Clear();
        _buffered = 0;
    }

    /// <summary>The days from <paramref name="from"/> on, oldest first, rows without a date before all. The lines of a day are sorted.</summary>
    public IEnumerable<(string Day, List<string> Lines)> Days(string from)
    {
        if (!Directory.Exists(Dir)) yield break;
        string fromMonth = from.Length == 0 ? "" : from[..7];
        foreach (string file in Directory.GetFiles(Dir, "*.rows").OrderBy(Month, StringComparer.Ordinal))
        {
            if (string.CompareOrdinal(Month(file), fromMonth) < 0) continue;
            var days = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (string row in File.ReadLines(file))
            {
                int cut = row.IndexOf(Separator, StringComparison.Ordinal);
                string day = row[..cut];
                if (string.CompareOrdinal(day, from) < 0) continue;
                if (!days.TryGetValue(day, out List<string>? lines)) days[day] = lines = [];
                lines.Add(row[(cut + 1)..]);
            }
            foreach ((string day, List<string> lines) in days)
            {
                lines.Sort(StringComparer.Ordinal);
                yield return (day, lines);
            }
        }
    }

    private static string Month(string file) => Path.GetFileNameWithoutExtension(file) is var m && m == "none" ? "" : m;

    /// <summary>A date as yyyy-MM-dd; "" for an empty one. Anything else means that the site changed its format.</summary>
    public static string DayOf(string value, string what)
    {
        ArgumentNullException.ThrowIfNull(value);
        string v = value.Trim();
        if (v.Length == 0) return "";
        if (v.Length >= 10 && DateOnly.TryParseExact(v.AsSpan(0, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day))
            return day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        throw new PlugException($"{what}: '{(v.Length <= 40 ? v : v[..40])}' is not a date");
    }
}

/// <summary>
/// Hands over the days that are new or changed since the last run. A day is always sent as a whole and never split over
/// two runs. A day that vanished at the site is left alone: fbmcp keeps what it has stored.
/// </summary>
public static class DayFeed
{
    /// <summary>fbmcp-c holds the rows of one run in memory when it removes duplicates, so a run stays small.</summary>
    public const long DefaultMaxRows = 100_000;
    private const int RowsPerFile = 100_000;

    /// <summary>A published file that shrank by more than this is taken for a broken one.</summary>
    private const double LeastShare = 0.9;

    public sealed record Result(IReadOnlyList<string> Files, long Rows, FeedCursor Cursor)
    {
        public bool More => Cursor.Next is not null;
    }

    /// <summary>Fails when the file is much smaller than the last one: a cut-off file must not pass for the truth.</summary>
    public static void CheckTotal(FeedCursor? last, long total, string what)
    {
        if (total == 0) throw new PlugException($"{what}: the file has no records");
        if (last is not null && total < last.Total * LeastShare)
            throw new PlugException($"{what}: the file has {total} records, the last one had {last.Total}; it looks cut off");
    }

    /// <param name="header">The column names. With <paramref name="numberCopies"/> a last column "copy" is added: 1, 2, … for
    /// rows of a day that are equal in every column, because fbmcp stores equal rows once.</param>
    public static Result Write(
        DayStore store, FeedCursor? last, string? version, long total, string outDir, string header, long maxRows = DefaultMaxRows, bool numberCopies = false)
    {
        ArgumentNullException.ThrowIfNull(store);
        var days = new SortedDictionary<string, string>(last?.Days ?? [], StringComparer.Ordinal);
        var files = new List<string>();
        StreamWriter? file = null;
        long rows = 0;
        int inFile = 0;
        string? next = null;
        try
        {
            foreach ((string day, List<string> lines) in store.Days(last?.Next ?? ""))
            {
                string hash = Hash(lines);
                if (days.TryGetValue(day, out string? known) && known == hash) continue;
                if (rows > 0 && rows + lines.Count > maxRows)
                {
                    next = day;
                    break;
                }
                int copy = 0;
                for (int i = 0; i < lines.Count; i++)
                {
                    if (file is null || inFile == RowsPerFile)
                    {
                        file?.Dispose();
                        string name = $"rows-{(files.Count + 1).ToString("D4", CultureInfo.InvariantCulture)}.csv";
                        file = new StreamWriter(Path.Combine(outDir, name), append: false, new UTF8Encoding(false));
                        file.Write(header + (numberCopies ? ",copy\n" : "\n"));
                        files.Add(name);
                        inFile = 0;
                    }
                    file.Write(lines[i]);
                    if (numberCopies)
                    {
                        copy = i > 0 && lines[i] == lines[i - 1] ? copy + 1 : 1;
                        file.Write("," + copy.ToString(CultureInfo.InvariantCulture));
                    }
                    file.Write('\n');
                    inFile++;
                    rows++;
                }
                days[day] = hash;
            }
        }
        finally
        {
            file?.Dispose();
        }
        return new Result(files, rows, new FeedCursor { Version = version, Total = total, Next = next, Days = days });
    }

    private static string Hash(List<string> lines)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string line in lines)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(line));
            hash.AppendData("\n"u8);
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset().AsSpan(0, 8));
    }
}
