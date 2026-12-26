// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Fbmcp.Plugs.Sdk;

namespace Fbmcp.Plugs.DubaiDld;

/// <summary>
/// The Dubai Land Department's open data on data.dubai (docs/plugs/dubai-dld.md). Every publication holds the whole
/// history, in files of random order. The plug downloads one publication, sorts it by day on disk, and hands over the
/// days that changed, oldest first, in runs of a limited size.
/// </summary>
public sealed partial class DubaiPlug(PlugRequest request, PlugHttp http)
{
    private const string DefaultSite = "https://data.dubai";
    private const string DoneFile = "complete";

    private sealed record Part(string Name, Uri Url, long UnpackedSize);

    private readonly Uri _site = new(request.Setting("site") ?? DefaultSite);

    public async Task<PlugReply> FetchAsync(CancellationToken ct)
    {
        string name = request.Required("dataset");
        Dataset dataset = Dataset.Of(name)
            ?? throw new PlugException($"the dataset '{name}' is unknown; use {string.Join(", ", Dataset.All.Select(d => d.Name))}");
        long maxRows = request.Setting("maxRows") is not { } m ? DayFeed.DefaultMaxRows
            : long.TryParse(m, NumberStyles.None, CultureInfo.InvariantCulture, out long n) && n > 0 ? n
            : throw new PlugException("the setting 'maxRows' must be a number above 0");
        FeedCursor? last = FeedCursor.Parse(request.Cursor);

        List<Part> parts = await ListAsync(dataset, ct).ConfigureAwait(false);
        string version = VersionOf(parts);
        if (last?.Version == version && last.Next is null)
        {
            Clean(null);
            return new PlugReply { Status = PlugReply.Nothing, Cursor = request.Cursor };
        }
        // A new publication while an older one was only half handed over: start over with the new one.
        if (last?.Next is not null && last.Version != version) last = last with { Next = null };
        bool goesOn = last?.Next is not null;

        Clean(version);
        string dir = Path.Combine(request.StateDir, version);
        Directory.CreateDirectory(dir);
        var store = new DayStore(Path.Combine(dir, "days"));
        long total = File.Exists(Path.Combine(dir, DoneFile))
            ? long.Parse(await File.ReadAllTextAsync(Path.Combine(dir, DoneFile), ct).ConfigureAwait(false), CultureInfo.InvariantCulture)
            : await LoadAsync(dataset, parts, dir, store, ct).ConfigureAwait(false);
        DayFeed.CheckTotal(last, total, dataset.Name);

        DayFeed.Result result = DayFeed.Write(store, last, version, total, request.OutDir, dataset.Header, maxRows);
        // The files as published go to the backup once, with the first run of a publication.
        var originals = new List<string>();
        foreach (Part part in goesOn ? [] : parts)
        {
            File.Copy(Path.Combine(dir, part.Name), Path.Combine(request.OutDir, part.Name));
            originals.Add(part.Name);
        }
        return new PlugReply
        {
            // "more" also at the end: the next run finds nothing new and then deletes the working files here.
            Status = PlugReply.More,
            Files = result.Files,
            Rows = result.Rows,
            Originals = originals,
            Cursor = result.Cursor.ToString(),
            Message = result.More ? $"{dataset.Name}: handed over up to {result.Cursor.Next}, more follows" : null,
        };
    }

    /// <summary>The files of the current publication. The page gives a guest token, as it does to every visitor.</summary>
    private async Task<List<Part>> ListAsync(Dataset dataset, CancellationToken ct)
    {
        string page = await http.TextAsync(new Uri(_site, $"/en/l/{dataset.Id}"), ct).ConfigureAwait(false);
        Match token = GuestToken().Match(page);
        if (!token.Success) throw new PlugException("data.dubai changed its page: no guest token found");
        var parts = new List<Part>();
        for (int number = 1; ; number++)
        {
            string text = await http.TextAsync(
                new Uri(_site, $"/o/dda/data-services/dataset-download?datasetId={dataset.Id}&page={number}&pageSize=20&sortDir=desc"), ct,
                r => r.Headers.Add("x-csrf-token", token.Groups[1].Value)).ConfigureAwait(false);
            bool more;
            try
            {
                using JsonDocument doc = JsonDocument.Parse(text);
                JsonElement data = doc.RootElement.GetProperty("data");
                foreach (JsonElement file in data.GetProperty("metadata").EnumerateArray().SelectMany(f => f.GetProperty("files").EnumerateArray()))
                {
                    // Each file is there as CSV and JSON, the small ones also as XLSX.
                    if (file.GetProperty("file_extension").GetString() != "csv") continue;
                    var url = new Uri(file.GetProperty("file_url").GetString()!);
                    string fileName = Path.GetFileName(url.AbsolutePath);
                    if (!FileName().IsMatch(fileName)) throw new PlugException($"data.dubai lists a file that is not CSV: {fileName}");
                    JsonElement size = file.GetProperty("file_size");
                    parts.Add(new Part(fileName, url, size.ValueKind == JsonValueKind.Number
                        ? size.GetInt64() : long.Parse(size.GetString()!, CultureInfo.InvariantCulture)));
                }
                more = data.TryGetProperty("pagination", out JsonElement p) && p.TryGetProperty("has_more", out JsonElement h) && h.ValueKind == JsonValueKind.True;
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentNullException)
            {
                throw new PlugException("data.dubai changed its list of files", ex);
            }
            if (!more) break;
            if (number == 100) throw new PlugException("data.dubai lists too many files");
        }
        if (parts.Count == 0) throw new PlugException("data.dubai lists no CSV files");
        // A publication is one set of files with the same name and time, numbered _0001, _0002, … Only the newest counts.
        string newest = parts.Select(SetOf).Max(StringComparer.Ordinal)!;
        parts = [.. parts.Where(p => SetOf(p) == newest).OrderBy(p => p.Name, StringComparer.Ordinal)];
        for (int i = 0; i < parts.Count; i++)
        {
            if (FileName().Match(parts[i].Name).Groups["part"].Value != (i + 1).ToString("D4", CultureInfo.InvariantCulture))
                throw new PlugException($"data.dubai lists an incomplete set of files: {parts[i].Name} is number {i + 1}");
        }
        return parts;
    }

