// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Fbmcp.Plugs.Sdk;

namespace Fbmcp.Plugs.AbuDhabiAdrec;

/// <summary>
/// The market data of the Abu Dhabi Real Estate Centre (docs/plugs/abudhabi-adrec.md): every sale since 2019, and
/// average rents by district and quarter. Both come as one whole answer, and only changed days are handed over.
/// The service wants a client key, which the operator gives as the setting clientKey.
/// </summary>
public sealed class AdrecPlug(PlugRequest request, PlugHttp http)
{
    private const string DefaultApi = "https://marketintel-api.quanta.ae";
    private const string Every = "municipality=all&language=en";

    /// <summary>The published names of the sales columns and ours. The rate is worked out by the site and is rounded here.</summary>
    private static readonly (string Published, string Name)[] Sales =
    [
        ("Sale Application Date", "date"), ("Asset Class", "asset_class"), ("Property Type", "property_type"),
        ("Property Layout", "layout"), ("Sale Application Type", "application_type"), ("Sale Sequence", "sale_sequence"),
        ("District", "district"), ("Community", "community"), ("Project Name", "project"),
        ("Property Sale Price (AED)", "price_aed"), ("Rate (AED per SQM)", "rate_aed_sqm"),
        ("Property Sold Area (SQM)", "sold_area_sqm"), ("Land Plot Ground Area (SQM)", "plot_area_sqm"),
        ("Property Sold Share", "sold_share"),
    ];

    private const int RateColumn = 10;

    private static readonly string[] Rents =
        ["end_of_period", "municipality", "district", "property_type", "property_layout", "rolling_average"];

    private readonly Uri _api = new(request.Setting("api") ?? DefaultApi);

    public async Task<PlugReply> FetchAsync(CancellationToken ct)
    {
        string dataset = request.Required("dataset");
        if (dataset is not ("sales" or "rents")) throw new PlugException($"the dataset '{dataset}' is unknown; use sales or rents");
        string key = request.Setting("clientKey")
            ?? throw new PlugException("the setting 'clientKey' is missing: ADREC's service needs a client key (docs/plugs/abudhabi-adrec.md)");
        FeedCursor? last = FeedCursor.Parse(request.Cursor);
        // Files in the temporary part of the output folder: they are gone after the run.
        var store = new DayStore(Path.Combine(request.OutDir, "days"));
        try
        {
            string token = await TokenAsync(key, ct).ConfigureAwait(false);
            void Signed(HttpRequestMessage r) => r.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            return dataset == "sales"
                ? await SalesAsync(last, store, Signed, ct).ConfigureAwait(false)
                : await RentsAsync(last, store, Signed, ct).ConfigureAwait(false);
        }
        catch (HttpStatusException ex)
        {
            throw new PlugException(ex.Message, ex);
        }
    }

