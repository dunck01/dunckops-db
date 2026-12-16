using Docker.DotNet;
using Docker.DotNet.Models;
using Microsoft.AspNetCore.Http.Features;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

internal sealed class EngineArtifacts(IDockerClient docker, IConfiguration configuration, ILogger<EngineArtifacts> logger)
{
    private const int MetadataLimit = 8 * 1024 * 1024;
    private const long AbsoluteLimit = 1L << 40;
    private readonly SemaphoreSlim gate = new(1, 1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, MaxDepth = 64
    };

    public async Task<IResult> ExecuteAsync(string operation, HttpRequest http, CancellationToken cancellationToken)
    {
        var cfg = configuration;
        // Self-contained authentication must precede route-local body-limit changes.
        var agentKey = cfg["AGENT_KEY"];
        var presentedKey = http.Headers["X-Agent-Key"];
        if (string.IsNullOrWhiteSpace(agentKey)) return Error(503);
        if (presentedKey.Count != 1 || !EqualSecret(agentKey, presentedKey[0])) return Error(403);
        if (operation is not ("inspect" or "export" or "import" or "delete")) return Error(400);
        Selector selector;
        try
        {
            var header = http.Headers["X-Engine-Artifact-Selector"];
            if (header.Count != 1 || header[0] is not { Length: > 0 and <= 22000 }) return Error(400);
            var bytes = Convert.FromBase64String(header[0]!);
            if (bytes.Length > 16384 || Convert.ToBase64String(bytes) != header[0]) return Error(400);
            using var doc = JsonDocument.Parse(bytes);
            var fields = new[] { "companyId", "engine", "kind", "snapshotId", "collectionId",
                "expectedManifestSha256", "expectedSourceContainerId" };
            if (doc.RootElement.ValueKind != JsonValueKind.Object || doc.RootElement.EnumerateObject().Count() != fields.Length ||
                fields.Any(n => !doc.RootElement.TryGetProperty(n, out _))) return Error(400);
            selector = doc.RootElement.Deserialize<Selector>(Json)!;
            if (selector.CompanyId == Guid.Empty || selector.SnapshotId == Guid.Empty ||
                doc.RootElement.GetProperty("companyId").GetString() != selector.CompanyId.ToString("D") ||
                doc.RootElement.GetProperty("snapshotId").GetString() != selector.SnapshotId.ToString("D") ||
                selector.Engine is not ("mysql" or "mariadb" or "mongodb" or "cassandra") ||
                selector.Kind is not ("snapshot" or "logs") || !Hash(selector.ExpectedSourceContainerId) ||
                (selector.ExpectedManifestSha256 != null && !Hash(selector.ExpectedManifestSha256)) ||
                (operation != "inspect" && selector.ExpectedManifestSha256 == null) ||
                (selector.Kind == "snapshot" && selector.CollectionId != null) ||
                (selector.Kind == "logs" && (selector.CollectionId is null || selector.CollectionId == Guid.Empty ||
                    doc.RootElement.GetProperty("collectionId").GetString() != selector.CollectionId.Value.ToString("D"))) ||
                (operation == "delete" && selector.Kind != "snapshot" && selector.Engine is not ("mysql" or "mariadb" or "mongodb" or "cassandra")))
                return Error(400);
            if (operation == "import" && http.ContentType != "application/x-tar") return Error(400);
            if (operation != "import" && (http.ContentLength > 0 || http.Headers.ContainsKey("Transfer-Encoding"))) return Error(400);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or ArgumentException)
        { return Error(400); }

        long maximum = AbsoluteLimit;
        if (cfg["ENGINE_ARTIFACTS_MAX_BYTES"] is { } maxText &&
            (!long.TryParse(maxText, out maximum) || maximum is < 1 or > AbsoluteLimit)) return Error(503);
        var seconds = 43200;
        if (cfg["ENGINE_ARTIFACTS_TIMEOUT_SECONDS"] is { } timeoutText &&
            (!int.TryParse(timeoutText, out seconds) || seconds is < 1 or > 43200)) return Error(503);
        var archiveLimit = maximum + 64L * 1024 * 1024;
        if (operation == "import")
        {
            if (http.ContentLength > archiveLimit) return Error(413);
            var feature = http.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (feature is { IsReadOnly: false }) feature.MaxRequestBodySize = archiveLimit;
        }
        if (!gate.Wait(0)) return Error(409);
        var owner = Guid.NewGuid().ToString("N");
        string? runtimeId = null;
        var stage = "resolve_runtime";
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, http.HttpContext.RequestAborted);
        deadline.CancelAfter(TimeSpan.FromSeconds(seconds + 30));
        var token = deadline.Token;
        try
        {
            stage = "inspect_backup_volume";
            var volumeName = cfg["DUNCKOPS_LOCAL_BACKUP_VOLUME"] ?? "dunckops-local-backups";
            if (!Name(volumeName)) return Error(503);
            var volume = await docker.Volumes.InspectAsync(volumeName!, token);
            if (volume.Driver != "local" || volume.Options?.Count > 0) return Error(503);
            var image = await RuntimeImageCache.EnsureAsync(docker, cfg, cfg["ENGINE_ARTIFACTS_RUNTIME_IMAGE"] ??
                "dunckops-engine-artifacts-runtime:development", token);
            if (image.ID is null || !Regex.IsMatch(image.ID, "\\Asha256:[a-f0-9]{64}\\z") ||
                image.Config?.Volumes?.Count > 0) return Error(503);
            runtimeId = "pitr-engine-artifacts-" + owner;
            stage = "create_runtime_container";
            var created = await docker.Containers.CreateContainerAsync(new CreateContainerParameters
            {
                Name = runtimeId, Image = image.ID, User = "0:0", OpenStdin = true, StdinOnce = true,
                AttachStdin = true, AttachStdout = true, AttachStderr = true, Tty = false,
                Labels = new Dictionary<string, string> { ["pitr.engine-artifacts-runtime"] = owner },
                HostConfig = new HostConfig
                {
                    NetworkMode = "none", ReadonlyRootfs = true, CapDrop = ["ALL"],
                    CapAdd = operation == "import" ? ["CHOWN", "DAC_OVERRIDE", "FOWNER"] : ["DAC_READ_SEARCH", "DAC_OVERRIDE"],
                    SecurityOpt = ["no-new-privileges:true"], PidsLimit = 32, Memory = 256L * 1024 * 1024,
                    NanoCPUs = 1_000_000_000, LogConfig = new LogConfig { Type = "none" },
                    Tmpfs = new Dictionary<string, string> { ["/tmp"] = "rw,noexec,nosuid,size=32m,mode=1777" },
                    Mounts = [new Mount { Type = "volume", Source = volumeName, Target = "/backups",
                        ReadOnly = operation is "inspect" or "export", VolumeOptions = new VolumeOptions { NoCopy = true } }]
                }
            }, token);
            runtimeId = created.ID;
            using var attachConfiguration = new DockerClientConfiguration(docker.Configuration.EndpointBaseUri,
                credentials: new AttachTransport(), defaultHttpRequestHeaders: new Dictionary<string, string>
                { ["Connection"] = "Upgrade", ["Upgrade"] = "tcp" });
            using var attachClient = attachConfiguration.CreateClient();
            stage = "attach_stdout";
            using var output = await attachClient.Containers.AttachContainerAsync(runtimeId, false,
                new ContainerAttachParameters { Stream = true, Stdout = true, Stderr = true, Logs = "0" }, token);
            stage = "attach_stdin";
            using var input = await attachClient.Containers.AttachContainerAsync(runtimeId, false,
                new ContainerAttachParameters { Stream = true, Stdin = true, Logs = "0" }, token);
            stage = "start_runtime";
            if (!await docker.Containers.StartContainerAsync(runtimeId, new ContainerStartParameters(), token)) return Error(502);
            using var metadata = new MemoryStream();
            stage = "pump_runtime_streams";
            if (operation == "export") http.HttpContext.Response.ContentType = "application/x-tar";
            var write = FeedAsync();
            var read = DrainAsync();
            await Task.WhenAll(write, read);
            stage = "wait_runtime";
            var exit = await docker.Containers.WaitContainerAsync(runtimeId, token);
            if (exit.StatusCode != 0)
            {
                logger.LogWarning("Engine artifact runtime exited with restricted code {ExitCode}.", exit.StatusCode);
                if (http.HttpContext.Response.HasStarted) { http.HttpContext.Abort(); return Results.Empty; }
                return Error(exit.StatusCode switch { 40 => 400, 43 => 403, 44 => 404, 49 => 409, 54 => 504, _ => 422 });
            }
            if (operation == "export") return Results.Empty;
            using var result = JsonDocument.Parse(metadata.GetBuffer().AsMemory(0, checked((int)metadata.Length)));
            if (!ValidMetadata(result.RootElement, selector, maximum)) return Error(502);
            return Results.Json(result.RootElement.Clone());

            async Task FeedAsync()
            {
                try
                {
                    var payload = JsonSerializer.SerializeToUtf8Bytes(new
                    { operation, selector, maximumBytes = maximum, timeoutSeconds = seconds }, Json);
                    await input.WriteAsync(payload, 0, payload.Length, token);
                    await input.WriteAsync(new byte[] { 10 }, 0, 1, token);
                    if (operation == "import")
                    {
                        var chunk = new byte[65536];
                        long total = 0;
                        int count;
                        while ((count = await http.Body.ReadAsync(chunk, token)) != 0)
                        {
                            total += count;
                            if (total > archiveLimit) throw new InvalidDataException();
                            await input.WriteAsync(chunk, 0, count, token);
                        }
                        // Runtime publishes only after confirmed HTTP EOF, footer and input EOF.
                        var finish = "DKEA-IMPORT-COMPLETE\n"u8.ToArray();
                        await input.WriteAsync(finish, 0, finish.Length, token);
                    }
                    input.CloseWrite();
                }
                catch (Exception exception)
                {
                    logger.LogWarning("Engine artifact runtime input stream failed with exception type {FailureType}.",
                        exception.GetType().Name);
                    deadline.Cancel();
                    throw;
                }
            }

            async Task DrainAsync()
            {
                var outputStage = "read_docker_output";
                try
                {
                    var chunk = new byte[65536];
                    long total = 0, errors = 0;
                    while (true)
                    {
                        var part = await output.ReadOutputAsync(chunk, 0, chunk.Length, token);
                        if (part.EOF) break;
                        if (part.Target == MultiplexedStream.TargetStream.StandardError)
                        {
                            if ((errors += part.Count) > 65536) throw new InvalidDataException();
                            continue;
                        }
                        if (part.Target != MultiplexedStream.TargetStream.StandardOut) throw new InvalidDataException();
                        total += part.Count;
                        if (total > (operation == "export" ? archiveLimit : MetadataLimit)) throw new InvalidDataException();
                        if (operation == "export")
                        {
                            outputStage = "write_http_response";
                            await http.HttpContext.Response.Body.WriteAsync(chunk.AsMemory(0, part.Count), token);
                            outputStage = "read_docker_output";
                        }
                        else await metadata.WriteAsync(chunk.AsMemory(0, part.Count), token);
                    }
                }
                catch (Exception exception)
                {
                    logger.LogWarning("Engine artifact runtime output stream failed at stage {OutputStage} with exception type {FailureType}.",
                        outputStage, exception.GetType().Name);
                    deadline.Cancel();
                    throw;
                }
            }
        }
        catch (DockerImageNotFoundException) { return Error(503); }
        catch (DockerApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { return Error(503); }
        catch (OperationCanceledException)
        {
            if (http.HttpContext.Response.HasStarted) { http.HttpContext.Abort(); return Results.Empty; }
            return Error(504);
        }
        catch (Exception exception)
        {
            logger.LogWarning("Engine artifact operation failed at stage {Stage} with exception type {FailureType}.", stage,
                exception.GetType().Name);
            if (http.HttpContext.Response.HasStarted) { http.HttpContext.Abort(); return Results.Empty; }
            return Error(502);
        }
        finally
        {
            var removed = runtimeId is null;
            if (runtimeId is not null)
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                try
                {
                    var runtime = await docker.Containers.InspectContainerAsync(runtimeId, cleanup.Token);
                    if (runtime.Config.Labels.TryGetValue("pitr.engine-artifacts-runtime", out var value) && value == owner)
                    {
                        if (runtime.State.Running) await docker.Containers.StopContainerAsync(runtimeId,
                            new ContainerStopParameters { WaitBeforeKillSeconds = 10 }, cleanup.Token);
                        await docker.Containers.RemoveContainerAsync(runtimeId,
                            new ContainerRemoveParameters { Force = true, RemoveVolumes = false }, cleanup.Token);
                        removed = true;
                    }
                }
                catch (DockerContainerNotFoundException) { removed = true; }
                catch { /* Keep gate closed while an owned runtime may still exist. */ }
            }
            if (removed) gate.Release();
        }
    }

    private static bool ValidMetadata(JsonElement value, Selector s, long maximum)
    {
        if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Count() != 5 ||
            !value.TryGetProperty("manifestSha256", out var hash) || !Hash(hash.GetString()) ||
            (s.ExpectedManifestSha256 != null && hash.GetString() != s.ExpectedManifestSha256) ||
            !value.TryGetProperty("manifest", out var manifest) || manifest.ValueKind != JsonValueKind.Object ||
            !value.TryGetProperty("sizeBytes", out var size) || !size.TryGetInt64(out var bytes) || bytes < 0 || bytes > maximum ||
            !value.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.String ||
            !value.TryGetProperty("relativePath", out var path)) return false;
        var expected = s.Kind == "snapshot" ? s.Engine switch
        {
            "mysql" or "mariadb" => $"physical-snapshots/{s.CompanyId:N}/{s.SnapshotId:N}",
            "mongodb" => $"mongodb/{s.CompanyId:D}/snapshots/{s.SnapshotId:D}",
            _ => $"cassandra/{s.CompanyId:D}/snapshots/{s.SnapshotId:D}"
        } : s.Engine switch
        {
            "mysql" or "mariadb" => $"mysql-log-collections/{s.CompanyId:N}/{s.CollectionId:N}",
            "mongodb" => $"mongodb/{s.CompanyId:D}/collections/{s.CollectionId:D}",
            _ => $"cassandra/{s.CompanyId:D}/collections/{s.CollectionId:D}"
        };
        return path.GetString() == expected;
    }

    private static bool EqualSecret(string expected, string? presented) => presented != null && presented.Length <= 4096 &&
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(expected)), SHA256.HashData(Encoding.UTF8.GetBytes(presented)));
    private static bool Hash(string? value) => value != null && Regex.IsMatch(value, "\\A[a-f0-9]{64}\\z");
    private static bool Name(string? value) => value != null && value.Length <= 255 && Regex.IsMatch(value, "\\A[A-Za-z0-9][A-Za-z0-9_.-]{0,254}\\z");
    private static IResult Error(int status) => Results.Json(new { code = "engine_artifacts." + status, message = "Native artifact operation rejected or failed." }, statusCode: status);
    private sealed record Selector(Guid CompanyId, string Engine, string Kind, Guid SnapshotId, Guid? CollectionId,
        string? ExpectedManifestSha256, string ExpectedSourceContainerId);

    private sealed class AttachTransport : Credentials
    {
        public override bool IsTlsCredentials() => false;
        public override HttpMessageHandler GetHandler(HttpMessageHandler innerHandler) => new UpgradeResponseHandler(innerHandler);
    }
    private sealed class UpgradeResponseHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var response = await base.SendAsync(request, token);
            if (response.StatusCode == System.Net.HttpStatusCode.SwitchingProtocols) response.StatusCode = System.Net.HttpStatusCode.OK;
            return response;
        }
    }
}
