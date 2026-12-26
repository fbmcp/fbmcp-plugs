// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using Fbmcp.Plugs.Sdk;

namespace Fbmcp.Plugs.Tests;

public sealed class SdkTests : IDisposable
{
    private readonly FakeSite _site = new();

    public void Dispose() => _site.Dispose();

    private static List<List<string>> Parse(string text)
    {
        var csv = new CsvReader(new StringReader(text));
        var all = new List<List<string>>();
        var cells = new List<string>();
        while (csv.Read(cells)) all.Add([.. cells]);
        return all;
    }

    [Fact]
    public void Csv_reads_quotes_and_line_breaks_and_refuses_a_cut_off_file()
    {
        Assert.Equal([["a", "b"], ["1,5", "say \"x\"\ny"], ["", ""], ["z", ""]], Parse("a,b\r\n\"1,5\",\"say \"\"x\"\"\ny\"\n\n,\nz,\"\""));
        Assert.Throws<PlugException>(() => Parse("a\n\"cut"));
        string line = CsvLine.Of([" plain ", "a,b", "q\"q", "two\r\nlines"]);
        Assert.Equal("plain,\"a,b\",\"q\"\"q\",\"two lines\"", line);
        Assert.Equal(["plain", "a,b", "q\"q", "two lines"], Parse(line)[0]);
    }

    private DayStore Store(string name, params (string Day, string Line)[] rows)
    {
        var s = new DayStore(Path.Combine(_site.Root, name));
        foreach ((string day, string line) in rows) s.Add(day, line);
        s.Flush();
        return s;
    }

    [Fact]
    public void Only_new_and_changed_days_are_sent_oldest_first_whole_and_in_parts()
    {
        PlugRequest r = _site.Request(null);
        Directory.CreateDirectory(r.OutDir);
        DayStore first = Store("one", ("2026-02-01", "c"), ("2026-01-02", "b"), ("", "none"), ("2026-01-02", "a"), ("2026-01-01", "x"));
        DayFeed.Result part = DayFeed.Write(first, null, "v1", 5, r.OutDir, "v", maxRows: 3);
        // The day with two rows does not fit behind the two rows before it, so it waits as a whole.
        Assert.Equal((2L, "2026-01-02"), (part.Rows, part.Cursor.Next));
        Assert.Equal("v\nnone\nx\n", File.ReadAllText(Path.Combine(r.OutDir, part.Files[0])));

        FeedCursor again = FeedCursor.Parse(part.Cursor.ToString())!;
        DayFeed.Result rest = DayFeed.Write(first, again, "v1", 5, r.OutDir, "v", maxRows: 3);
        Assert.Equal("v\na\nb\nc\n", File.ReadAllText(Path.Combine(r.OutDir, rest.Files[0])));
        Assert.False(rest.More);

        // The same rows in another order change nothing. A changed day is sent whole; a vanished day (02-01) is left alone.
        DayStore second = Store("two", ("2026-01-02", "a"), ("2026-01-01", "x"), ("2026-01-02", "B"), ("", "none"));
        DayFeed.Result changed = DayFeed.Write(second, rest.Cursor, "v2", 4, r.OutDir, "v");
        Assert.Equal("v\nB\na\n", File.ReadAllText(Path.Combine(r.OutDir, changed.Files[0])));
        Assert.Contains("2026-02-01", changed.Cursor.Days.Keys);
    }

    [Fact]
    public void Equal_rows_of_a_day_get_a_number()
    {
        PlugRequest r = _site.Request(null);
        Directory.CreateDirectory(r.OutDir);
        DayFeed.Result res = DayFeed.Write(Store("n", ("2026-01-01", "a"), ("2026-01-01", "b"), ("2026-01-01", "a"), ("2026-01-02", "a")),
            null, null, 4, r.OutDir, "v", numberCopies: true);
        Assert.Equal("v,copy\na,1\na,2\nb,1\na,1\n", File.ReadAllText(Path.Combine(r.OutDir, res.Files[0])));
    }

    [Fact]
    public void A_file_that_shrank_is_refused()
    {
        var last = new FeedCursor { Total = 100 };
        DayFeed.CheckTotal(last, 95, "x");
        Assert.Contains("cut off", Assert.Throws<PlugException>(() => DayFeed.CheckTotal(last, 80, "x")).Message, StringComparison.Ordinal);
        Assert.Throws<PlugException>(() => DayFeed.CheckTotal(null, 0, "x"));
        Assert.Throws<PlugException>(() => DayStore.DayOf("31/12/2026", "x"));
    }

    [Fact]
    public async Task Only_allowed_hosts_are_called_also_after_a_redirect()
    {
        using var http = new PlugHttp(_site.Request(null), FakeSite.Fast);
        await Assert.ThrowsAsync<PlugException>(() => http.TextAsync(new Uri("https://example.com/"), default));
        await Assert.ThrowsAsync<PlugException>(() => http.TextAsync(new Uri("http://localhost.example/"), default));
        _site.Handle = q => q.RawUrl == "/a" ? new(302, Headers: new() { ["Location"] = "/b" })
            : q.RawUrl == "/b" ? FakeSite.Answer.Text("moved") : new(302, Headers: new() { ["Location"] = "https://example.com/x" });
        Assert.Equal("moved", await http.TextAsync(new Uri(_site.Url + "/a"), default));
        PlugException no = await Assert.ThrowsAsync<PlugException>(() => http.TextAsync(new Uri(_site.Url + "/c"), default));
        Assert.Contains("example.com", no.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_busy_site_is_asked_again_and_a_cut_off_file_is_not_kept()
    {
        int n = 0;
        _site.Handle = q => q.RawUrl == "/busy" ? (++n < 3 ? new(503) : FakeSite.Answer.Text("ok")) : new(200, new byte[10], Length: 20);
        using var http = new PlugHttp(_site.Request(null), FakeSite.Fast);
        Assert.Equal("ok", await http.TextAsync(new Uri(_site.Url + "/busy"), default));
        Assert.Equal(3, http.Requests);
        string file = Path.Combine(_site.Root, "file");
        PlugException cut = await Assert.ThrowsAsync<PlugException>(() => http.FileAsync(new Uri(_site.Url + "/cut?signature=secret"), file, default));
        Assert.DoesNotContain("secret", cut.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(file));
    }
}