    private static string SetOf(Part part) => FileName().Match(part.Name).Groups["set"].Value;

    private static string VersionOf(List<Part> parts) => Convert.ToHexStringLower(SHA256.HashData(
        Encoding.UTF8.GetBytes(string.Join('\n', parts.Select(p => $"{p.Name} {p.UnpackedSize}")))).AsSpan(0, 8));

    /// <summary>Downloads the files that are not here yet and sorts their records by day. Returns the number of records.</summary>
    private async Task<long> LoadAsync(Dataset dataset, List<Part> parts, string dir, DayStore store, CancellationToken ct)
    {
        for (int i = 0; i < parts.Count; i++)
        {
            string path = Path.Combine(dir, parts[i].Name);
            if (File.Exists(path)) continue;
            try
            {
                await http.FileAsync(parts[i].Url, path, ct).ConfigureAwait(false);
            }
            catch (HttpStatusException ex) when (ex.Status == HttpStatusCode.Forbidden)
            {
                // The links are valid for ten minutes. Ask for new ones.
                List<Part> fresh = await ListAsync(dataset, ct).ConfigureAwait(false);
                if (VersionOf(fresh) != VersionOf(parts)) throw new PlugException("data.dubai published new files during the download", ex);
                parts = fresh;
                try
                {
                    await http.FileAsync(parts[i].Url, path, ct).ConfigureAwait(false);
                }
                catch (HttpStatusException again)
                {
                    throw new PlugException(again.Message, again);
                }
            }
            catch (HttpStatusException ex)
            {
                throw new PlugException(ex.Message, ex);
            }
        }

        if (Directory.Exists(store.Dir)) Directory.Delete(store.Dir, recursive: true); // A sort that was cut off.
        long total = 0;
        var cells = new List<string>();
        int date = Array.IndexOf(dataset.Columns, dataset.DateColumn);
        foreach (Part part in parts)
        {
            using FileStream file = File.OpenRead(Path.Combine(dir, part.Name));
            using var plain = new MeasuredStream(new GZipStream(file, CompressionMode.Decompress));
            using var text = new StreamReader(plain, Encoding.UTF8);
            var csv = new CsvReader(text);
            if (!csv.Read(cells)) throw new PlugException($"{part.Name} is empty");
            var columns = new CsvColumns(cells, dataset.Columns, part.Name);
            while (csv.Read(cells))
            {
                ct.ThrowIfCancellationRequested();
                string[] row = columns.Pick(cells, part.Name);
                store.Add(DayStore.DayOf(row[date], part.Name), CsvLine.Of(row));
                total++;
            }
            if (plain.Total != part.UnpackedSize)
                throw new PlugException($"{part.Name} has {plain.Total} bytes unpacked, data.dubai says {part.UnpackedSize}");
        }
        store.Flush();
        await File.WriteAllTextAsync(Path.Combine(dir, DoneFile), total.ToString(CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
        return total;
    }

    /// <summary>Deletes the working files of every publication but <paramref name="keep"/>.</summary>
    private void Clean(string? keep)
    {
        foreach (string dir in Directory.GetDirectories(request.StateDir).Where(d => Path.GetFileName(d) is var n && VersionName().IsMatch(n) && n != keep))
            Directory.Delete(dir, recursive: true);
    }

    [GeneratedRegex(@"\bauthToken\s*=\s*'([A-Za-z0-9]{4,64})'")]
    private static partial Regex GuestToken();

    [GeneratedRegex(@"^(?<set>[A-Za-z0-9_-]+)_(?<part>[0-9]{4})\.csv\.gz$")]
    private static partial Regex FileName();

    [GeneratedRegex("^[0-9a-f]{16}$")]
    private static partial Regex VersionName();

    /// <summary>Counts the bytes read through it.</summary>
    private sealed class MeasuredStream(Stream inner) : Stream
    {
        public long Total { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = inner.Read(buffer, offset, count);
            Total += n;
            return n;
        }

        public override int Read(Span<byte> buffer)
        {
            int n = inner.Read(buffer);
            Total += n;
            return n;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
