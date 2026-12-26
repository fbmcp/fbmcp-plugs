// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml;
using System.Xml.Linq;
using Fbmcp.Plugs.Sdk;

namespace Fbmcp.Plugs.AgencyListings;

public sealed record ListingsCursor
{
    public string Day { get; init; } = "";
    public int Listings { get; init; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ListingsCursor))]
internal sealed partial class ListingsJson : JsonSerializerContext;

/// <summary>
/// Asking prices on one agency's website (docs/plugs/agency-listings.md): one row per listing that is online, at most once a day.
/// It reads the site's map and then each listing's page, slowly. Pages already read today are kept, so a restart goes on.
/// </summary>
public sealed class ListingsPlug(PlugRequest request, PlugHttp http, TimeProvider clock)
{
    private static readonly TimeSpan Between = TimeSpan.FromSeconds(2);

    /// <summary>The share of pages that may fail to read like a listing before the site counts as changed.</summary>
    private const double MostUnread = 0.1;

    /// <summary>The share of priced listings below which the site counts as changed.</summary>
    private const double LeastPriced = 0.5;

    private const char Separator = '\t';
    private const string Gone = "gone", Unread = "unread";

    public static readonly IReadOnlyList<IAgencySite> Sites =
        [new Provident(), new NasLuxury(), new Moonstay(), new SkoReal(), new Invista(), new Kentriki(), new Barnes(),
            new GrecaHouse()];

    public async Task<PlugReply> FetchAsync(CancellationToken ct)
    {
        string name = request.Required("site");
        IAgencySite site = Sites.FirstOrDefault(s => s.Name == name)
            ?? throw new PlugException($"the site '{name}' is unknown; use {string.Join(", ", Sites.Select(s => s.Name))}");
        Uri sitemap = request.Setting("sitemap") is { } other ? new Uri(other) : site.Sitemap;
        string day = clock.GetUtcNow().ToOffset(site.Market.Clock).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        ListingsCursor? last = request.Cursor is { Length: > 0 } c ? JsonSerializer.Deserialize(c, ListingsJson.Default.ListingsCursor) : null;
        // A day has one row per listing, so only the first read of a day counts, whatever the schedule.
        if (last is not null && string.CompareOrdinal(last.Day, day) >= 0)
            return new PlugReply { Status = PlugReply.Nothing, Cursor = request.Cursor };

        http.Slow(Between);
        List<Uri> pages = await PagesAsync(site, sitemap, ct).ConfigureAwait(false);
        if (pages.Count == 0) throw new PlugException($"{name}: the site map lists no listings");
        if (last is not null && pages.Count < last.Listings / 2)
            throw new PlugException($"{name}: the site map lists {pages.Count} listings, the last one {last.Listings}; it looks cut off");

        // Each page read today, as "<url> <tab> <csv line, gone or unread> <tab>".
        string progress = Path.Combine(request.StateDir, $"{name}-{day}.tsv");
        foreach (string old in Directory.GetFiles(request.StateDir, name + "-*.tsv").Where(f => f != progress)) File.Delete(old);
        Dictionary<string, string> read = Progress(progress, site.Market);
        using (var log = new StreamWriter(progress, append: true, new UTF8Encoding(false)) { AutoFlush = true })
        {
            foreach (Uri page in pages.Where(p => !read.ContainsKey(p.AbsoluteUri)))
            {
                string result;
                try
                {
                    Uri address = site.Page(page);
                    Listing? listing = site.Read(await http.TextAsync(address, ct).ConfigureAwait(false), address);
                    result = listing is null ? Unread : listing.Closed ? Gone : listing.Line(site.Market, day, site.Link(address));
                }
                catch (HttpStatusException ex) when (ex.Status is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                {
                    result = Gone;
                }
                catch (HttpStatusException ex)
                {
                    // 403 or 429: the site does not want this now. Stop at once and do not press on.
                    throw new PlugException(ex.Message, ex);
                }
                read[page.AbsoluteUri] = result;
                await log.WriteLineAsync($"{page.AbsoluteUri}{Separator}{result}{Separator}".AsMemory(), ct).ConfigureAwait(false);
                EarlyCheck(site, read);
            }
        }

        string[] results = [.. pages.Select(p => read[p.AbsoluteUri])];
        int unread = results.Count(r => r == Unread);
        string[] lines = [.. results.Where(r => r is not (Gone or Unread)).Distinct(StringComparer.Ordinal)];
        Check(site, results.Length, unread, lines);
        using (var file = new StreamWriter(Path.Combine(request.OutDir, "listings.csv"), append: false, new UTF8Encoding(false)))
        {
            file.Write(site.Market.Header + "\n");
            foreach (string line in lines) file.Write(line + "\n");
        }
        return new PlugReply
        {
            Status = PlugReply.Ready,
            Files = ["listings.csv"],
            Rows = lines.Length,
            Cursor = JsonSerializer.Serialize(new ListingsCursor { Day = day, Listings = pages.Count }, ListingsJson.Default.ListingsCursor),
            Message = unread > 0 ? $"{name}: {unread} of {results.Length} pages did not read like a listing" : null,
        };
    }

    /// <summary>A changed site shows after a few pages; there is no need to ask for thousands more.</summary>
    private static void EarlyCheck(IAgencySite site, Dictionary<string, string> read)
    {
        if (read.Count == 50) Check(site, read.Count, read.Values.Count(r => r == Unread), [.. read.Values.Where(r => r is not (Gone or Unread))]);
    }

    private static void Check(IAgencySite site, int pages, int unread, string[] lines)
    {
        string name = site.Name;
        if (unread > pages * MostUnread) throw new PlugException($"{name}: {unread} of {pages} pages did not read like a listing; the site changed");
        if (lines.Length == 0) throw new PlugException($"{name}: no listing could be read");
        int price = Array.IndexOf(site.Market.Header.Split(','), site.Market.Price);
        int priced = lines.Count(l => Cells(l)[price].Length > 0);
        if (priced < lines.Length * LeastPriced) throw new PlugException($"{name}: only {priced} of {lines.Length} listings show a price; the site changed");
    }

    private static List<string> Cells(string line)
    {
        var cells = new List<string>();
        using var text = new StringReader(line);
        new CsvReader(text).Read(cells);
        return cells;
    }

    private static Dictionary<string, string> Progress(string path, Market market)
    {
        int columns = market.Header.Split(',').Length;
        var read = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!File.Exists(path)) return read;
        foreach (string line in File.ReadLines(path))
        {
            int cut = line.IndexOf(Separator, StringComparison.Ordinal);
            // A page that did not read is tried again; so is a line that a crash cut off, or one from before the columns changed.
            if (cut > 0 && line.Length > cut + 2 && line[^1] == Separator && line[(cut + 1)..^1] is var result && result != Unread
                && (result == Gone || Cells(result).Count == columns))
                read[line[..cut]] = result;
        }
        return read;
    }

