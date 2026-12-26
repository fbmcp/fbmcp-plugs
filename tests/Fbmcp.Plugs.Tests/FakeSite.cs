// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Net;
using System.Text;
using Fbmcp.Plugs.Sdk;

namespace Fbmcp.Plugs.Tests;

/// <summary>A website on this machine, and the folders of a plug that reads it.</summary>
public sealed class FakeSite : IDisposable
{
    private readonly HttpListener _listener = new();

    public FakeSite()
    {
        for (int tries = 0; ; tries++)
        {
            Authority = $"127.0.0.1:{Random.Shared.Next(20000, 60000)}";
            _listener.Prefixes.Clear();
            _listener.Prefixes.Add($"http://{Authority}/");
            try
            {
                _listener.Start();
                break;
            }
            catch (HttpListenerException) when (tries < 20)
            {
                // The port is taken.
            }
        }
        Root = Directory.CreateTempSubdirectory("plugs-").FullName;
        _ = Task.Run(ServeAsync);
    }

    public string Authority { get; }
    public string Url => "http://" + Authority;
    public string Root { get; }
    public Func<HttpListenerRequest, Answer> Handle { get; set; } = _ => new Answer(404);
    public List<string> Asked { get; } = [];
    public string OutDir { get; private set; } = "";
    public string StateDir => Path.Combine(Root, "state");

    public sealed record Answer(int Status, byte[]? Body = null, Dictionary<string, string>? Headers = null, long? Length = null)
    {
        public static Answer Text(string text) => new(200, Encoding.UTF8.GetBytes(text));
    }

    /// <summary>A request with a new output folder and the same state folder.</summary>
    public PlugRequest Request(string? cursor, params (string Name, string Value)[] settings)
    {
        OutDir = Path.Combine(Root, "out-" + Guid.NewGuid().ToString("N"));
        return new PlugRequest
        {
            Protocol = 1,
            Workflow = "test",
            Cursor = cursor,
            OutDir = OutDir,
            StateDir = StateDir,
            AllowedHosts = [Authority],
            Settings = settings.ToDictionary(s => s.Name, s => s.Value),
        };
    }

    public static readonly HttpPace Fast = new() { Between = TimeSpan.Zero, Retries = [TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(1)] };

    /// <summary>The records of the files a plug handed over, with the header of each checked.</summary>
    public List<Dictionary<string, string>> Rows(PlugReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        var rows = new List<Dictionary<string, string>>();
        foreach (string name in reply.Files)
        {
            using var text = new StreamReader(Path.Combine(OutDir, name));
            var csv = new CsvReader(text);
            var header = new List<string>();
            Assert.True(csv.Read(header));
            var cells = new List<string>();
            while (csv.Read(cells))
            {
                Assert.Equal(header.Count, cells.Count);
                rows.Add(header.Zip(cells).ToDictionary(p => p.First, p => p.Second));
            }
        }
        Assert.Equal(reply.Rows, rows.Count);
        return rows;
    }

    private async Task ServeAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext c;
            try
            {
                c = await _listener.GetContextAsync();
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }
            try
            {
                lock (Asked) Asked.Add(c.Request.RawUrl!);
                Answer a = Handle(c.Request);
                c.Response.StatusCode = a.Status;
                foreach ((string k, string v) in a.Headers ?? []) c.Response.Headers[k] = v;
                byte[] body = a.Body ?? [];
                c.Response.ContentLength64 = a.Length ?? body.Length;
                c.Response.OutputStream.Write(body);
                if (a.Length is null) c.Response.Close();
                else c.Response.Abort();
            }
            catch (Exception ex) when (ex is HttpListenerException or IOException or InvalidOperationException)
            {
                // The plug hung up.
            }
        }
    }

    public void Dispose()
    {
        _listener.Close();
        Directory.Delete(Root, recursive: true);
    }
}
