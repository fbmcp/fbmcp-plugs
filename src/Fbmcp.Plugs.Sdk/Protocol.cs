// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fbmcp.Plugs.Sdk;

/// <summary>What fbmcp-w writes to the plug's standard input (docs/protocol.md).</summary>
public sealed record PlugRequest
{
    public int Protocol { get; init; }
    public string Workflow { get; init; } = "";
    public Dictionary<string, string>? Settings { get; init; }
    public string? Cursor { get; init; }
    public string OutDir { get; init; } = "";
    public string StateDir { get; init; } = "";
    public string[]? AllowedHosts { get; init; }
    public string? Proxy { get; init; }
    public string? ProxyAuthorization { get; init; }

    /// <summary>A setting's value, or null when it is missing or empty.</summary>
    public string? Setting(string name) => Settings?.GetValueOrDefault(name) is { Length: > 0 } v ? v : null;

    public string Required(string name) => Setting(name) ?? throw new PlugException($"the setting '{name}' is missing");
}

/// <summary>What the plug writes to its standard output.</summary>
public sealed record PlugReply
{
    public const string Ready = "ready", More = "more", Nothing = "nothing", Failed = "failed";

    public string Status { get; init; } = "";
    public IReadOnlyList<string> Files { get; init; } = [];
    public long Rows { get; init; }
    public IReadOnlyList<string> Originals { get; init; } = [];
    public string? Cursor { get; init; }
    public string? Message { get; init; }
    public int Requests { get; init; }
    public long Bytes { get; init; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(PlugRequest))]
[JsonSerializable(typeof(PlugReply))]
[JsonSerializable(typeof(FeedCursor))]
public sealed partial class SdkJson : JsonSerializerContext;

/// <summary>The plug cannot do its work. The message goes to the run record: no secrets, no links with signatures.</summary>
public sealed class PlugException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The frame of every plug program: request in, reply out, every failure as a reply.</summary>
public static class PlugHost
{
    public static async Task<int> MainAsync(Func<PlugRequest, PlugHttp, CancellationToken, Task<PlugReply>> fetch)
    {
        ArgumentNullException.ThrowIfNull(fetch);
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
        PlugReply reply;
        try
        {
            using Stream input = Console.OpenStandardInput();
            PlugRequest request = await JsonSerializer.DeserializeAsync(input, SdkJson.Default.PlugRequest, stop.Token).ConfigureAwait(false)
                ?? throw new PlugException("the request is empty");
            reply = await RunAsync(request, fetch, stop.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JsonException or PlugException or OperationCanceledException)
        {
            reply = new PlugReply { Status = PlugReply.Failed, Message = ex.Message };
        }
        using Stream output = Console.OpenStandardOutput();
        output.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(reply, SdkJson.Default.PlugReply)));
        return 0;
    }

    /// <summary>One fetch, with failures turned into a reply.</summary>
    public static async Task<PlugReply> RunAsync(
        PlugRequest request, Func<PlugRequest, PlugHttp, CancellationToken, Task<PlugReply>> fetch, CancellationToken ct, HttpPace? pace = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(fetch);
        if (request.Protocol != 1) return new PlugReply { Status = PlugReply.Failed, Message = $"protocol {request.Protocol} is not supported" };
        using var http = new PlugHttp(request, pace ?? new HttpPace());
        PlugReply reply;
        try
        {
            Directory.CreateDirectory(request.OutDir);
            Directory.CreateDirectory(request.StateDir);
            reply = await fetch(request, http, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is PlugException or HttpStatusException or UriFormatException or IOException or UnauthorizedAccessException or InvalidDataException or JsonException or OperationCanceledException)
        {
            reply = new PlugReply { Status = PlugReply.Failed, Message = ex.Message };
        }
        return reply with { Requests = http.Requests, Bytes = http.Bytes };
    }
}