    /// <summary>The listing pages in the site map, and in the maps that it names.</summary>
    private async Task<List<Uri>> PagesAsync(IAgencySite site, Uri sitemap, CancellationToken ct)
    {
        var pages = new List<Uri>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var maps = new Queue<Uri>([sitemap]);
        for (int n = 0; maps.TryDequeue(out Uri? map); n++)
        {
            if (n == 50) throw new PlugException($"{site.Name}: the site map names too many others");
            XDocument doc;
            try
            {
                using var text = new StringReader((await http.TextAsync(map, ct).ConfigureAwait(false)).TrimStart('\uFEFF', ' ', '\n', '\r'));
                using var reader = XmlReader.Create(text, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                doc = XDocument.Load(reader);
            }
            catch (Exception ex) when (ex is XmlException or HttpStatusException)
            {
                throw new PlugException($"{site.Name}: the site map could not be read: {ex.Message}", ex);
            }
            bool index = doc.Root?.Name.LocalName == "sitemapindex";
            // Only the page's own address: an image in the map has a "loc" of its own.
            foreach (XElement loc in doc.Root?.Elements().SelectMany(e => e.Elements().Where(x => x.Name.LocalName == "loc" && x.Name.Namespace == e.Name.Namespace)) ?? [])
            {
                if (!Uri.TryCreate(loc.Value.Trim(), UriKind.Absolute, out Uri? url)) continue;
                if (index) maps.Enqueue(url);
                else if (site.IsListing(url) && seen.Add(url.AbsoluteUri)) pages.Add(url);
            }
        }
        return pages;
    }
}
