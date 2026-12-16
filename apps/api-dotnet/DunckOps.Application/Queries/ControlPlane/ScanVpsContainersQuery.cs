using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;
using DunckOps.Domain.Enums;
using System.Data.Common;

namespace DunckOps.Application.Queries.ControlPlane;

public record ScannedDatabaseDto
{
    public string ContainerId { get; init; } = string.Empty;
    public string ContainerName { get; init; } = string.Empty;
    public string ContainerImage { get; init; } = string.Empty;
    public string Engine { get; init; } = "postgresql";
    public string? Ports { get; init; }
    public string? IpAddress { get; init; }
    public bool IsDocker { get; init; }
    public DetectedDatabaseConfigDto Config { get; init; } = null!;
}

public record ScanVpsContainersQuery(Guid CompanyId, Guid UserId) : IRequest<IEnumerable<ScannedDatabaseDto>>;

public class ScanVpsContainersQueryHandler : IRequestHandler<ScanVpsContainersQuery, IEnumerable<ScannedDatabaseDto>>
{
    private readonly IDockerAgentRunner _dockerAgentRunner;
    private readonly IAuthorizationService _authorizationService;
    private readonly IApplicationDbContext _context;

    public ScanVpsContainersQueryHandler(IDockerAgentRunner dockerAgentRunner, IAuthorizationService authorizationService, IApplicationDbContext context)
    {
        _dockerAgentRunner = dockerAgentRunner;
        _authorizationService = authorizationService;
        _context = context;
    }

