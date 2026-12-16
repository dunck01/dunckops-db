using System;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;

namespace DunckOps.Application.Common.Helpers;

public static class DatabaseEngineSupport
{
    public static DatabaseEngine Resolve(string? requestedEngine, string? connectionString)
    {
        static DatabaseEngine Parse(string value) => value.Trim().ToLowerInvariant() switch
        {
            "postgres" or "postgresql" => DatabaseEngine.Postgresql,
            "mysql" => DatabaseEngine.Mysql,
            "mariadb" => DatabaseEngine.Mariadb,
            "mongodb" or "mongodb+srv" => DatabaseEngine.Mongodb,
            "redis" or "rediss" => DatabaseEngine.Redis,
            "cassandra" => DatabaseEngine.Cassandra,
            _ => throw new BusinessException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Engine de banco de dados desconhecida ou não suportada nesta versão.", "Unknown database engine or not supported in this version."))
        };

        var engine = string.IsNullOrWhiteSpace(requestedEngine) ? (DatabaseEngine?)null : Parse(requestedEngine);
        if (!string.IsNullOrWhiteSpace(connectionString)
            && Regex.IsMatch(connectionString.Trim(), @"^[a-zA-Z][a-zA-Z0-9+.-]*:"))
        {
            var trimmed = connectionString.Trim();
            var scheme = trimmed[..trimmed.IndexOf(':')];
            var uriEngine = Parse(scheme);
            if (!trimmed.StartsWith(scheme + "://", StringComparison.Ordinal)
                || !Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
                || (uriEngine != DatabaseEngine.Postgresql && string.IsNullOrWhiteSpace(uri.Host)))
                throw new BusinessException(DunckOps.Application.Common.Helpers.LocalizedText.Select("URI de conexão inválida.", "Invalid connection URI."));
            if (engine.HasValue && engine.Value != uriEngine)
            {
                if ((engine.Value == DatabaseEngine.Mariadb && uriEngine == DatabaseEngine.Mysql) ||
                    (engine.Value == DatabaseEngine.Mysql && uriEngine == DatabaseEngine.Mariadb))
                {
                    // MariaDB usa protocolo MySQL e vice-versa, mantém engine informada
                }
                else
                {
                    throw new BusinessException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Engine informada difere da URI de conexão.", "The provided engine differs from the connection URI."));
                }
            }
            else
            {
                engine = uriEngine;
            }
        }
        return engine ?? DatabaseEngine.Postgresql;
    }

    public static void EnsurePostgres(DatabaseEngine engine)
    {
        if (engine != DatabaseEngine.Postgresql)
            throw new BusinessException(LocalizedText.Select($"Operacao para engine {engine} nao suportada nesta versao.", $"Operation for engine {engine} is not supported in this version."));
    }
}
