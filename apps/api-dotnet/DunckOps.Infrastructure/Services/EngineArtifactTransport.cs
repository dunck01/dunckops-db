using System.Net.Http.Json;
using System.Text.Json;
using DunckOps.Application.Interfaces;
using Microsoft.Extensions.Configuration;

namespace DunckOps.Infrastructure.Services;

public sealed class EngineArtifactTransport : IEngineArtifactTransport, IDisposable
{
    private const int MetadataLimit = 8 * 1024 * 1024;
    private readonly HttpClient client;
    private readonly IServerAgentTunnelClient? tunnel;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public EngineArtifactTransport(IConfiguration configuration, IServerAgentTunnelClient? tunnel = null)
    {
        this.tunnel = tunnel;
        var key = configuration["DOCKER_AGENT_KEY"];
        if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("DOCKER_AGENT_KEY is required.");
        if (!Uri.TryCreate(configuration["DOCKER_AGENT_URL"] ?? "http://docker-agent:8080", UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            (uri.Scheme == "http" && !uri.IsLoopback && uri.Host != "docker-agent"))
            throw new InvalidOperationException("Agent requires HTTPS or trusted local address.");
        client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        { BaseAddress = uri, Timeout = TimeSpan.FromHours(12) };
        client.DefaultRequestHeaders.Add("X-Agent-Key", key);
    }

    public async Task<EngineArtifactMetadata> InspectAsync(EngineArtifactSelector selector, CancellationToken cancellationToken)
    {
        if (selector.Target != null)
        {
            if (tunnel is null) throw new InvalidOperationException("Remote agent tunnel transport is not configured.");
            return await tunnel.ExecuteAsync(selector.Target, TimeSpan.FromMinutes(5), async (http, token) =>
            {
                using var req = Request("inspect", selector);
                using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token);
                EnsureSuccess(res);
                return await MetadataAsync(res, token);
            }, cancellationToken);
        }
        using var request = Request("inspect", selector);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        EnsureSuccess(response);
        return await MetadataAsync(response, cancellationToken);
    }

