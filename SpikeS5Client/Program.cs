using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var url = "http://127.0.0.1:47811/mcp";
var token = File.ReadAllText(args[0]).Trim();

// Security checks with raw HTTP
using (var http = new HttpClient())
{
    async Task<int> Post(Action<HttpRequestMessage> setup)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}", null, "application/json") };
        req.Headers.Accept.ParseAdd("application/json, text/event-stream");
        setup(req);
        return (int)(await http.SendAsync(req)).StatusCode;
    }
    Console.WriteLine($"no token           -> {await Post(_ => { })}");
    Console.WriteLine($"wrong token        -> {await Post(r => r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "nope"))}");
    Console.WriteLine($"evil origin        -> {await Post(r => { r.Headers.Authorization = new("Bearer", token); r.Headers.Add("Origin", "https://evil.example"); })}");
    Console.WriteLine($"rebinding host     -> {await Post(r => { r.Headers.Authorization = new("Bearer", token); r.Headers.Host = "evil.example:47811"; })}");
    Console.WriteLine($"valid (raw ping)   -> {await Post(r => r.Headers.Authorization = new("Bearer", token))}");
}

var sw = Stopwatch.StartNew();
var transport = new HttpClientTransport(new()
{
    Endpoint = new Uri(url), TransportMode = HttpTransportMode.StreamableHttp,
    AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token }
});
await using var client = await McpClient.CreateAsync(transport);
Console.WriteLine($"\nconnect + initialize: {sw.ElapsedMilliseconds} ms");
var tools = await client.ListToolsAsync();
Console.WriteLine($"tools: {string.Join(", ", tools.Select(t => t.Name))}");

async Task Bench(string name, int n, Func<Task> call)
{
    for (var i = 0; i < 5; i++) await call();
    var t = new List<double>();
    for (var i = 0; i < n; i++) { var s = Stopwatch.StartNew(); await call(); t.Add(s.Elapsed.TotalMilliseconds); }
    t.Sort();
    Console.WriteLine($"{name,-22} n={n,4}  p50 {t[n / 2],6:0.00} ms  p95 {t[(int)(n * 0.95)],6:0.00} ms  max {t[^1],6:0.00} ms");
}

await Bench("ping (no UI)", 300, () => client.CallToolAsync("ping").AsTask());
await Bench("app_info (UI hop)", 300, () => client.CallToolAsync("app_info").AsTask());
var i2 = 0;
await Bench("layer_add (UI hop)", 100, () => client.CallToolAsync("layer_add", new Dictionary<string, object?> { ["name"] = $"Layer {i2++}", ["color"] = "#8B4513" }).AsTask());
await Bench("layer_list (100 items)", 100, () => client.CallToolAsync("layer_list").AsTask());
await Bench("viewport_screenshot", 20, () => client.CallToolAsync("viewport_screenshot", new Dictionary<string, object?> { ["width"] = 1280, ["height"] = 800 }).AsTask());

var shot = await client.CallToolAsync("viewport_screenshot", new Dictionary<string, object?> { ["width"] = 900, ["height"] = 620 });
var img = shot.Content.OfType<ImageContentBlock>().FirstOrDefault();
Console.WriteLine($"screenshot content: {string.Join(", ", shot.Content.Select(c => c.Type))}, image {(img == null ? "missing" : img.MimeType)}");
if (img != null) File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(args[0])!, "shot.png"), img.DecodedData.ToArray());

var err = await client.CallToolAsync("layer_remove", new Dictionary<string, object?> { ["id"] = "L9999" });
Console.WriteLine($"error case: isError={err.IsError}, text={(err.Content.FirstOrDefault() as TextContentBlock)?.Text}");

// Parallel calls from several clients at once
var par = Stopwatch.StartNew();
await Task.WhenAll(Enumerable.Range(0, 50).Select(i => client.CallToolAsync("layer_add", new Dictionary<string, object?> { ["name"] = $"Par {i}", ["color"] = "#336699" }).AsTask()));
Console.WriteLine($"50 parallel layer_add: {par.ElapsedMilliseconds} ms");
