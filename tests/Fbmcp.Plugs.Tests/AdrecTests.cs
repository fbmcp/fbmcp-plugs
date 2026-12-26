// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Text;
using Fbmcp.Plugs.AbuDhabiAdrec;
using Fbmcp.Plugs.Sdk;

namespace Fbmcp.Plugs.Tests;

public sealed class AdrecTests : IDisposable
{
    private const string Header = "Asset Class,Property Type,Sale Application Date,Property Sold Area (SQM),Land Plot Ground Area (SQM),Property Layout,District," +
        "Community,Project Name,Property Sale Price (AED),Property Sold Share,Rate (AED per SQM),Sale Application Type,Sale Sequence";

    private readonly FakeSite _site = new();
    private string[] _sales = [];
    private int? _count;
    private string _rents = "[]";

    public AdrecTests() => _site.Handle = q =>
    {
        if (q.Url!.AbsolutePath == "/auth/clients/token")
        {
            using var body = new StreamReader(q.InputStream, Encoding.UTF8);
            return q.HttpMethod == "POST" && q.Headers["Authorization"] == "Basic a2V5" && body.ReadToEnd() == "grant_type=client_credentials"
                ? FakeSite.Answer.Text("""{"access_token":"tok"}""") : new(401);
        }
        if (q.Headers["Authorization"] != "Bearer tok") return new(401);
        return q.Url.AbsolutePath switch
        {
            "/adrec/recent-sales" => FakeSite.Answer.Text($$"""{"content":[],"totalElements":{{_count ?? _sales.Length}}}"""),
            "/adrec/recent-sales/export-csv" => FakeSite.Answer.Text(Header + "\n" + string.Concat(_sales.Select(s => s + "\n"))),
            "/adrec/resi-rent-prices-by-period" => FakeSite.Answer.Text(_rents),
            _ => new(404),
        };
    };

    public void Dispose() => _site.Dispose();

    private static string Sale(string date, string price) =>
        $"residential,apartment,{date},139.81,29517.57,2 beds,Al Rahah,RBE1,\"Yas, Phase I\",{price},1.0000,22827.229811887562,off-plan,Primary";

    private Task<PlugReply> Fetch(string dataset, string? cursor, string key = "a2V5") => PlugHost.RunAsync(
        _site.Request(cursor, ("dataset", dataset), ("api", _site.Url), ("clientKey", key)),
        (r, http, ct) => new AdrecPlug(r, http).FetchAsync(ct), default, FakeSite.Fast);

    [Fact]
    public async Task Sales_come_whole_once_then_only_the_changed_days()
    {
        _sales = [Sale("2026-12-23", "500.00"), Sale("2026-12-22", "700.00"), Sale("2026-12-22", "700.00")];
        PlugReply first = await Fetch("sales", null);
        Assert.True(first.Status == PlugReply.Ready, first.Message);
        List<Dictionary<string, string>> rows = _site.Rows(first);
        Assert.Equal([("2026-12-22", "1"), ("2026-12-22", "2"), ("2026-12-23", "1")], rows.Select(r => (r["date"], r["copy"])));
        Assert.Equal(("22827.23", "Yas, Phase I", "2 beds"), (rows[0]["rate_aed_sqm"], rows[0]["project"], rows[0]["layout"]));
        Assert.Equal(["recent-sales.csv.gz"], first.Originals);

        Assert.Equal(PlugReply.Nothing, (await Fetch("sales", first.Cursor)).Status);
        _sales = [Sale("2026-12-24", "1.00"), .. _sales];
        PlugReply next = await Fetch("sales", first.Cursor);
        Assert.Equal(["2026-12-24"], _site.Rows(next).Select(r => r["date"]));
    }

    [Fact]
    public async Task A_cut_off_export_fails()
    {
        _sales = [Sale("2026-12-23", "500.00")];
        _count = 2;
        Assert.Contains("cut off", (await Fetch("sales", null)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rent_averages_are_read_from_json()
    {
        _rents = """[{"end_of_period":"2026-09-30","municipality":"Abu Dhabi","district":"Al Reem","property_type":"apartment","property_layout":"1 bed","rolling_average":81234.5678},{"end_of_period":"2026-06-30","municipality":"Abu Dhabi","district":"Al Reem","property_type":"apartment","property_layout":null,"rolling_average":80000}]""";
        PlugReply reply = await Fetch("rents", null);
        Assert.True(reply.Status == PlugReply.Ready, reply.Message);
        Assert.Equal([("2026-06-30", "", "80000"), ("2026-09-30", "1 bed", "81234.57")], _site.Rows(reply).Select(r => (r["end_of_period"], r["layout"], r["average_rent_aed"])));
        _rents = """[{"end_of_period":"2026-09-30"}]""";
        Assert.Contains("missing municipality", (await Fetch("rents", null)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_key_or_with_a_wrong_one_it_says_so()
    {
        Assert.Contains("'clientKey' is missing", (await Fetch("sales", null, "")).Message, StringComparison.Ordinal);
        Assert.Contains("answered 401", (await Fetch("sales", null, "bad")).Message, StringComparison.Ordinal);
    }
}
