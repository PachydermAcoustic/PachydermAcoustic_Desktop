//'Pachyderm-Acoustic: Geometrical Acoustics for Rhinoceros (GPL)
//'
//'This file is part of Pachyderm-Acoustic.
//'
//'Copyright (c) 2008-2026, Open Research in Acoustical Science and Education, Inc. - a 501(c)3 nonprofit
//'Pachyderm-Acoustic is free software; you can redistribute it and/or modify
//'it under the terms of the GNU General Public License as published
//'by the Free Software Foundation; either version 3 of the License, or
//'(at your option) any later version.
//'Pachyderm-Acoustic is distributed in the hope that it will be useful,
//'but WITHOUT ANY WARRANTY; without even the implied warranty of
//'MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
//'GNU General Public License for more details.
//'
//'You should have received a copy of the GNU General Public
//'License along with Pachyderm-Acoustic; if not, write to the Free Software
//'Foundation, Inc., 675 Mass Ave, Cambridge, MA 02139, USA.

using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace Pachyderm.Desktop.Noise;

internal sealed class DuctMcpServer : IDisposable
{
    private const string PipePrefix = "Pachyderm-NoiseControl-MCP-";
    private static readonly string[] Versions = { "2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05" };
    private static readonly UTF8Encoding Utf8 = new(false);
    private readonly CancellationTokenSource shutdown = new();
    private readonly Task serving;

    internal DuctMcpServer(Func<string, JsonElement, CancellationToken, Task<object>> call)
    {
        var pipe = CreatePipe();
        serving = Serve(pipe, call, shutdown.Token);
    }

