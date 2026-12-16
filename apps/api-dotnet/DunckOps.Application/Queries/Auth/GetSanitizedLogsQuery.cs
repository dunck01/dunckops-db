using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MediatR;
using Microsoft.Extensions.Logging;

namespace DunckOps.Application.Queries.Auth;

public record GetSanitizedLogsQuery(int MaxLines = 1000) : IRequest<SanitizedLogsDto>;

public record SanitizedLogsDto(
    string Logs,
    string FilePath,
    bool Found,
    string? ErrorMessage = null
);

public class GetSanitizedLogsQueryHandler : IRequestHandler<GetSanitizedLogsQuery, SanitizedLogsDto>
{
    private readonly ILogger<GetSanitizedLogsQueryHandler> _logger;

    public GetSanitizedLogsQueryHandler(ILogger<GetSanitizedLogsQueryHandler> logger)
    {
        _logger = logger;
    }

    public async Task<SanitizedLogsDto> Handle(GetSanitizedLogsQuery request, CancellationToken cancellationToken)
    {
        // Caminhos prováveis para encontrar o arquivo api.log
        var pathsToTry = new[]
        {
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "api.log"),
            Path.Combine(Directory.GetCurrentDirectory(), "api.log"),
            "/app/api.log", // Caminho comum dentro do container Docker
            Path.Combine(Directory.GetCurrentDirectory(), "..", "api.log") // Subindo um nível
        };

        string? foundPath = null;
        foreach (var path in pathsToTry)
        {
            if (File.Exists(path))
            {
                foundPath = path;
                break;
            }
        }

        if (foundPath == null)
        {
            _logger.LogWarning("Arquivo de log 'api.log' não foi encontrado em nenhum dos caminhos padrão.");
            return new SanitizedLogsDto(
                Logs: string.Empty,
                FilePath: string.Empty,
                Found: false,
                ErrorMessage: "Arquivo de log não encontrado no servidor."
            );
        }

        try
        {
            // Ler as últimas MaxLines linhas para evitar estourar a memória
            var lines = await File.ReadAllLinesAsync(foundPath, cancellationToken);
            var lastLines = lines.Length > request.MaxLines 
                ? lines[^request.MaxLines..] 
                : lines;

            var rawContent = string.Join(Environment.NewLine, lastLines);
            var sanitizedContent = SanitizeLogContent(rawContent);

            return new SanitizedLogsDto(
                Logs: sanitizedContent,
                FilePath: foundPath,
                Found: true
            );
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Falha ao ler ou higienizar o arquivo de log em {Path}", foundPath);
            return new SanitizedLogsDto(
                Logs: string.Empty,
                FilePath: foundPath,
                Found: false,
                ErrorMessage: $"Erro ao ler arquivo de log: {ex.Message}"
            );
        }
    }

    private static string SanitizeLogContent(string content)
    {
        if (string.IsNullOrWhiteSpace(content)) return content;

        // 1. Chaves privadas SSH
        content = Regex.Replace(content, 
            @"-----BEGIN [A-Z ]+ PRIVATE KEY-----[A-Za-z0-9+/=\s\n\r]+-----END [A-Z ]+ PRIVATE KEY-----", 
            "[REDACTED_PRIVATE_KEY]");

        // 2. Senhas em connection strings: Password=...; ou pwd=...; ou password=...
        content = Regex.Replace(content, 
            @"(?i)(password|pwd|pgpassword)\s*=\s*[^;'\s""]+", 
            "$1=[REDACTED]");

        // 3. PGPASSWORD=... nas chamadas de terminal
        content = Regex.Replace(content, 
            @"(?i)PGPASSWORD=\S+", 
            "PGPASSWORD=[REDACTED]");

        // 4. Tokens JWT no cabeçalho Authorization
        content = Regex.Replace(content, 
            @"(?i)Bearer\s+[A-Za-z0-9-_=]+\.[A-Za-z0-9-_=]+\.?[A-Za-z0-9-_+/=]*", 
            "Bearer [REDACTED]");

        // 5. Chaves de API no formato de string de configuração ou JSON
        content = Regex.Replace(content, 
            @"(?i)""(key|secret|apiKey|token|clientSecret|encryptedValue|coolifyApiKey)""\s*:\s*""[^""]+""", 
            "\"$1\":\"[REDACTED]\"");

        return content;
    }
}
