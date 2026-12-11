using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using GameServer.Core.Protocol.Patch;
using GameServer.Data.Ggpk;

// GameServer.Patch — patch CDN front-end.
//
// Serves gateway_list.txt ourselves (to point the login host at GameServer.Auth) and
// answers 404 for everything else, so a client that decides to patch can never download
// real files over the patched client. Only with the explicit opt-in Game_CDN_PASSTHROUGH=1
// (or --cdn-passthrough) does it pass other requests through to the real CDN
// (Game_CDN_MIRROR), forwarding the client's Basic auth, to let stale local data repair itself.
//
// It also runs the patching server's TCP protocol (Agents/docs/re/010): start the client with
// `--patching-server 127.0.0.1:12995` and it is told its local data is current, so it
// skips patching and goes straight to the login screen. The welcome's web roots are always
// this server (default http://127.0.0.1:8080/, Game_PATCH_WEB_ROOT to override), never the CDN.
// The hash comes from data/client-constants.json: the server never opens the client's files.
// localexile.conf Patch.Port, or Game_PATCH_TCP_PORT (default 12995).
//
// Tools (run while the client is closed; these do open the client's files). <client> is the client folder (standalone
// or Steam layout, default Client.Folder) or a Content.ggpk:
//   root-hash [client] [--repair] [--save]  print the GGPK root hash; --repair first gives a zero root hash a value (it
//                                           writes the GGPK), --save also writes it to data/client-constants.json.
//                                           A Steam install has no GGPK, so no root hash
//   gateway [client]                        print the gateway list the client will use
//   gateway [client] --login <host:port>    point every gateway at <host:port>; the original
//                                           is saved once to data/gateway_list.original.txt
//   gateway [client] --restore              write the saved original back

if (args.Length > 0 && args[0] is "root-hash" or "gateway")
{
    try { return GgpkTool(args); }
    catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
    {
        Console.Error.WriteLine($"[patch] client files not found ({ex.Message}). Copy the client (standalone or Steam) into Client/ and run from the repository root.");
        return 1;
    }
    catch (IOException ex)
    {
        Console.Error.WriteLine($"[patch] cannot open the client's files ({ex.Message}). Close the client first.");
        return 1;
    }
}

GameServer.Core.Diagnostics.ServerLog.Install("patch");
bool passthroughFlag = args.Contains(PatchServerConfig.PassthroughFlag);
args = args.Where(a => a != PatchServerConfig.PassthroughFlag).ToArray();
var builder = WebApplication.CreateBuilder(args);
builder.Logging.SetMinimumLevel(LogLevel.Warning);

string? pfx = Environment.GetEnvironmentVariable("Game_TLS_PFX");
bool useTls = pfx is not null && File.Exists(pfx);
string defaultUrl = useTls ? "https://0.0.0.0:443" : PatchServerConfig.DefaultListenUrl;
// localexile.conf Patch.WebUrl (Game_PATCH_URL) when given; otherwise the default, https on 443 with a certificate.
string listenUrl = GameServer.Core.ServerConfig.Text("Game_PATCH_URL", "Patch.WebUrl", defaultUrl);
builder.WebHost.UseUrls(listenUrl);
if (useTls)
{
    var cert = X509CertificateLoader.LoadPkcs12FromFile(pfx!, Environment.GetEnvironmentVariable("Game_TLS_PFX_PASSWORD"));
    builder.WebHost.ConfigureKestrel(k => k.ConfigureHttpsDefaults(h => h.ServerCertificate = cert));
}

var app = builder.Build();

int patchTcpPort = GameServer.Core.ServerConfig.PatchPort;
var config = PatchServerConfig.From(Environment.GetEnvironmentVariable, listenUrl, passthroughFlag);
_ = Task.Run(() => ServePatchProtocol(patchTcpPort, config.WebRoot, config.BackupWebRoot, app.Lifetime.ApplicationStopping));

string cdnBase = config.CdnBase;
string gatewayList = LoadGatewayList();
byte[] gatewayListBytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(gatewayList)).ToArray();
Console.WriteLine(config.CdnPassthrough
    ? $"[patch] CDN PASSTHROUGH ENABLED: requests other than gateway_list.txt go to {cdnBase}"
    : "[patch] cdn passthrough off: only gateway_list.txt is served, everything else is 404");
Console.WriteLine($"[patch] gateway_list.txt -> {gatewayList.TrimEnd()}");

var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = true, ConnectTimeout = TimeSpan.FromSeconds(15) })
{
    Timeout = TimeSpan.FromMinutes(10),
};

int served = 0, passthrough = 0, failed = 0, logged = 0;
var seen = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

