// Pachyderm-Acoustic (GPL-3.0-or-later)
// Copyright (c) 2026 Open Research in Acoustical Science and Education, Inc.

using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Pachyderm.Desktop.Noise;

// Forward to the existing same-user pipe. This host owns no worksheet,
// calculation, tool definitions or JSON-RPC dispatcher.
try
{
    if (args.Length != 2 || !int.TryParse(args[0], out int processId) || processId <= 0)
        throw new ArgumentException("Usage: dotnet NoiseControl.McpHttps.dll <desktop process ID> <settings.json|--stdin>");
    string settings = args[1] == "--stdin" ? await Console.In.ReadLineAsync() : await File.ReadAllTextAsync(args[1]);
    var options = JsonSerializer.Deserialize<McpHttpsOptions>(settings) ?? throw new ArgumentException("HTTPS settings are missing.");
    string apiKey = Environment.GetEnvironmentVariable("PACHYDERM_MCP_API_KEY") ?? "";
    string password = Environment.GetEnvironmentVariable("PACHYDERM_MCP_CERTIFICATE_PASSWORD") ?? "";
    Environment.SetEnvironmentVariable("PACHYDERM_MCP_API_KEY", null);
    Environment.SetEnvironmentVariable("PACHYDERM_MCP_CERTIFICATE_PASSWORD", null);
    Uri endpoint = options.Validate(apiKey);
    byte[] keyHash = SHA256.HashData(Encoding.UTF8.GetBytes(apiKey));
    // Windows Schannel needs the normal key-container lifetime for server TLS.
    // Disposing the certificate releases it; no trust-store installation occurs.
    using var certificate = new X509Certificate2(options.CertificatePath, password, X509KeyStorageFlags.DefaultKeySet);
    password = null;
    if (!certificate.HasPrivateKey || DateTime.Now < certificate.NotBefore || DateTime.Now > certificate.NotAfter)
        throw new ArgumentException("The TLS certificate needs a private key and must be within its validity period.");
    using var parent = Process.GetProcessById(processId);
    if (parent.HasExited) throw new ArgumentException("The Noise Control window is no longer running.");

    var builder = WebApplication.CreateSlimBuilder();
    builder.Logging.ClearProviders();
    builder.WebHost.ConfigureKestrel(server =>
    {
        server.AddServerHeader = false;
        server.Limits.MaxRequestBodySize = 1024 * 1024;
        server.Limits.MaxRequestHeadersTotalSize = 16 * 1024;
        server.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(15);
        server.Listen(IPAddress.Parse(options.BindAddress), endpoint.Port, listen =>
            listen.UseHttps(certificate, https => https.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13));
    });
    await using var app = builder.Build();
    using var requests = new SemaphoreSlim(8);
    string origin = endpoint.GetLeftPart(UriPartial.Authority);
    string[] versions = { "2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05" };
    app.Run(async context =>
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        if (!string.Equals(context.Request.Host.Value, endpoint.Authority, StringComparison.OrdinalIgnoreCase) ||
            (context.Request.Headers.TryGetValue("Origin", out var suppliedOrigin) &&
                !string.Equals(suppliedOrigin.ToString(), origin, StringComparison.OrdinalIgnoreCase)))
        { context.Response.StatusCode = 403; return; }
        if (options.RequireApiKey)
        {
            string supplied = context.Request.Headers[options.ApiKeyHeader].ToString();
            if (options.ApiKeyHeader == "Authorization")
                supplied = supplied.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? supplied[7..] : "";
            if (!CryptographicOperations.FixedTimeEquals(keyHash, SHA256.HashData(Encoding.UTF8.GetBytes(supplied))))
            {
                context.Response.StatusCode = 401;
                context.Response.Headers.WWWAuthenticate = options.ApiKeyHeader == "Authorization" ? "Bearer realm=\"Pachyderm\"" : "ApiKey realm=\"Pachyderm\"";
                return;
            }
        }
        if (context.Request.Path != "/mcp") { context.Response.StatusCode = 404; return; }
        if (context.Request.Method != "POST")
        {
            // Stateless JSON responses: no unsolicited SSE stream or sessions.
            context.Response.StatusCode = 405;
            context.Response.Headers.Allow = "POST";
            return;
        }
        if (!string.Equals(context.Request.ContentType?.Split(';')[0].Trim(), "application/json", StringComparison.OrdinalIgnoreCase))
        { context.Response.StatusCode = 415; return; }
        string version = context.Request.Headers["MCP-Protocol-Version"].ToString();
        if (version.Length > 0 && !versions.Contains(version)) { context.Response.StatusCode = 400; return; }
        if (!await requests.WaitAsync(0, context.RequestAborted))
        { context.Response.StatusCode = 429; context.Response.Headers.RetryAfter = "1"; return; }
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, app.Lifetime.ApplicationStopping);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            JsonElement request;
            try
            {
                using var document = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: timeout.Token);
                request = document.RootElement.Clone();
            }
            catch (JsonException)
            {
                context.Response.StatusCode = 400;
                await context.Response.WriteAsJsonAsync(new { jsonrpc = "2.0", id = (object)null,
                    error = new { code = -32700, message = "Invalid JSON." } }, context.RequestAborted);
                return;
            }
            catch (BadHttpRequestException error)
            { context.Response.StatusCode = error.StatusCode; return; }
            if (request.ValueKind != JsonValueKind.Object || !request.TryGetProperty("jsonrpc", out var rpc) || rpc.ToString() != "2.0" ||
                !request.TryGetProperty("method", out var method) || method.ValueKind != JsonValueKind.String)
            { context.Response.StatusCode = 400; return; }
            bool notification = !request.TryGetProperty("id", out _);
            using var pipe = new NamedPipeClientStream(".", "Pachyderm-NoiseControl-MCP-" + processId,
                PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            using var interrupt = timeout.Token.Register(pipe.Dispose);
            await pipe.ConnectAsync(timeout.Token);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(pipe, new UTF8Encoding(false), leaveOpen: true);
            await writer.WriteLineAsync(request.GetRawText().AsMemory(), timeout.Token);
            if (notification) { context.Response.StatusCode = 202; return; }
            string response = await reader.ReadLineAsync(timeout.Token);
            if (response == null) throw new IOException("The desktop connection closed.");
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(response, context.RequestAborted);
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException)
        {
            if (!context.RequestAborted.IsCancellationRequested)
            {
                context.Response.StatusCode = 503;
                await context.Response.WriteAsync("The desktop MCP connection is unavailable or timed out.", context.RequestAborted);
            }
        }
        finally { requests.Release(); }
    });
    _ = Task.Run(async () =>
    {
        try { await parent.WaitForExitAsync(app.Lifetime.ApplicationStopping); app.Lifetime.StopApplication(); }
        catch (OperationCanceledException) { }
    });
    await app.StartAsync();
    if (args[1] == "--stdin")
        _ = Task.Run(async () => { await Console.In.ReadLineAsync(); app.Lifetime.StopApplication(); });
    Console.WriteLine("READY " + endpoint);
    await Console.Out.FlushAsync();
    await app.WaitForShutdownAsync();
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine("MCP HTTPS could not start: " + error.Message);
    return 1;
}