    private async Task<string> TokenAsync(string key, CancellationToken ct)
    {
        string text;
        try
        {
            text = await http.TextAsync(new Uri(_api, "/auth/clients/token"), ct, r =>
            {
                r.Method = HttpMethod.Post;
                r.Headers.TryAddWithoutValidation("Authorization", "Basic " + key);
                r.Content = new StringContent("grant_type=client_credentials", Encoding.UTF8, "application/x-www-form-urlencoded");
            }).ConfigureAwait(false);
        }
        catch (HttpStatusException ex)
        {
            // The service answers 500, not 401, to a key it does not know.
            throw new PlugException($"{ex.Message}: ADREC's service refused the client key, or is out of order", ex);
        }
        using JsonDocument doc = Parse(text);
        foreach (string name in (string[])["access_token", "token", "accessToken"])
        {
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(name, out JsonElement t) && t.GetString() is { Length: > 0 } token)
                return token;
        }
        throw new PlugException("ADREC's service gave no token");
    }

    private async Task<PlugReply> SalesAsync(FeedCursor? last, DayStore store, Action<HttpRequestMessage> signed, CancellationToken ct)
    {
        string today = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(4)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string range = $"fromDate=2019-01-01&toDate={today}&saleApplicationType=all&{Every}";
        long before = await CountAsync(range, signed, ct).ConfigureAwait(false);
        string file = Path.Combine(request.OutDir, "recent-sales.csv");
        await http.FileAsync(new Uri(_api, "/adrec/recent-sales/export-csv?" + range), file, ct, r =>
        {
            signed(r);
            r.Headers.TryAddWithoutValidation("Accept", "text/csv");
        }).ConfigureAwait(false);
        long after = await CountAsync(range, signed, ct).ConfigureAwait(false);

        long total = 0;
        using (var text = new StreamReader(file, Encoding.UTF8))
        {
            var csv = new CsvReader(text);
            var cells = new List<string>();
            if (!csv.Read(cells)) throw new PlugException("sales: the export is empty");
            var columns = new CsvColumns(cells, [.. Sales.Select(c => c.Published)], "sales");
            while (csv.Read(cells))
            {
                string[] row = columns.Pick(cells, "sales");
                row[RateColumn] = Rounded(row[RateColumn]);
                store.Add(DayStore.DayOf(row[0], "sales"), CsvLine.Of(row));
                total++;
            }
        }
        store.Flush();
        // Sales arrive while the export runs, so its size lies between the two counts.
        if (total < Math.Min(before, after) || total > Math.Max(before, after))
            throw new PlugException($"sales: the export has {total} records, the site counts {after}; it looks cut off");
        return Reply(last, store, total, file, string.Join(',', Sales.Select(c => c.Name)), numberCopies: true);
    }

    private async Task<long> CountAsync(string range, Action<HttpRequestMessage> signed, CancellationToken ct)
    {
        using JsonDocument doc = Parse(await http.TextAsync(new Uri(_api, $"/adrec/recent-sales?{range}&page=0&size=1"), ct, signed).ConfigureAwait(false));
        return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("totalElements", out JsonElement n) && n.TryGetInt64(out long count)
            ? count : throw new PlugException("sales: the site no longer says how many sales there are");
    }

    private async Task<PlugReply> RentsAsync(FeedCursor? last, DayStore store, Action<HttpRequestMessage> signed, CancellationToken ct)
    {
        string file = Path.Combine(request.OutDir, "rent-averages.json");
        await http.FileAsync(new Uri(_api, "/adrec/resi-rent-prices-by-period?propertyType=all&propertyLayout=all&district=all"
            + $"&statisticTimeAggregation=quarterly&{Every}"), file, ct, signed).ConfigureAwait(false);
        long total = 0;
        using (JsonDocument doc = Parse(await File.ReadAllTextAsync(file, ct).ConfigureAwait(false)))
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new PlugException("rents: the answer is not a list");
            foreach (JsonElement item in doc.RootElement.EnumerateArray())
            {
                var row = new string[Rents.Length];
                for (int i = 0; i < Rents.Length; i++)
                {
                    if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(Rents[i], out JsonElement v))
                        throw new PlugException($"rents: the fields changed, missing {Rents[i]}");
                    row[i] = v.ValueKind == JsonValueKind.Null ? "" : v.ToString();
                }
                row[^1] = Rounded(row[^1]);
                row[0] = DayStore.DayOf(row[0], "rents");
                store.Add(row[0], CsvLine.Of(row));
                total++;
            }
        }
        store.Flush();
        return Reply(last, store, total, file, "end_of_period,municipality,district,property_type,layout,average_rent_aed", numberCopies: false);
    }

    private PlugReply Reply(FeedCursor? last, DayStore store, long total, string file, string header, bool numberCopies)
    {
        DayFeed.CheckTotal(last, total, request.Required("dataset"));
        DayFeed.Result result = DayFeed.Write(store, last, null, total, request.OutDir, header, long.MaxValue, numberCopies);
        if (result.Rows == 0) return new PlugReply { Status = PlugReply.Nothing, Cursor = result.Cursor.ToString() };
        string packed = Path.GetFileName(file) + ".gz";
        using (FileStream from = File.OpenRead(file))
        using (var to = new GZipStream(File.Create(Path.Combine(request.OutDir, packed)), CompressionLevel.Optimal))
        {
            from.CopyTo(to);
        }
        return new PlugReply { Status = PlugReply.Ready, Files = result.Files, Rows = result.Rows, Originals = [packed], Cursor = result.Cursor.ToString() };
    }

    private static string Rounded(string value) =>
        decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal d)
            ? Math.Round(d, 2, MidpointRounding.AwayFromZero).ToString("0.##", CultureInfo.InvariantCulture) : value;

    private static JsonDocument Parse(string text)
    {
        try
        {
            return JsonDocument.Parse(text);
        }
        catch (JsonException ex)
        {
            throw new PlugException("ADREC's service did not answer with JSON", ex);
        }
    }
}