app.Run(async ctx =>
{
    var req = ctx.Request;
    string path = req.Path.Value ?? "/";

    if (path.EndsWith("gateway_list.txt", StringComparison.OrdinalIgnoreCase))
    {
        ctx.Response.ContentType = "text/plain";
        await ctx.Response.Body.WriteAsync(gatewayListBytes);
        Interlocked.Increment(ref served);
        return;
    }

    if (Volatile.Read(ref logged) < 30 && seen.TryAdd(path, 0) && Interlocked.Increment(ref logged) <= 30)
        Console.WriteLine($"[patch] {req.Method} {path}{req.QueryString}");

    if (!config.CdnPassthrough)
    {
        ctx.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    string target = cdnBase + path + req.QueryString;
    using var upstream = new HttpRequestMessage(HttpMethod.Get, target);
    if (req.Headers.TryGetValue("Authorization", out var auth))
        upstream.Headers.TryAddWithoutValidation("Authorization", auth.ToString());
    upstream.Headers.TryAddWithoutValidation("Accept", "*/*");

    try
    {
        using var resp = await http.SendAsync(upstream, HttpCompletionOption.ResponseHeadersRead, ctx.RequestAborted);
        ctx.Response.StatusCode = (int)resp.StatusCode;
        if (resp.Content.Headers.ContentType is { } ct) ctx.Response.ContentType = ct.ToString();
        if (resp.Content.Headers.ContentLength is { } cl) ctx.Response.ContentLength = cl;
        await resp.Content.CopyToAsync(ctx.Response.Body, ctx.RequestAborted);
        int passCount = Interlocked.Increment(ref passthrough);
        if (passCount % 500 == 0)
            Console.WriteLine($"[patch] pass={passCount} gw={Volatile.Read(ref served)} fail={Volatile.Read(ref failed)}");
    }
    catch (Exception ex)
    {
        int failCount = Interlocked.Increment(ref failed);
        if (failCount <= 20) Console.WriteLine($"[patch] proxy-fail {target}: {ex.GetType().Name}: {ex.Message}");
        if (!ctx.Response.HasStarted) ctx.Response.StatusCode = StatusCodes.Status502BadGateway;
    }
});

app.Run();
Console.WriteLine($"[patch] totals: pass={Volatile.Read(ref passthrough)} gw={Volatile.Read(ref served)} fail={Volatile.Read(ref failed)}");
return 0;

// Answers with the GGPK's root hash, so the client's local data always looks current.
static async Task ServePatchProtocol(int port, string webRoot, string backupWebRoot, CancellationToken stopping)
{
    var listener = new TcpListener(IPAddress.Loopback, port);
    listener.Start();
    Console.WriteLine($"[patch] patching protocol on tcp/{port}, web root={webRoot}, backup={backupWebRoot}");
    try
    {
        while (!stopping.IsCancellationRequested)
        {
            TcpClient tcp;
            try { tcp = await listener.AcceptTcpClientAsync(stopping); }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested) { break; }
            _ = HandlePatchClientAsync(tcp, webRoot, backupWebRoot, stopping);
        }
    }
    finally
    {
        listener.Stop();
    }
}

