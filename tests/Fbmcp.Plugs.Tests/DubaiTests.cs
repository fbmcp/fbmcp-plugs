// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.IO.Compression;
using System.Text;
using Fbmcp.Plugs.DubaiDld;
using Fbmcp.Plugs.Sdk;

namespace Fbmcp.Plugs.Tests;

public sealed class DubaiTests : IDisposable
{
    private const string Header = "\"actual_worth\",\"area_id\",\"area_name_ar\",\"area_name_en\",\"building_name_en\",\"has_parking\",\"instance_date\"," +
        "\"master_project_en\",\"meter_rent_price\",\"meter_sale_price\",\"nearest_landmark_en\",\"nearest_mall_en\",\"nearest_metro_en\"," +
        "\"no_of_parties_role_1\",\"no_of_parties_role_2\",\"no_of_parties_role_3\",\"procedure_area\",\"procedure_name_en\",\"project_name_en\"," +
        "\"project_number\",\"property_sub_type_en\",\"property_type_en\",\"property_usage_en\",\"reg_type_en\",\"rent_value\",\"rooms_en\"," +
        "\"transaction_id\",\"trans_group_en\",\"load_timestamp\"";

    private readonly FakeSite _site = new();
    private readonly Dictionary<string, byte[]> _files = [];
    private readonly Dictionary<string, long> _sizes = [];
    private int _expired;

    public DubaiTests() => _site.Handle = q =>
    {
        string path = q.Url!.AbsolutePath;
        if (path == "/en/l/470061") return FakeSite.Answer.Text("<script>Liferay = {}; authToken = 'gu3stTok';</script>");
        if (path == "/o/dda/data-services/dataset-download")
        {
            if (q.Headers["x-csrf-token"] != "gu3stTok") return new(403);
            string[] names = [.. _files.Keys];
            int page = int.Parse(q.QueryString["page"]!);
            string name = names[page - 1];
            return FakeSite.Answer.Text($$"""
                {"success":true,"data":{"metadata":[{"file_folder":"f","download_link_validity":600,"files":[{"file_url":"{{_site.Url}}/files/{{name}}?X-Amz-Signature=secret","file_name":"{{name}}","file_extension":"csv","file_size":{{_sizes[name]}}},
                {"file_url":"{{_site.Url}}/files/{{name.Replace(".csv", ".json")}}","file_name":"x","file_extension":"json","file_size":1}]}],
                "pagination":{"has_more":{{(page < names.Length ? "true" : "false")}} } } }
                """);
        }
        if (path.StartsWith("/files/", StringComparison.Ordinal))
            return _expired-- > 0 ? new(403) : new(200, _files[path[7..]], new() { ["Content-Encoding"] = "gzip" });
        return new(404);
    };

    public void Dispose() => _site.Dispose();

