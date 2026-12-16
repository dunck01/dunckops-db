using DunckOps.Application.Common.Helpers;

namespace DunckOps.Application.Common.Exceptions;

public sealed class EngineProvisioningFailureException(string code, bool cleanupConfirmed)
    : DunckOps.Domain.Exceptions.BusinessException(code switch
    {
        "provisioning.cassandra_insufficient_memory" => LocalizedText.Select("Memória disponível insuficiente para o heap configurado do Apache Cassandra. Libere recursos ou reduza CASSANDRA_PROVISIONING_MAX_HEAP_MB.", "Insufficient available memory for the configured Apache Cassandra heap. Free resources or lower CASSANDRA_PROVISIONING_MAX_HEAP_MB."),
        "provisioning.cassandra_insufficient_disk" => LocalizedText.Select("Espaço em disco insuficiente para criar o node Apache Cassandra.", "Insufficient disk space to create the Apache Cassandra node."),
        "provisioning.cassandra_invalid_request" => LocalizedText.Select("Role ou keyspace Cassandra inválido, ou senha com menos de 12 caracteres.", "Invalid Cassandra role or keyspace, or password shorter than 12 characters."),
        "provisioning.engine_dormant" => LocalizedText.Select("Esta engine não está disponível nesta versão.", "This engine is not available in this version."),
        "provisioning.target_exited_during_bootstrap" => cleanupConfirmed
            ? LocalizedText.Select("O banco parou durante a inicialização. Nada foi exposto e o destino foi descartado; tente novamente.", "The database stopped during initialization. Nothing was exposed and the target was discarded; try again.")
            : LocalizedText.Select("O banco parou durante a inicialização e a remoção do destino não foi confirmada: ele pode permanecer e precisa de reconciliação.", "The database stopped during initialization and target removal was not confirmed: it may remain and needs reconciliation."),
        "provisioning.cassandra_reconciliation_required" => LocalizedText.Select("O node Apache Cassandra já aceitava conexões quando a verificação final falhou. O destino foi preservado e pode conter dados; revise-o antes de removê-lo ou tentar de novo.", "The Apache Cassandra node already accepted connections when the final verification failed. The target was preserved and may hold data; review it before removing it or retrying."),
        "provisioning.cassandra_authentication_not_enforced" or "provisioning.cassandra_default_role_not_disabled" or "provisioning.cassandra_user_timestamps_guardrail_missing"
            or "provisioning.cassandra_requested_role_unverified" or "provisioning.cassandra_bootstrap_failed" => cleanupConfirmed
            ? LocalizedText.Select("O node Apache Cassandra não confirmou autenticação, role padrão desativada e guardrail de timestamps. O destino foi descartado.", "The Apache Cassandra node did not confirm authentication, disabled default role and timestamp guardrail. The target was discarded.")
            : LocalizedText.Select("O node Apache Cassandra não confirmou autenticação, role padrão desativada e guardrail de timestamps. A remoção do destino não foi confirmada: ele pode permanecer e precisa de reconciliação.", "The Apache Cassandra node did not confirm authentication, disabled default role and timestamp guardrail. Target removal was not confirmed: it may remain and needs reconciliation."),
        "provisioning.runtime_unavailable" => LocalizedText.Select("Runtime da engine indisponível. Revise as imagens configuradas e atualize a instalação.", "Engine runtime unavailable. Review configured images and update the installation."),
        _ => LocalizedText.Select("Provisionamento não confirmado; consulte o estado da operação.", "Provisioning not confirmed; check the operation status.")
    }, code)
{
    public bool CleanupConfirmed { get; } = cleanupConfirmed;
}
