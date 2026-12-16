using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace DunckOps.Application.Jobs;

public class DunckopsLocalBackupJob
{
    private readonly IDockerAgentRunner _dockerAgentRunner;
    private readonly IConfiguration _configuration;
    private readonly ILogger<DunckopsLocalBackupJob> _logger;

    public DunckopsLocalBackupJob(
        IDockerAgentRunner dockerAgentRunner,
        IConfiguration configuration,
        ILogger<DunckopsLocalBackupJob> logger)
    {
        _dockerAgentRunner = dockerAgentRunner;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Iniciando backup local automático do banco de dados de metadados da DunckOps Platform.");

        // Obter credenciais da string de conexão padrão
        var connectionString = _configuration.GetConnectionString("DefaultConnection");

        var host = "dunckops-db";
        var port = "5432";
        var database = "pitr";
        var username = "pitr";
        var password = "pitr-local";

        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            var parts = connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries);
            foreach (var part in parts)
            {
                var keyValue = part.Split('=', 2);
                if (keyValue.Length == 2)
                {
                    var key = keyValue[0].Trim().ToLowerInvariant();
                    var val = keyValue[1].Trim();
                    switch (key)
                    {
                        case "host": case "server": host = val; break;
                        case "port": port = val; break;
                        case "database": case "db": database = val; break;
                        case "username": case "user id": case "uid": username = val; break;
                        case "password": case "pwd": password = val; break;
                    }
                }
            }
        }

        var timestamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
        var backupFileName = $"dunckops-internal-backup-{timestamp}.sql.gz";
        
        var backupDirPath = "/backups/dunckops-internal-backups";
        var backupFilePath = $"{backupDirPath}/{backupFileName}";

        _logger.LogInformation("Executando pg_dump do banco '{Database}' no host '{Host}:{Port}' para o arquivo '{BackupFile}'.", database, host, port, backupFilePath);

        var env = new Dictionary<string, string>
        {
            ["PGHOST"] = host,
            ["PGPORT"] = port,
            ["PGDATABASE"] = database,
            ["PGUSER"] = username,
            ["PGPASSWORD"] = password
        };

        var prepareCmd = $"mkdir -p {backupDirPath}";
        await _dockerAgentRunner.RunBackupRuntimeCommandAsync(prepareCmd, env, cancellationToken);

        var backupCmd = $"bash -lc 'set -euo pipefail; pg_dump --no-owner --no-acl | gzip > {backupFilePath}'";
        
        var result = await _dockerAgentRunner.RunBackupRuntimeCommandAsync(backupCmd, env, cancellationToken);

        if (result.Code != 0)
        {
            _logger.LogError("Falha ao realizar o backup do banco de metadados local. Código de Saída: {ExitCode}. Erro: {StdErr}", result.Code, result.StdErr);
            throw new InvalidOperationException($"Falha ao gerar backup interno da DunckOps Platform: {result.StdErr}");
        }

        _logger.LogInformation("Backup do banco de metadados local gerado com sucesso: {BackupFile}.", backupFileName);

        // Realizar rotação mantendo apenas os 7 backups mais recentes
        try
        {
            if (Directory.Exists(backupDirPath))
            {
                var files = Directory.GetFiles(backupDirPath, "dunckops-internal-backup-*.sql.gz")
                     .Select(f => new FileInfo(f))
                     .OrderByDescending(f => f.CreationTimeUtc)
                     .ToList();

                if (files.Count > 7)
                {
                    var filesToDelete = files.Skip(7);
                    foreach (var file in filesToDelete)
                    {
                        file.Delete();
                        _logger.LogInformation("Backup interno antigo removido pela rotação: {FileName}", file.Name);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Erro ao realizar rotação de backups locais da DunckOps Platform.");
        }
    }
}