    internal static NamedPipeClientStream ClientPipe(int processId) =>
        new(".", PipePrefix + processId.ToString(CultureInfo.InvariantCulture), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private static NamedPipeServerStream CreatePipe() =>
        new(PipePrefix + Environment.ProcessId.ToString(CultureInfo.InvariantCulture), PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private static async Task Serve(NamedPipeServerStream pipe,
        Func<string, JsonElement, CancellationToken, Task<object>> call, CancellationToken token)
    {
        var clients = new List<Task>();
        try
        {
            while (!token.IsCancellationRequested)
            {
                using (token.Register(pipe.Dispose))
                    await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                // Each transport has its own connection. A persistent stdio client
                // must not prevent the HTTPS bridge from reaching the same tools.
                clients.Add(ServeClient(pipe, call, token));
                clients.RemoveAll(client => client.IsCompletedSuccessfully);
                pipe = CreatePipe();
            }
        }
        catch (Exception error) when (token.IsCancellationRequested &&
            error is OperationCanceledException or ObjectDisposedException or IOException) { }
        finally
        {
            pipe.Dispose();
            await Task.WhenAll(clients).ConfigureAwait(false);
        }
    }

    private static async Task ServeClient(NamedPipeServerStream pipe,
        Func<string, JsonElement, CancellationToken, Task<object>> call, CancellationToken token)
    {
        using (pipe)
        using (token.Register(pipe.Dispose))
        {
            try
            {
                using var reader = new StreamReader(pipe, Utf8, leaveOpen: true);
                using var writer = new StreamWriter(pipe, Utf8, leaveOpen: true) { AutoFlush = true };
                string line;
                while ((line = await reader.ReadLineAsync(token).ConfigureAwait(false)) != null)
                {
                    var response = await Dispatch(line, call, token).ConfigureAwait(false);
                    if (response != null)
                        await writer.WriteLineAsync(JsonSerializer.Serialize(response).AsMemory(), token).ConfigureAwait(false);
                }
            }
            catch (IOException) { }
            catch (Exception error) when (token.IsCancellationRequested &&
                error is OperationCanceledException or ObjectDisposedException) { }
        }
    }

    private static async Task<object> Dispatch(string line,
        Func<string, JsonElement, CancellationToken, Task<object>> call, CancellationToken token)
    {
        JsonElement request;
        try
        {
            using var document = JsonDocument.Parse(line);
            request = document.RootElement.Clone();
        }
        catch (JsonException) { return Error(null, -32700, "Invalid JSON."); }

        if (request.ValueKind != JsonValueKind.Object ||
            Get(request, "jsonrpc").ToString() != "2.0" ||
            Get(request, "method").ValueKind != JsonValueKind.String)
            return Error(null, -32600, "Invalid JSON-RPC request.");

        var id = Get(request, "id");
        if (id.ValueKind == JsonValueKind.Undefined) return null;
        if (id.ValueKind is not (JsonValueKind.String or JsonValueKind.Number or JsonValueKind.Null))
            return Error(null, -32600, "Invalid request ID.");

        var parameters = Get(request, "params");
        string method = request.GetProperty("method").GetString();
        switch (method)
        {
            case "initialize":
                string version = Get(parameters, "protocolVersion").ToString();
                return Result(id, new
                {
                    protocolVersion = Versions.Contains(version) ? version : Versions[0],
                    capabilities = new { tools = new { } },
                    serverInfo = new { name = "pachyderm-noise-control", version = "1.0.0" },
                    instructions = "Read the worksheet and component catalog before editing. For drawing-based work, read plans using your client's PDF/image capabilities. Identify the sheet, scale and units, trace duct connections and elevation changes, and resolve missing dimensions, flows and equipment data with the user. Explain assumptions and distinguish plan markings from acoustic defaults. Apply connected edits in one batch using the revision you read. Changes affect the open model; save it from Noise Control."
                });
            case "ping":
                return Result(id, new { });
            case "tools/list":
                return Result(id, new { tools = DuctMcpTools.Definitions });
            case "tools/call":
                string name = Get(parameters, "name").ToString();
                if (!DuctMcpTools.Definitions.Any(tool => tool.Name == name))
                    return Error(id, -32602, "Unknown tool.");
                try
                {
                    var value = await call(name, Get(parameters, "arguments"), token).ConfigureAwait(false);
                    return Result(id, new { content = new[] { new { type = "text", text = JsonSerializer.Serialize(value, DuctMcpTools.Json) } } });
                }
                catch (Exception error) when (!token.IsCancellationRequested)
                {
                    return Result(id, new { isError = true, content = new[] { new { type = "text", text = error.Message } } });
                }
            default:
                return Error(id, -32601, "Method not found.");
        }
    }

    private static JsonElement Get(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property) ? property : default;

    private static object Result(JsonElement id, object result) => new { jsonrpc = "2.0", id, result };
    private static object Error(JsonElement? id, int code, string message) => new { jsonrpc = "2.0", id, error = new { code, message } };

    internal bool IsRunning => !serving.IsCompleted;

    public void Dispose()
    {
        shutdown.Cancel();
        _ = serving.ContinueWith(task => { _ = task.Exception; shutdown.Dispose(); }, TaskScheduler.Default);
    }

    internal static int Bridge(string[] args)
    {
        using var error = new StreamWriter(Console.OpenStandardError(), Utf8) { AutoFlush = true };
        if (args.Length != 2 || !int.TryParse(args[1], out int processId) || processId <= 0)
        {
            error.WriteLine("Usage: NoiseControl --mcp-stdio <Noise Control process ID>");
            return 2;
        }

        try { return Relay(processId).GetAwaiter().GetResult(); }
        catch (Exception ex)
        {
            error.WriteLine($"Noise Control MCP connection failed: {ex.Message}");
            return 1;
        }
    }

    private static async Task<int> Relay(int processId)
    {
        using var pipe = ClientPipe(processId);
        await pipe.ConnectAsync(10000).ConfigureAwait(false);
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        using var stop = new CancellationTokenSource();
        Task incoming = input.CopyToAsync(pipe, stop.Token);
        Task outgoing = pipe.CopyToAsync(output, stop.Token);
        try { await await Task.WhenAny(incoming, outgoing).ConfigureAwait(false); }
        finally { stop.Cancel(); }
        return 0;
    }
}