static async Task HandlePatchClientAsync(TcpClient tcp, string webRoot, string backupWebRoot, CancellationToken stopping)
{
    using (tcp)
    {
        string peer = tcp.Client.RemoteEndPoint?.ToString() ?? "?";
        try
        {
            var stream = tcp.GetStream();
            byte[] buf = new byte[256];
            int have = 0;
            byte? version;
            using (var helloTimeout = CancellationTokenSource.CreateLinkedTokenSource(stopping))
            {
                helloTimeout.CancelAfter(TimeSpan.FromSeconds(15));
                while ((version = PatchProtocol.TryReadHello(buf.AsSpan(0, have))) is null)
                {
                    if (have == buf.Length) throw new InvalidDataException("hello exceeded buffer");
                    int n = await stream.ReadAsync(buf.AsMemory(have), helloTimeout.Token);
                    if (n == 0) throw new IOException("closed before hello");
                    have += n;
                }
            }
            // Read per connection: live.ps1 refreshes it before each client start. Without it the connection closes: a
            // wrong hash would make the client start patching.
            byte[] hash = ClientConstants.Load().GgpkRootHashBytes;
            Console.WriteLine($"[patch] {peer} hello v{version}{(version == PatchProtocol.ExpectedVersion ? "" : " (unexpected)")}; root hash {Convert.ToHexString(hash).ToLowerInvariant()}");
            if (!hash.AsSpan().ContainsAnyExcept((byte)0))
                Console.WriteLine($"[patch] zero root hash: expected for a Steam install (no Content.ggpk). A standalone client's Content.ggpk with a zero root hash makes it try to patch and time out at \"Checking resources\"; close the client and run GameServer.Patch root-hash <Content.ggpk> --repair --save (LocalExile does this on start)");
            await stream.WriteAsync(PatchProtocol.EncodeWelcome(hash, webRoot, backupWebRoot), stopping);
            // A client that still wants to patch sends more requests; log them (not implemented).
            while (!stopping.IsCancellationRequested)
            {
                int n = await stream.ReadAsync(buf, stopping);
                if (n == 0) break;
                Console.WriteLine($"[patch] {peer} sent {n} more bytes (unhandled): {Convert.ToHexString(buf, 0, Math.Min(n, 64))}");
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        catch (OperationCanceledException)
        {
            Console.WriteLine($"[patch] {peer} hello timed out");
        }
        catch (Exception ex) when (ex is IOException or SocketException or InvalidDataException or System.Text.Json.JsonException or FormatException)
        {
            Console.WriteLine($"[patch] {peer} error: {GameServer.Core.Diagnostics.ServerLog.Describe(ex)}");
        }
        Console.WriteLine($"[patch] {peer} disconnected");
    }
}

static int GgpkTool(string[] args)
{
    var rest = args.Skip(1).ToList();
    string ggpk = rest.Count > 0 && !rest[0].StartsWith("--") ? rest[0] : Find(GameServer.Core.ServerConfig.ClientFolder) ?? GameServer.Core.ServerConfig.ClientFolder;
    if (args[0] == "root-hash")
    {
        var found = ClientFiles.Resolve(ggpk);
        if (found?.Layout == ClientLayout.Steam)
        {
            Console.WriteLine("[patch] a Steam install has no Content.ggpk, so no root hash");
            return 0;
        }
        // A client folder names its Content.ggpk: the GGPK readers open a file.
        if (found is { } standalone) ggpk = standalone.Path;
        if (rest.Contains("--repair") && GgpkMaintenance.RepairRootHash(ggpk) is { } repaired)
            Console.WriteLine($"[patch] the GGPK's root hash was zero, so the client would always try to patch; it is now {Convert.ToHexString(repaired).ToLowerInvariant()}");
        Console.WriteLine(Convert.ToHexString(GgpkMaintenance.RootHash(ggpk)).ToLowerInvariant());
        if (rest.Contains("--save")) SaveRootHash(ggpk);
        return 0;
    }
    // The client reads gateway_list.txt, then Bundles2/gateway_list.txt if that exists (0x140cfc290); the last one wins.
    string? file = new[] { "Bundles2/gateway_list.txt", "gateway_list.txt" }.FirstOrDefault(f => ClientFiles.TryReadFile(ggpk, f) is not null);
    if (file is null) { Console.Error.WriteLine("[patch] no gateway_list.txt in the client's files"); return 1; }
    byte[] current = ClientFiles.TryReadFile(ggpk, file)!;
    int at = rest.IndexOf("--login");
    if (at >= 0 && at + 1 < rest.Count)
    {
        string backup = Path.Combine("data", "gateway_list.original.txt");
        Directory.CreateDirectory("data");
        if (!File.Exists(backup)) File.WriteAllBytes(backup, current);
        string text = DecodeList(current);
        string patched = string.Join("\r\n", text.Split("\r\n").Select(line =>
        {
            var f = line.Split(';');
            if (f.Length >= 3) f[2] = rest[at + 1];
            return string.Join(';', f);
        }));
        ClientFiles.ReplaceFile(ggpk, file, [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(patched)]);
        SaveRootHash(ggpk);
        Console.WriteLine($"[patch] {file} now points at {rest[at + 1]} (original saved to {backup})");
        current = ClientFiles.TryReadFile(ggpk, file)!;
    }
    else if (rest.Contains("--restore"))
    {
        string backup = Path.Combine("data", "gateway_list.original.txt");
        if (!File.Exists(backup)) { Console.Error.WriteLine($"[patch] no {backup}"); return 1; }
        ClientFiles.ReplaceFile(ggpk, file, File.ReadAllBytes(backup));
        SaveRootHash(ggpk);
        Console.WriteLine($"[patch] {file} restored from {backup}");
        current = ClientFiles.TryReadFile(ggpk, file)!;
    }
    Console.WriteLine($"[patch] {file}:");
    Console.WriteLine(DecodeList(current).TrimEnd());
    return 0;
}

// A changed GGPK has a new root hash, which the Patch server answers with. Before the first extraction there is no file
// to update (the extraction reads the hash itself). A Steam install has no GGPK.
static void SaveRootHash(string ggpk)
{
    // The location is a client folder or the archive itself; the hash is read from the archive.
    if (!File.Exists(ClientConstants.DefaultFile) || ClientFiles.Resolve(ggpk) is not { Layout: ClientLayout.Standalone, Path: var archive }) return;
    (ClientConstants.Load() with { GgpkRootHash = Convert.ToHexString(GgpkMaintenance.RootHash(archive)) }).Save();
}

static string DecodeList(byte[] b) =>
    b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE ? Encoding.Unicode.GetString(b, 2, b.Length - 2) : Encoding.Unicode.GetString(b);

static string LoadGatewayList()
{
    string? path = Environment.GetEnvironmentVariable("Game_GATEWAY_LIST");
    if (path is not null && File.Exists(path))
        return File.ReadAllText(path, Encoding.Unicode);

    return string.Join("\r\n", new[]
    {
        "Europe;Local (EU);127.0.0.1:20484;127.0.0.1;false",
        "America;Local (US);127.0.0.1:20483;127.0.0.1;false",
    }) + "\r\n";
}

static string? Find(string relative)
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null)
    {
        string candidate = Path.Combine(dir.FullName, relative);
        if (ClientFiles.Resolve(candidate) is not null) return candidate;
        dir = dir.Parent;
    }
    return null;
}
