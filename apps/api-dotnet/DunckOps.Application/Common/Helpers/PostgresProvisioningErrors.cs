using System.Text.Json;

namespace DunckOps.Application.Common.Helpers;

/// <summary>Public text for the PostgreSQL create/clone/import codes returned by the Docker agent.</summary>
public static class PostgresProvisioningErrors
{
    private static readonly Dictionary<string, (string Pt, string En)> Messages = new(StringComparer.Ordinal)
    {
        ["postgres.import_source_unreachable"] = (
            "A VPS não conseguiu conectar ao banco de origem. Confira endereço e porta e se o provedor de origem aceita conexões vindas do IP desta VPS. Nenhum dado foi alterado na origem.",
            "The VPS could not connect to the source database. Check the address and port, and that the source provider accepts connections from this VPS IP. No source data was changed."),
        ["postgres.import_source_auth_failed"] = (
            "O banco de origem recusou o acesso. Confira usuário, senha, nome do banco e as regras de acesso (SSL e IPs permitidos) na origem.",
            "The source database refused access. Check the user, password, database name and the access rules (SSL and allowed IPs) on the source."),
        ["postgres.import_source_export_failed"] = (
            "A conexão com a origem funcionou, mas a exportação falhou. Confira se o usuário pode ler todas as tabelas e, se a URL usar um pooler, tente o endereço direto do banco.",
            "The source connection worked, but the export failed. Check that the user can read every table and, if the URL uses a pooler, try the direct database address."),
        ["postgres.import_target_unreachable"] = (
            "O banco novo foi criado, mas a cópia não conseguiu conectar a ele dentro da VPS. Verifique se o firewall (ufw/iptables) bloqueia o tráfego entre containers Docker. O banco de origem não foi alterado e o container novo foi preservado.",
            "The new database was created, but the copy could not connect to it inside the VPS. Check whether the firewall (ufw/iptables) blocks traffic between Docker containers. The source database was not changed and the new container was preserved."),
        ["postgres.import_extensions_unavailable"] = (
            "O banco de origem usa extensões que o PostgreSQL de destino não oferece. Remova as extensões que não usa na origem ou crie um banco vazio e restaure sem elas. O container novo foi preservado.",
            "The source database uses extensions that the destination PostgreSQL does not offer. Remove unused extensions on the source, or create an empty database and restore without them. The new container was preserved."),
        ["postgres.import_restore_failed"] = (
            "Os dados foram exportados da origem, mas falharam ao ser gravados no banco novo. Confira espaço em disco e a versão de destino (igual ou maior que a origem). O container novo foi preservado e está incompleto: não o use.",
            "The data was exported from the source, but writing it to the new database failed. Check disk space and the destination version (same as the source or newer). The new container was preserved and is incomplete: do not use it."),
        ["postgres.import_validation_failed"] = (
            "A cópia terminou, mas a conferência entre origem e destino não passou. Não use o banco novo: ele foi preservado para análise.",
            "The copy finished, but the comparison between source and destination did not pass. Do not use the new database: it was preserved for analysis."),
        ["postgres.clone_name_in_use"] = (
            "Já existe um container nesta VPS com o nome escolhido, possivelmente deixado por uma tentativa anterior. Use outro nome ou, depois de conferir que ele não é necessário, remova o container antigo e tente de novo.",
            "A container with the chosen name already exists on this VPS, possibly left by a previous attempt. Use another name or, after checking that it is not needed, remove the old container and try again."),
        ["postgres.runtime_image_failed"] = (
            "Não foi possível preparar a imagem do PostgreSQL. Confira se a VPS acessa a internet (Docker Hub e GitHub) e tem espaço em disco. Nenhum banco foi criado.",
            "The PostgreSQL image could not be prepared. Check that the VPS can reach the internet (Docker Hub and GitHub) and has disk space. No database was created."),
        ["postgres.clone_not_ready_preserved"] = (
            "O container do banco foi criado, mas o PostgreSQL não ficou pronto a tempo. Confira memória, disco e os logs do container. Ele foi preservado.",
            "The database container was created, but PostgreSQL did not become ready in time. Check memory, disk and the container logs. It was preserved."),
        ["postgres.clone_not_writable_preserved"] = (
            "O PostgreSQL iniciou, mas não aceitou gravações a tempo. Confira os logs do container. Ele foi preservado.",
            "PostgreSQL started, but did not accept writes in time. Check the container logs. It was preserved."),
        ["postgres.clone_missing_wal_preserved"] = (
            "Falta um arquivo WAL necessário para chegar ao ponto escolhido. Escolha outro ponto ou o backup íntegro mais recente. O container foi preservado.",
            "A WAL file required to reach the chosen point is missing. Choose another point or the latest intact backup. The container was preserved."),
        ["postgres.clone_volume_exists_preserved"] = (
            "Já existe um volume de dados para este destino. Ele foi preservado; confira o conteúdo antes de tentar de novo.",
            "A data volume already exists for this destination. It was preserved; check its contents before trying again."),
    };

    private static readonly (string Pt, string En) ProvisioningFallback = (
        "Não foi possível criar o banco. Se um container novo tiver sido criado, ele foi preservado. Um administrador pode ver a causa técnica nos logs do worker e do docker-agent.",
        "The database could not be created. If a new container was created, it was preserved. An administrator can find the technical cause in the worker and docker-agent logs.");

    public static string Fallback => LocalizedText.Select(ProvisioningFallback.Pt, ProvisioningFallback.En);

    public static string? Describe(string? code) =>
        code is not null && Messages.TryGetValue(code, out var text) ? LocalizedText.Select(text.Pt, text.En) : null;

    /// <summary>Re-localizes a message already stored by a job (the worker has no request language).</summary>
    public static string? Localize(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return null;
        foreach (var (pt, en) in Messages.Values.Append(ProvisioningFallback))
            if (message == pt || message == en) return LocalizedText.Select(pt, en);
        return null;
    }

    /// <summary>Known code in an agent problem response; null for anything else (never returns provider text).</summary>
    public static string? CodeFromProblem(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try
        {
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.ValueKind != JsonValueKind.Object) return null;
            foreach (var field in new[] { "title", "detail" })
                if (json.RootElement.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String
                    && value.GetString() is { } code && Messages.ContainsKey(code))
                    return code;
        }
        catch (JsonException) { /* Not a problem document. */ }
        return null;
    }
}
