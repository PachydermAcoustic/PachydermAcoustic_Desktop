// Pachyderm-Acoustic (GPL-3.0-or-later)
// Copyright (c) 2026 Open Research in Acoustical Science and Education, Inc.

using System.Net;
using System.IO;

namespace Pachyderm.Desktop.Noise;

internal sealed class McpHttpsOptions
{
    public string Endpoint { get; set; } = "https://localhost:8443/mcp";
    public string BindAddress { get; set; } = "127.0.0.1";
    public string CertificatePath { get; set; } = "";
    public bool RequireApiKey { get; set; } = true;
    public string ApiKeyHeader { get; set; } = "X-API-Key";

    internal Uri Validate(string key)
    {
        if (!Uri.TryCreate(Endpoint, UriKind.Absolute, out var endpoint) || endpoint.Scheme != "https" ||
            endpoint.AbsolutePath != "/mcp" || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0 ||
            endpoint.UserInfo.Length != 0 || endpoint.Port == 0)
            throw new ArgumentException("Enter an HTTPS endpoint ending in /mcp, without credentials, query or fragment.");
        if (!IPAddress.TryParse(BindAddress, out _))
            throw new ArgumentException("The bind address must be an IP address, for example 127.0.0.1 or 0.0.0.0.");
        if (!File.Exists(CertificatePath)) throw new ArgumentException("Select a TLS certificate file containing its private key (.pfx or .p12).");
        if (ApiKeyHeader != "X-API-Key" && ApiKeyHeader != "Authorization")
            throw new ArgumentException("Choose X-API-Key or Authorization for the API-key header.");
        if (RequireApiKey && (string.IsNullOrWhiteSpace(key) || key.Length < 32 || key.Any(char.IsWhiteSpace) || key.Any(c => c < 33 || c > 126)))
            throw new ArgumentException("Use an API key of at least 32 printable characters without spaces, or generate a new key.");
        return endpoint;
    }
}