    private static string Sale(string id, string date, string price, string group = "Sales", string building = "Tower, \"A\"") =>
        $"\"{price}\",\"1\",\"x\",\"Marina\",\"{building.Replace("\"", "\"\"")}\",\"1\",\"{date}\",\"\",\"\",\"10\",\"\",\"\",\"\",\"1\",\"1\",\"0\",\"80.00\",\"Sell\",\"\",\"\",\"Flat\",\"Unit\",\"Residential\",\"Existing Properties\",\"\",\"1 B/R\",\"{id}\",\"{group}\",\"2026-12-23\"";

    private void Publish(string stamp, string header, params string[][] parts)
    {
        _files.Clear();
        _sizes.Clear();
        for (int i = 0; i < parts.Length; i++)
        {
            byte[] plain = Encoding.UTF8.GetBytes(header + "\n" + string.Concat(parts[i].Select(l => l + "\n")));
            using var packed = new MemoryStream();
            using (var gz = new GZipStream(packed, CompressionLevel.Fastest, leaveOpen: true)) gz.Write(plain);
            string name = $"transactions_{stamp}_{i + 1:D4}.csv.gz";
            _files[name] = packed.ToArray();
            _sizes[name] = plain.Length;
        }
    }

    private Task<PlugReply> Fetch(string? cursor, params (string, string)[] settings) => PlugHost.RunAsync(
        _site.Request(cursor, [("dataset", "transactions"), .. settings.Any(s => s.Item1 == "site") ? [] : new[] { ("site", _site.Url) }, .. settings]),
        (r, http, ct) => new DubaiPlug(r, http).FetchAsync(ct), default, FakeSite.Fast);

    [Fact]
    public async Task The_whole_history_comes_in_parts_then_only_what_changed()
    {
        Publish("2026-12-01", Header,
            [Sale("t3", "2026-03-01", "300"), Sale("t1", "2026-01-01", "100")],
            [Sale("t2", "2026-02-01", "200", "Mortgages"), Sale("t4", "2026-03-01", "400")]);
        PlugReply first = await Fetch(null, ("maxRows", "2"));
        Assert.True(first.Status == PlugReply.More, first.Message);
        Assert.Equal(["t1", "t2"], _site.Rows(first).Select(r => r["transaction_id"]));
        Assert.Equal(("Marina", "Tower, \"A\"", "Mortgages"), (_site.Rows(first)[0]["area_name"], _site.Rows(first)[0]["building_name"], _site.Rows(first)[1]["trans_group"]));
        Assert.Equal(2, first.Originals.Count);
        Assert.Equal(_files.Values.First(), File.ReadAllBytes(Path.Combine(_site.OutDir, first.Originals[0])));

        // The second part comes from the files already here.
        int asked = _site.Asked.Count(a => a.StartsWith("/files/", StringComparison.Ordinal));
        PlugReply second = await Fetch(first.Cursor, ("maxRows", "2"));
        Assert.Equal(["t3", "t4"], _site.Rows(second).Select(r => r["transaction_id"]).Order());
        Assert.Empty(second.Originals);
        Assert.Equal(asked, _site.Asked.Count(a => a.StartsWith("/files/", StringComparison.Ordinal)));

        // Nothing new: the working files go away.
        PlugReply third = await Fetch(second.Cursor);
        Assert.Equal((PlugReply.Nothing, second.Cursor), (third.Status, third.Cursor));
        Assert.Empty(Directory.GetDirectories(_site.StateDir));

        // A new publication with one changed day.
        Publish("2027-01-01", Header, [Sale("t1", "2026-01-01", "100"), Sale("t2", "2026-02-01", "250", "Mortgages"), Sale("t4", "2026-03-01", "400"), Sale("t3", "2026-03-01", "300")]);
        PlugReply next = await Fetch(third.Cursor);
        Assert.Equal(["250"], _site.Rows(next).Select(r => r["actual_worth"]));
        Assert.Single(next.Originals);
    }

    [Fact]
    public async Task Links_that_ran_out_are_asked_for_again()
    {
        Publish("2026-12-01", Header, [Sale("t1", "2026-01-01", "100")]);
        _expired = 1;
        PlugReply reply = await Fetch(null);
        Assert.True(reply.Status == PlugReply.More, reply.Message);
        Assert.Equal(1, reply.Rows);
    }

    [Fact]
    public async Task A_lost_column_a_wrong_size_and_a_missing_part_fail()
    {
        Publish("2026-12-01", Header.Replace("actual_worth", "worth"), [Sale("t1", "2026-01-01", "100")]);
        Assert.Contains("missing actual_worth", (await Fetch(null)).Message, StringComparison.Ordinal);

        Publish("2026-12-02", Header, [Sale("t1", "2026-01-01", "100")]);
        _sizes[_sizes.Keys.First()]++;
        Assert.Contains("bytes unpacked", (await Fetch(null)).Message, StringComparison.Ordinal);

        Publish("2026-12-03", Header, [Sale("t1", "2026-01-01", "100")], [Sale("t2", "2026-01-01", "100")]);
        _files.Remove(_files.Keys.First());
        PlugReply missing = await Fetch(null);
        Assert.Equal(PlugReply.Failed, missing.Status);
        Assert.Contains("incomplete set", missing.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", missing.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/en/l/470061", 403)]
    [InlineData("/o/dda/data-services/dataset-download", 503)]
    public async Task A_refused_page_or_list_is_a_reason_and_no_crash(string path, int status)
    {
        Func<System.Net.HttpListenerRequest, FakeSite.Answer> normal = _site.Handle;
        _site.Handle = q => q.Url!.AbsolutePath == path ? new(status) : normal(q);
        PlugReply reply = await Fetch(null);
        Assert.Equal(PlugReply.Failed, reply.Status);
        Assert.Contains($"{path} answered {status}", reply.Message, StringComparison.Ordinal);
        Assert.Equal(PlugReply.Failed, (await Fetch(null, ("site", "not an address"))).Status);
    }

    [Fact]
    public async Task An_unknown_dataset_fails()
    {
        PlugReply reply = await PlugHost.RunAsync(_site.Request(null, ("dataset", "x")), (r, h, ct) => new DubaiPlug(r, h).FetchAsync(ct), default);
        Assert.Contains("unknown", reply.Message, StringComparison.Ordinal);
    }
}
