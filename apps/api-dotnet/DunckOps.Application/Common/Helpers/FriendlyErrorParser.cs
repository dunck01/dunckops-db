using System;
using System.Text.RegularExpressions;
using DunckOps.Domain.Exceptions;

namespace DunckOps.Application.Common.Helpers;

public static class FriendlyErrorParser
{
    public static string Parse(Exception ex, string? context = null)
    {
        if (ex == null)
            return GetGenericMessage(context);

        if (ex is BusinessException || ex.GetType().Name == "BusinessException")
        {
            return Parse(ex.Message, context);
        }

        if (ex is OperationCanceledException)
        {
            return "Operação cancelada.";
        }

        if (ex is TimeoutException || 
            ex.Message.Contains("timeout", StringComparison.OrdinalIgnoreCase) || 
            ex.Message.Contains("timed out", StringComparison.OrdinalIgnoreCase))
        {
            return "Tempo esgotado ao aguardar resposta.";
        }

        if ((ex.Message.Contains("ssh", StringComparison.OrdinalIgnoreCase) &&
             (ex.Message.Contains("permission denied", StringComparison.OrdinalIgnoreCase) ||
              ex.Message.Contains("authentication", StringComparison.OrdinalIgnoreCase))) ||
            ex.Message.Contains("permission denied (publickey)", StringComparison.OrdinalIgnoreCase))
        {
            return "Credenciais SSH inválidas.";
        }

        if (ex.Message.Contains("ssh", StringComparison.OrdinalIgnoreCase) &&
            (ex.Message.Contains("connection refused", StringComparison.OrdinalIgnoreCase) ||
             ex.Message.Contains("could not connect", StringComparison.OrdinalIgnoreCase) ||
             ex.Message.Contains("no route to host", StringComparison.OrdinalIgnoreCase)))
        {
            return "Servidor SSH indisponível.";
        }

        if (ex.Message.Contains("connection refused", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("could not connect", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("no route to host", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("SocketException", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("npgsql", StringComparison.OrdinalIgnoreCase))
        {
            return "Banco de dados indisponível.";
        }

        if (ex.Message.Contains("no space left on device", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("disk full", StringComparison.OrdinalIgnoreCase))
        {
            return "Espaço em disco insuficiente.";
        }

        if (ex.Message.Contains("docker daemon", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("cannot connect to the Docker daemon", StringComparison.OrdinalIgnoreCase))
        {
            return "Serviço Docker indisponível.";
        }

        return Parse(ex.Message, context);
    }

    public static string Parse(string rawError, string? context = null)
    {
        if (PostgresProvisioningErrors.Localize(rawError) is { } known) return known;

        if (rawError?.Contains("postgres.clone_", StringComparison.OrdinalIgnoreCase) == true &&
            rawError.Contains("_preserved", StringComparison.OrdinalIgnoreCase))
        {
            return LocalizedText.Select(
                "A operação não foi concluída. Os recursos de destino existentes foram preservados; confira o job e reconcilie o estado antes de uma nova tentativa.",
                "The operation did not complete. Existing destination resources were preserved; check the job and reconcile the state before retrying.");
        }

        if (string.IsNullOrWhiteSpace(rawError))
        {
            return GetGenericMessage(context);
        }

        if (rawError.Contains("ssh", StringComparison.OrdinalIgnoreCase) &&
            (rawError.Contains("connection refused", StringComparison.OrdinalIgnoreCase) ||
             rawError.Contains("could not connect", StringComparison.OrdinalIgnoreCase) ||
             rawError.Contains("no route to host", StringComparison.OrdinalIgnoreCase)))
        {
            return "Servidor SSH indisponível.";
        }

        if (rawError.Contains("connection refused", StringComparison.OrdinalIgnoreCase) ||
            rawError.Contains("could not connect", StringComparison.OrdinalIgnoreCase) ||
            rawError.Contains("no route to host", StringComparison.OrdinalIgnoreCase) ||
            rawError.Contains("host not found", StringComparison.OrdinalIgnoreCase) ||
            rawError.Contains("name or service not known", StringComparison.OrdinalIgnoreCase))
        {
            return "Banco de dados indisponível.";
        }

        if (rawError.Contains("NoCredentialProviders", StringComparison.OrdinalIgnoreCase) ||
            rawError.Contains("InvalidAccessKeyId", StringComparison.OrdinalIgnoreCase) ||
            rawError.Contains("SignatureDoesNotMatch", StringComparison.OrdinalIgnoreCase) ||
            rawError.Contains("AccessDenied", StringComparison.OrdinalIgnoreCase))
        {
            return "Credenciais do storage inválidas.";
        }

        if (rawError.Contains("NoSuchBucket", StringComparison.OrdinalIgnoreCase) ||
            rawError.Contains("bucket", StringComparison.OrdinalIgnoreCase))
        {
            return "Bucket do storage não encontrado.";
        }

        if (rawError.Contains("Imagem de runtime de backup", StringComparison.OrdinalIgnoreCase) ||
            rawError.Contains("backup-runtime", StringComparison.OrdinalIgnoreCase))
        {
            return "Runtime de backup não está disponível.";
        }

        if (rawError.Contains("password authentication failed", StringComparison.OrdinalIgnoreCase) ||
            (rawError.Contains("role \"", StringComparison.OrdinalIgnoreCase) && rawError.Contains("does not exist", StringComparison.OrdinalIgnoreCase)))
        {
            return "Credenciais do banco inválidas.";
        }

        if (rawError.Contains("database \"", StringComparison.OrdinalIgnoreCase) && rawError.Contains("does not exist", StringComparison.OrdinalIgnoreCase))
        {
            return "Banco de dados não encontrado.";
        }

        if (rawError.Contains("no space left on device", StringComparison.OrdinalIgnoreCase) ||
            rawError.Contains("disk full", StringComparison.OrdinalIgnoreCase))
        {
            return "Espaço em disco insuficiente.";
        }

        if (rawError.Contains("timeout", StringComparison.OrdinalIgnoreCase) ||
            rawError.Contains("timed out", StringComparison.OrdinalIgnoreCase))
        {
            return "Tempo esgotado ao aguardar resposta.";
        }

        if (rawError.Contains("ssh", StringComparison.OrdinalIgnoreCase) &&
            (rawError.Contains("authentication", StringComparison.OrdinalIgnoreCase) || rawError.Contains("permission denied", StringComparison.OrdinalIgnoreCase)))
        {
            return "Credenciais SSH inválidas.";
        }

        if (rawError.Contains("docker daemon", StringComparison.OrdinalIgnoreCase) ||
            rawError.Contains("cannot connect to the Docker daemon", StringComparison.OrdinalIgnoreCase))
        {
            return "Serviço Docker indisponível.";
        }

        if (rawError.Contains("wal-g", StringComparison.OrdinalIgnoreCase) &&
            (rawError.Contains("backup-fetch", StringComparison.OrdinalIgnoreCase) || rawError.Contains("restore", StringComparison.OrdinalIgnoreCase)))
        {
            return "Não foi possível acessar os arquivos de backup.";
        }

        if (rawError.Contains("tracked backup or WAL artifacts", StringComparison.OrdinalIgnoreCase))
        {
            return "Existem metadados de backup ou WAL cujos objetos não estão mais disponíveis no storage de origem.";
        }

        if (rawError.Contains("permission denied", StringComparison.OrdinalIgnoreCase) ||
            rawError.Contains("access is denied", StringComparison.OrdinalIgnoreCase))
        {
            return "Permissão insuficiente para executar a operação.";
        }

        if (rawError.Contains("A cópia foi criada, mas a proteção completa ainda não foi comprovada", StringComparison.OrdinalIgnoreCase) ||
            rawError.Contains("The copy was created, but complete protection has not yet been proven", StringComparison.OrdinalIgnoreCase))
        {
            return LocalizedText.Select(
                "A cópia foi criada, mas a proteção completa ainda não foi comprovada. O destino foi preservado; verifique o backup e a cobertura WAL.",
                "The copy was created, but complete protection has not yet been proven. The destination was preserved; check the backup and WAL coverage.");
        }

        if (rawError.Contains("A cópia foi criada, mas a proteção não foi confirmada", StringComparison.OrdinalIgnoreCase) ||
            rawError.Contains("The copy was created, but protection was not confirmed", StringComparison.OrdinalIgnoreCase))
        {
            return LocalizedText.Select(
                "A cópia foi criada, mas a proteção não foi confirmada. O destino foi preservado; verifique a configuração antes de tentar novamente.",
                "The copy was created, but protection was not confirmed. The destination was preserved; check the configuration before retrying.");
        }

        if (rawError.Contains("A restauração do branch foi criada, mas a proteção", StringComparison.OrdinalIgnoreCase) ||
            rawError.Contains("The branch restore was created, but protection", StringComparison.OrdinalIgnoreCase))
        {
            return LocalizedText.Select(
                "A restauração do branch foi criada, mas a proteção completa ainda não foi comprovada. O destino foi preservado; verifique o backup e a cobertura WAL.",
                "The branch restore was created, but complete protection has not yet been proven. The destination was preserved; check the backup and WAL coverage.");
        }

        if (rawError is "O container de destino parou durante o restore." or "The target container stopped during the restore.")
            return LocalizedText.Select("O container de destino parou durante o restore.", "The target container stopped during the restore.");

        if (IsShortUserMessage(rawError))
        {
            return rawError.Trim();
        }

        return GetGenericMessage(context);
    }

    public static string? LocalizeJobError(string? code) => code == "physical_snapshot.reconciled_absent"
        ? LocalizedText.Select("O snapshot físico falhou e o agente confirmou que nenhum artefato permaneceu.",
            "The physical snapshot failed and the agent confirmed that no artifacts remained.")
        : PostgresProvisioningErrors.Localize(code) ?? code;

    private static bool IsShortUserMessage(string message)
    {
        if (message.Length > 160 || !Regex.IsMatch(message, @"^[A-Z\u00C0-\u00DCa-z\u00E0-\u00FC\s\d\.,:;\?\!\-\(\)'""]+$"))
        {
            return false;
        }

        return !Regex.IsMatch(message, @"\b(error|exception|failed|exit code|stack|trace|cannot|unable|invalid|not found)\b", RegexOptions.IgnoreCase);
    }

    private static string GetGenericMessage(string? context) => context?.ToLowerInvariant() switch
    {
        "backup" => LocalizedText.Select("Não foi possível concluir o backup.", "Unable to complete the backup."),
        "restore" => LocalizedText.Select(
            "Não foi possível concluir a restauração. Consulte os logs técnicos protegidos com o administrador.",
            "The restore could not be completed. Ask an administrator to inspect the protected technical logs."),
        "job" => LocalizedText.Select("Não foi possível concluir o job.", "Unable to complete the job."),
        _ => LocalizedText.Select("Não foi possível concluir a operação.", "Unable to complete the operation.")
    };
}
