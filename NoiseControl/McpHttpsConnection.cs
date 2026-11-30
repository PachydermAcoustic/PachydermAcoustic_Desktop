// Pachyderm-Acoustic (GPL-3.0-or-later)
// Copyright (c) 2026 Open Research in Acoustical Science and Education, Inc.

using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace Pachyderm.Desktop.Noise;

internal sealed class McpHttpsConnection : IDisposable
{
    private readonly Process host;
    private Task stopping;
    internal bool IsRunning => stopping == null && !host.HasExited;

    private McpHttpsConnection(Process host) => this.host = host;

    internal static async Task<McpHttpsConnection> Start(McpHttpsOptions options, string key, string password)
    {
        options.Validate(key);
        string path = Path.Combine(AppContext.BaseDirectory, "McpHttps", "NoiseControl.McpHttps.dll");
        if (!File.Exists(path)) throw new FileNotFoundException("Build the HTTPS host first. See the desktop README.", path);
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.ArgumentList.Add(path);
        start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        start.ArgumentList.Add("--stdin");
        start.Environment["PACHYDERM_MCP_API_KEY"] = options.RequireApiKey ? key : "";
        start.Environment["PACHYDERM_MCP_CERTIFICATE_PASSWORD"] = password;
        var process = Process.Start(start) ?? throw new InvalidOperationException("Could not launch the HTTPS host.");
        var connection = new McpHttpsConnection(process);
        try
        {
            Task<string> errors = process.StandardError.ReadToEndAsync();
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(options));
            await process.StandardInput.FlushAsync();
            string ready = await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
            if (ready == null)
                throw new InvalidOperationException(await errors.WaitAsync(TimeSpan.FromSeconds(2)));
            if (!ready.StartsWith("READY ", StringComparison.Ordinal))
                throw new InvalidOperationException("The HTTPS host did not report readiness.");
            return connection;
        }
        catch { connection.Dispose(); throw; }
    }

    internal Task Stop() => stopping ??= StopHost();

    private async Task StopHost()
    {
        try { host.StandardInput.Close(); } catch (IOException) { }
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { await host.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                if (!host.HasExited) host.Kill(entireProcessTree: true);
                await host.WaitForExitAsync().ConfigureAwait(false);
            }
        }
        finally { host.Dispose(); }
    }

    public void Dispose() => _ = Stop();
}