    public async Task ExportAsync(EngineArtifactSelector selector, Stream destination, CancellationToken cancellationToken)
    {
        RequireAnchor(selector);
        if (selector.Target != null)
        {
            if (tunnel is null) throw new InvalidOperationException("Remote agent tunnel transport is not configured.");
            await tunnel.ExecuteAsync(selector.Target, TimeSpan.FromHours(12), async (http, token) =>
            {
                using var req = Request("export", selector);
                using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token);
                await CopyArchiveResponseAsync(res, destination, token);
                return true;
            }, cancellationToken);
            return;
        }
        using var request = Request("export", selector);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        await CopyArchiveResponseAsync(response, destination, cancellationToken);
    }

    private static async Task CopyArchiveResponseAsync(HttpResponseMessage response, Stream destination, CancellationToken cancellationToken)
    {
        EnsureSuccess(response);
        if (response.Content.Headers.ContentType?.MediaType != "application/x-tar")
            throw new InvalidDataException("Agent did not return native TAR archive.");
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[65536];
        long size = 0;
        int count;
        while ((count = await source.ReadAsync(buffer, cancellationToken)) != 0)
        {
            size += count;
            if (size > EngineArtifactCrypto.MaximumPlainSize) throw new InvalidDataException("Artifact archive limit exceeded.");
            await destination.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
        }
    }

    public async Task<EngineArtifactMetadata> ImportAsync(EngineArtifactSelector selector, Stream archive, CancellationToken cancellationToken)
    {
        RequireAnchor(selector);
        if (selector.Target != null)
        {
            if (tunnel is null) throw new InvalidOperationException("Remote agent tunnel transport is not configured.");
            return await tunnel.ExecuteAsync(selector.Target, TimeSpan.FromHours(12), async (http, token) =>
            {
                using var req = Request("import", selector);
                req.Content = new StreamContent(new BorrowedStream(archive));
                req.Content.Headers.ContentType = new("application/x-tar");
                using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token);
                EnsureSuccess(res);
                return await MetadataAsync(res, token);
            }, cancellationToken);
        }
        using var request = Request("import", selector);
        // Agent owns only staging until request EOF and every declared digest is verified.
        request.Content = new StreamContent(new BorrowedStream(archive));
        request.Content.Headers.ContentType = new("application/x-tar");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        EnsureSuccess(response);
        return await MetadataAsync(response, cancellationToken);
    }

    public async Task DeleteAsync(EngineArtifactSelector selector, CancellationToken cancellationToken)
    {
        RequireAnchor(selector);
        if (selector.Kind != "snapshot" && selector.Engine is not ("mysql" or "mariadb" or "mongodb" or "cassandra")) throw new ArgumentException("Only leased sealed artifacts can be deleted.");
        if (selector.Target != null)
        {
            if (tunnel is null) throw new InvalidOperationException("Remote agent tunnel transport is not configured.");
            await tunnel.ExecuteAsync(selector.Target, TimeSpan.FromMinutes(15), async (http, token) =>
            {
                using var req = Request("delete", selector);
                using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token);
                EnsureSuccess(res);
                return true;
            }, cancellationToken);
            return;
        }
        using var request = Request("delete", selector);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        EnsureSuccess(response);
    }

    private static HttpRequestMessage Request(string operation, EngineArtifactSelector selector)
    {
        if (selector.CompanyId == Guid.Empty || selector.SnapshotId == Guid.Empty ||
            selector.Engine is not ("mysql" or "mariadb" or "mongodb" or "cassandra") ||
            selector.Kind is not ("snapshot" or "logs") ||
            (selector.Kind == "logs" && (selector.CollectionId == null || selector.CollectionId == Guid.Empty)) ||
            (selector.Kind == "snapshot" && selector.CollectionId != null) ||
            selector.ExpectedSourceContainerId.Length != 64 || !selector.ExpectedSourceContainerId.All(Hex) ||
            (selector.ExpectedManifestSha256 != null && (selector.ExpectedManifestSha256.Length != 64 || !selector.ExpectedManifestSha256.All(Hex))))
            throw new ArgumentException("Invalid native artifact selector.");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(selector, Json);
        if (bytes.Length > 16384) throw new ArgumentException("Artifact selector limit exceeded.");
        var request = new HttpRequestMessage(HttpMethod.Post, "api/engine-artifacts/" + operation);
        request.Headers.Add("X-Engine-Artifact-Selector", Convert.ToBase64String(bytes));
        return request;
    }

    private static bool Hex(char c) => c is >= '0' and <= '9' or >= 'a' and <= 'f';
    private static void RequireAnchor(EngineArtifactSelector selector)
    {
        if (selector.ExpectedManifestSha256 == null) throw new ArgumentException("Trusted catalog manifest anchor is required.");
    }

    private static void EnsureSuccess(HttpResponseMessage response)
    {
        // Never surface remote bodies, URLs, headers or native exceptions in job logs.
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException("Native artifact operation failed.", null, response.StatusCode);
    }

    private static async Task<EngineArtifactMetadata> MetadataAsync(HttpResponseMessage response, CancellationToken token)
    {
        if (response.Content.Headers.ContentLength > MetadataLimit) throw new InvalidDataException("Artifact metadata limit exceeded.");
        await using var source = await response.Content.ReadAsStreamAsync(token);
        using var body = new MemoryStream();
        var buffer = new byte[65536];
        int count;
        while ((count = await source.ReadAsync(buffer, token)) != 0)
        {
            if (body.Length + count > MetadataLimit) throw new InvalidDataException("Artifact metadata limit exceeded.");
            await body.WriteAsync(buffer.AsMemory(0, count), token);
        }
        return JsonSerializer.Deserialize<EngineArtifactMetadata>(body.GetBuffer().AsSpan(0, checked((int)body.Length)), Json)
            ?? throw new InvalidDataException("Invalid artifact metadata.");
    }

    public void Dispose() => client.Dispose();

    private sealed class BorrowedStream(Stream stream) : Stream
    {
        public override bool CanRead => stream.CanRead;
        public override bool CanSeek => stream.CanSeek;
        public override bool CanWrite => false;
        public override long Length => stream.Length;
        public override long Position { get => stream.Position; set => stream.Position = value; }
        public override int Read(byte[] buffer, int offset, int count) => stream.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => stream.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => stream.Seek(offset, origin);
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
