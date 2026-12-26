// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Text;

namespace Fbmcp.Plugs.Sdk;

/// <summary>Reads CSV as published by the sites: quotes, doubled quotes, and line breaks inside quotes.</summary>
public sealed class CsvReader(TextReader reader)
{
    private readonly char[] _buffer = new char[64 * 1024];
    private readonly StringBuilder _cell = new();
    private int _at, _end;

    private int Next()
    {
        if (_at == _end)
        {
            _end = reader.Read(_buffer, 0, _buffer.Length);
            _at = 0;
            if (_end == 0) return -1;
        }
        return _buffer[_at++];
    }

    /// <summary>The next record into <paramref name="cells"/>; false at the end. Empty lines are skipped.</summary>
    public bool Read(List<string> cells)
    {
        ArgumentNullException.ThrowIfNull(cells);
        while (true)
        {
            cells.Clear();
            _cell.Clear();
            bool quoted = false, any = false;
            int c;
            while ((c = Next()) >= 0)
            {
                if (quoted)
                {
                    if (c != '"')
                    {
                        _cell.Append((char)c);
                        continue;
                    }
                    int after = Next();
                    if (after == '"')
                    {
                        _cell.Append('"');
                        continue;
                    }
                    quoted = false;
                    if (after < 0) break;
                    c = after;
                }
                if (c == '"' && _cell.Length == 0)
                {
                    quoted = any = true;
                }
                else if (c == ',')
                {
                    cells.Add(_cell.ToString());
                    _cell.Clear();
                    any = true;
                }
                else if (c == '\n')
                {
                    break;
                }
                else if (c != '\r')
                {
                    _cell.Append((char)c);
                }
            }
            if (quoted) throw new PlugException("the CSV file ends inside a quoted value: it is cut off");
            if (any || _cell.Length > 0)
            {
                cells.Add(_cell.ToString());
                return true;
            }
            if (c < 0) return false;
        }
    }
}

/// <summary>Writes one CSV line. A line break in a value becomes a space, so one line is always one record.</summary>
public static class CsvLine
{
    private static readonly System.Buffers.SearchValues<char> Special = System.Buffers.SearchValues.Create(",\"\r\n");

    public static string Of(IEnumerable<string> cells)
    {
        ArgumentNullException.ThrowIfNull(cells);
        var line = new StringBuilder();
        bool first = true;
        foreach (string cell in cells)
        {
            if (!first) line.Append(',');
            first = false;
            string v = cell.Trim();
            if (v.AsSpan().IndexOfAny(Special) < 0)
            {
                line.Append(v);
                continue;
            }
            v = v.Replace("\r\n", " ", StringComparison.Ordinal).Replace('\n', ' ').Replace('\r', ' ');
            line.Append('"').Append(v.Replace("\"", "\"\"", StringComparison.Ordinal)).Append('"');
        }
        return line.ToString();
    }
}

/// <summary>Finds the wanted columns of a published file by name, and refuses a file that lost one.</summary>
public sealed class CsvColumns
{
    private readonly int[] _at;
    private readonly int _count;

    public CsvColumns(IReadOnlyList<string> header, IReadOnlyList<string> wanted, string what)
    {
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(wanted);
        _count = header.Count;
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < header.Count; i++) index.TryAdd(header[i].Trim().TrimStart('\uFEFF'), i);
        string[] missing = [.. wanted.Where(w => !index.ContainsKey(w))];
        if (missing.Length > 0) throw new PlugException($"{what}: the columns changed, missing {string.Join(", ", missing)}");
        _at = [.. wanted.Select(w => index[w])];
    }

    public string[] Pick(List<string> cells, string what)
    {
        ArgumentNullException.ThrowIfNull(cells);
        if (cells.Count != _count) throw new PlugException($"{what}: a record has {cells.Count} values instead of {_count}");
        var picked = new string[_at.Length];
        for (int i = 0; i < _at.Length; i++) picked[i] = cells[_at[i]];
        return picked;
    }
}