    public async Task<IEnumerable<ScannedDatabaseDto>> Handle(ScanVpsContainersQuery request, CancellationToken cancellationToken)
    {
        if (!await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
        {
            throw new ForbiddenException(LocalizedText.Select("Você não tem permissão para realizar a varredura de containers.", "You do not have permission to scan containers."));
        }

        var activeUser = await _context.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == request.UserId &&
            u.IsActive && u.Status == UserStatus.Active, cancellationToken) ?? throw new ForbiddenException();
        var hostAdmin = activeUser.SystemRole == SystemRole.SystemAdmin;
        var results = new List<ScannedDatabaseDto>();

        // 1. Varredura Bare-metal (Port Scan TCP local no Host)
        var bareMetalPorts = new[]
        {
            new { Port = 5432, Name = "PostgreSQL (Bare-metal)", Image = "Serviço local do Host", Engine = "postgresql" },
            new { Port = 3306, Name = "MySQL/MariaDB (Bare-metal)", Image = "Serviço local do Host", Engine = "mysql" },
            new { Port = 6379, Name = "Redis (Bare-metal)", Image = "Serviço local do Host", Engine = "redis" },
            new { Port = 27017, Name = "MongoDB (Bare-metal)", Image = "Serviço local do Host", Engine = "mongodb" }
        };

        // Escanear IPs que costumam referenciar o host local a partir de containers e da própria app
        var targetHosts = new[] { "localhost", "127.0.0.1", "172.17.0.1", "host.docker.internal" };

        foreach (var bmp in bareMetalPorts.Where(_ => hostAdmin))
        {
            bool detected = false;
            string detectedHost = "localhost";

            foreach (var host in targetHosts)
            {
                try
                {
                    using var cts = new CancellationTokenSource(100); // 100ms timeout por IP
                    using var client = new TcpClient();
                    
                    var connectTask = client.ConnectAsync(host, bmp.Port, cts.Token).AsTask();
                    var completedTask = await Task.WhenAny(connectTask, Task.Delay(100, cts.Token));

                    if (completedTask == connectTask && client.Connected)
                    {
                        detected = true;
                        detectedHost = host;
                        break;
                    }
                }
                catch
                {
                    // Ignora falhas individuais de conexão
                }
            }

            if (detected)
            {
                var config = new DetectedDatabaseConfigDto
                {
                    Engine = bmp.Engine,
                    DatabaseName = bmp.Engine == "postgresql" ? "postgres" : "",
                    Username = bmp.Engine == "postgresql" ? "postgres" : "",
                    Port = bmp.Port,
                    ConnectionString = bmp.Engine == "postgresql" 
                        ? $"postgresql://postgres:@{detectedHost}:{bmp.Port}/postgres" 
                        : "",
                    StorageProvider = null,
                    HasStorageConfig = false
                };

                results.Add(new ScannedDatabaseDto
                {
                    ContainerId = $"baremetal-{bmp.Port}",
                    ContainerName = $"{bmp.Name} - candidato TCP, autenticacao nao verificada",
                    ContainerImage = bmp.Image,
                    Engine = bmp.Engine,
                    Ports = bmp.Port.ToString(),
                    IpAddress = detectedHost,
                    IsDocker = false,
                    Config = config
                });
            }
        }

        // 2. Varredura Docker (Containers ativos no Host)
        try
        {
            var containers = await _dockerAgentRunner.ListContainersAsync(all: true, cancellationToken);
            
            var dockerTasks = containers.Select(async container =>
            {
                try
                {
                    // Ownership must be checked before inspecting credentials, including for host admins.
                    if (container.Labels?.TryGetValue("pitr.company-id", out var owner) == true)
                    {
                        if (owner != request.CompanyId.ToString("D")) return null;
                    }
                    else if (!hostAdmin) return null;

                    // Ignora os containers da própria plataforma (banco de dados do projeto, api, worker, etc) usando as labels oficiais
                    var isPlatformContainer = container.Labels != null && (
                        (container.Labels.TryGetValue("dunckops.managed", out var dVal) && dVal == "true") ||
                        (container.Labels.TryGetValue("pitr.role", out var role) &&
                            role != "postgres-branch" && role != "postgres-delayed-standby" &&
                            role != "database")
                    );

                    // Ignora docker-agent que pode não ter recebido label em versões antigas
                    if (isPlatformContainer || container.Name.Contains("docker-agent", StringComparison.OrdinalIgnoreCase))
                    {
                        return null;
                    }

                    var env = await _dockerAgentRunner.GetContainerEnvAsync(container.Id, cancellationToken);
                    var config = DatabaseConfigDetector.DetectFromEnv(env);

                    // Determina a engine pelo container e env
                    string engine = config.Engine;
                    if (container.Image.Contains("cassandra", StringComparison.OrdinalIgnoreCase) || container.Name.Contains("cassandra", StringComparison.OrdinalIgnoreCase))
                        engine = "cassandra";
                    else if (container.Image.Contains("mongo", StringComparison.OrdinalIgnoreCase) || container.Name.Contains("mongo", StringComparison.OrdinalIgnoreCase))
                        engine = "mongodb";
                    else if (container.Image.Contains("mariadb", StringComparison.OrdinalIgnoreCase) || container.Name.Contains("mariadb", StringComparison.OrdinalIgnoreCase))
                        engine = "mariadb";
                    else if (container.Image.Contains("mysql", StringComparison.OrdinalIgnoreCase) || container.Name.Contains("mysql", StringComparison.OrdinalIgnoreCase))
                        engine = "mysql";
                    else if (container.Image.Contains("postgres", StringComparison.OrdinalIgnoreCase) || container.Name.Contains("postgres", StringComparison.OrdinalIgnoreCase))
                        engine = "postgresql";

                    // Verifica se o container é um banco de dados
                    bool isDatabase = config.DatabaseName != null ||
                                      engine != "postgresql" ||
                                      container.Image.Contains("postgres", StringComparison.OrdinalIgnoreCase) ||
                                      container.Name.Contains("postgres", StringComparison.OrdinalIgnoreCase) ||
                                      container.Image.Contains("mysql", StringComparison.OrdinalIgnoreCase) ||
                                      container.Name.Contains("mysql", StringComparison.OrdinalIgnoreCase) ||
                                      container.Image.Contains("mariadb", StringComparison.OrdinalIgnoreCase) ||
                                      container.Name.Contains("mariadb", StringComparison.OrdinalIgnoreCase) ||
                                      container.Image.Contains("redis", StringComparison.OrdinalIgnoreCase) ||
                                      container.Name.Contains("redis", StringComparison.OrdinalIgnoreCase) ||
                                      container.Image.Contains("mongo", StringComparison.OrdinalIgnoreCase) ||
                                      container.Name.Contains("mongo", StringComparison.OrdinalIgnoreCase);

                    if (isDatabase)
                    {
                        string? dbName = config.DatabaseName;
                        string? username = config.Username;
                        string? password = config.Password;
                        int port = config.Port;

                        if (string.IsNullOrEmpty(dbName))
                        {
                            dbName = engine switch
                            {
                                "mongodb" => "admin",
                                // No default keyspace: the operator chooses an existing non-system keyspace.
                                "cassandra" => "",
                                "mysql" or "mariadb" => "testdb",
                                _ => "postgres"
                            };
                        }
                        if (string.IsNullOrEmpty(username))
                        {
                            username = engine switch
                            {
                                "cassandra" => "",
                                "mongodb" or "mysql" or "mariadb" => "root",
                                _ => "postgres"
                            };
                        }

                        var portMatch = System.Text.RegularExpressions.Regex.Match(container.Ports ?? "", @":(\d+)->" + port);
                        var mappedPort = portMatch.Success ? int.Parse(portMatch.Groups[1].Value) : port;

                        string? connString = null;
                        if (!string.IsNullOrEmpty(username) && engine != "cassandra")
                        {
                            var escapedUser = Uri.EscapeDataString(username);
                            var escapedPass = !string.IsNullOrEmpty(password) ? Uri.EscapeDataString(password) : "";
                            connString = engine switch
                            {
                                "mongodb" => $"mongodb://{escapedUser}:{escapedPass}@localhost:{mappedPort}/{dbName}?authSource=admin",
                                "mysql" or "mariadb" => $"mysql://{escapedUser}:{escapedPass}@localhost:{mappedPort}/{dbName}",
                                _ => $"postgresql://{escapedUser}:{escapedPass}@localhost:{mappedPort}/{dbName}"
                            };
                        }

                        var finalConfig = config with
                        {
                            Engine = engine,
                            DatabaseName = dbName,
                            Username = username,
                            Port = mappedPort,
                            ConnectionString = connString
                        };

                        return new ScannedDatabaseDto
                        {
                            ContainerId = container.Id,
                            ContainerName = container.Name,
                            ContainerImage = container.Image,
                            Engine = engine,
                            Ports = container.Ports,
                            IpAddress = container.IpAddress,
                            IsDocker = true,
                            Config = finalConfig
                        };
                    }
                }
                catch
                {
                    // Silencia erros individuais de inspeção de containers para não quebrar a varredura
                }
                return null;
            });

            var dockerResults = await Task.WhenAll(dockerTasks);
            results.AddRange(dockerResults.Where(r => r != null)!);
        }
        catch (Exception)
        {
            // Se o Docker Daemon não estiver ativo, falha silenciosamente mantendo as detecções TCP bare-metal
        }

        return results;
    }
}
