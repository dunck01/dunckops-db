namespace DunckOps.Application.Common.Helpers;

// Cassandra-only protocol allowlist. Never forward native diagnostics.
public static class CassandraOperationErrors
{
    private static readonly IReadOnlyDictionary<string, (string Pt, string En)> Texts =
        new Dictionary<string, (string, string)>(StringComparer.Ordinal)
        {
            ["cassandra_waiting_for_schema"] = ("Aguardando tabelas no keyspace. A proteção ainda não está pronta; uma nova tentativa será feita automaticamente.", "Waiting for tables in the keyspace. Protection is not ready; another attempt will run automatically."),
            ["cassandra_truncate_detected"] = ("Truncamento detectado. A cadeia de commitlog foi encerrada e exige um novo snapshot.", "Truncation detected. The commitlog chain ended and requires a new snapshot."),
            ["cassandra_node_restarted"] = ("O node Cassandra reiniciou. A cadeia foi encerrada e exige um novo snapshot.", "The Cassandra node restarted. The chain ended and requires a new snapshot."),
            ["cassandra_counter_tables_unsupported"] = ("Keyspaces com colunas counter não são suportados para snapshot e PITR neste perfil.", "Keyspaces with counter columns are not supported for snapshot and PITR in this profile."),
            ["cassandra_collector_already_running"] = ("Já existe um coletor Cassandra ativo para esta origem ou volume. Reconcilie-o antes de iniciar outro.", "An active Cassandra collector already exists for this source or volume. Reconcile it before starting another."),
            ["cassandra_snapshot_cleanup_failed"] = ("A limpeza do snapshot nativo falhou. Preserve os dados e confira a tag dunckops-<operationId> e o registro de limpeza no volume de backups.", "Native snapshot cleanup failed. Preserve the data and inspect tag dunckops-<operationId> and the cleanup record in the backup volume."),
            ["cassandra_insufficient_memory"] = ("Memória disponível insuficiente para o runtime Cassandra. Libere pelo menos 1,5 GiB antes de tentar novamente.", "Insufficient available memory for the Cassandra runtime. Free at least 1.5 GiB before retrying."),
            ["cassandra_source_state_unavailable"] = ("Não foi possível confirmar o estado de truncamento e reinício do Cassandra. A cadeia permanece bloqueada.", "Cassandra truncation and restart state could not be confirmed. The chain remains blocked."),
            ["cassandra_collection_state_unavailable"] = ("O estado final da coleta Cassandra não foi confirmado. Preserve o manifest e reconcilie a operação.", "The final Cassandra collection state could not be confirmed. Preserve the manifest and reconcile the operation."),
            ["collector_did_not_stop_cleanly"] = ("O coletor Cassandra terminou sem selar a cadeia. Não há cobertura PITR validada.", "The Cassandra collector exited without sealing the chain. PITR coverage is not validated."),
            ["schema_changed"] = ("O schema Cassandra mudou. A cadeia foi encerrada e exige um novo snapshot.", "The Cassandra schema changed. The chain ended and requires a new snapshot."),
            ["commitlog_chain_gap"] = ("Há uma lacuna na sequência de commitlog. A cadeia foi bloqueada; faça um novo snapshot.", "There is a gap in the commitlog sequence. The chain was blocked; take a new snapshot."),
            ["commitlog_archive_gap"] = ("Um segmento de commitlog não foi arquivado. A cadeia foi bloqueada; revise o espaço e faça um novo snapshot.", "A commitlog segment was not archived. The chain was blocked; check disk space and take a new snapshot."),
            ["commitlog_archiving_not_enabled"] = ("Commitlog archiving não está habilitado neste node Cassandra. Snapshot e verificação continuam disponíveis.", "Commitlog archiving is not enabled on this Cassandra node. Snapshot and verification remain available."),
            ["segment_hash_mismatch"] = ("O segmento de commitlog não corresponde ao SHA-256 do manifest. A cadeia foi bloqueada; preserve os artefatos.", "The commitlog segment does not match the manifest SHA-256. The chain was blocked; preserve the artifacts."),
            ["segment_path_invalid"] = ("Arquivo de commitlog inválido. A cadeia foi bloqueada; preserve os artefatos e confira a origem.", "Invalid commitlog file. The chain was blocked; preserve the artifacts and inspect the source."),
            ["views_not_supported"] = ("Keyspaces com views materializadas não são suportados para snapshot e PITR neste perfil.", "Keyspaces with materialized views are not supported for snapshot and PITR in this profile."),
            ["triggers_not_supported"] = ("Keyspaces com triggers não são suportados para snapshot e PITR neste perfil.", "Keyspaces with triggers are not supported for snapshot and PITR in this profile."),
            ["functions_not_supported"] = ("Keyspaces com funções definidas pelo usuário (UDF) não são suportados para snapshot e PITR neste perfil.", "Keyspaces with user-defined functions (UDF) are not supported for snapshot and PITR in this profile."),
            ["aggregates_not_supported"] = ("Keyspaces com agregações definidas pelo usuário (UDA) não são suportados para snapshot e PITR neste perfil.", "Keyspaces with user-defined aggregates (UDA) are not supported for snapshot and PITR in this profile."),
            ["unsupported_version"] = ("Versão do Cassandra não suportada. Este perfil exige Apache Cassandra 5.0.", "Unsupported Cassandra version. This profile requires Apache Cassandra 5.0."),
            ["unsupported_partitioner"] = ("Partitioner não suportado. Este perfil exige Murmur3Partitioner.", "Unsupported partitioner. This profile requires Murmur3Partitioner."),
            ["single_node_required"] = ("O cluster tem mais de um node. Este perfil aceita apenas node único.", "The cluster has more than one node. This profile accepts a single node only."),
            ["keyspace_not_found"] = ("Keyspace não encontrado na origem.", "Keyspace not found on the source."),
            ["invalid_keyspace"] = ("Nome de keyspace inválido ou reservado.", "Invalid or reserved keyspace name."),
            ["unsupported_table_name"] = ("O keyspace tem tabela com nome fora do padrão suportado (letras, números e _).", "The keyspace has a table name outside the supported pattern (letters, digits and _)."),
            ["unsupported_source_layout"] = ("O layout de diretórios da origem não é o esperado para um node criado pelo DunckOps.", "The source directory layout is not the one expected for a node created by DunckOps."),
            ["schema_changed_during_snapshot"] = ("O schema mudou durante o snapshot. Nenhum snapshot foi catalogado; uma nova tentativa é segura.", "The schema changed during the snapshot. No snapshot was cataloged; a new attempt is safe."),
            ["dataset_not_stable"] = ("Os dados mudaram durante a comparação. Repita a validação.", "Data changed during the comparison. Repeat the validation."),
            ["snapshot_exists"] = ("Já existe um snapshot com este identificador.", "A snapshot with this identifier already exists."),
            ["snapshot_path_invalid"] = ("Caminho do snapshot inválido. Preserve os artefatos e confira o volume de backups.", "Invalid snapshot path. Preserve the artifacts and inspect the backup volume."),
            ["snapshot_artifacts_invalid"] = ("Os artefatos do snapshot não conferem com o manifest.", "Snapshot artifacts do not match the manifest."),
            ["snapshot_hash_mismatch"] = ("Um arquivo do snapshot não corresponde ao SHA-256 do manifest. Preserve os artefatos.", "A snapshot file does not match the manifest SHA-256. Preserve the artifacts."),
            ["snapshot_identity_invalid"] = ("O manifest do snapshot não pertence a esta empresa ou operação.", "The snapshot manifest does not belong to this company or operation."),
            ["snapshot_schema_missing"] = ("O schema de uma tabela (schema.cql) está ausente no snapshot.", "A table schema (schema.cql) is missing from the snapshot."),
            ["snapshot_table_missing"] = ("Uma tabela do keyspace não apareceu no snapshot nativo.", "A keyspace table did not appear in the native snapshot."),
            ["schema_parse_failed"] = ("Não foi possível interpretar o schema do keyspace salvo no snapshot.", "The keyspace schema saved in the snapshot could not be parsed."),
            ["schema_statement_not_allowed"] = ("O schema salvo contém uma instrução fora do conjunto permitido para restauração.", "The saved schema contains a statement outside the set allowed for restore."),
            ["schema_restore_mismatch"] = ("O schema recriado no node isolado não corresponde ao snapshot.", "The schema recreated on the isolated node does not match the snapshot."),
            ["sstable_import_failed"] = ("A importação das sstables (nodetool import) falhou no node isolado.", "Importing the sstables (nodetool import) failed on the isolated node."),
            ["sstable_import_incomplete"] = ("A importação das sstables ficou incompleta no node isolado.", "Importing the sstables was incomplete on the isolated node."),
            ["target_start_failed"] = ("O node isolado de restauração não iniciou. Confira memória e espaço livres.", "The isolated restore node did not start. Check free memory and disk space."),
            ["target_not_empty"] = ("O diretório de restauração não estava vazio.", "The restore directory was not empty."),
            ["target_outside_coverage"] = ("O instante pedido está fora da cobertura: deve ser posterior ao fim do snapshot e até o fim da cobertura selada.", "The requested instant is outside coverage: it must be after the snapshot end and up to the sealed coverage end."),
            ["utc_whole_seconds_required"] = ("Informe o instante em UTC com segundos inteiros (AAAA-MM-DDTHH:mm:ssZ).", "Provide the instant in UTC with whole seconds (YYYY-MM-DDTHH:mm:ssZ)."),
            ["collection_not_sealed_or_invalid"] = ("A coleta não tem cobertura selada utilizável ou não pertence a este snapshot. Preserve os artefatos e confira a cadeia.", "The collection has no usable sealed coverage or does not belong to this snapshot. Preserve the artifacts and inspect the chain."),
            ["collection_empty"] = ("A coleta não tem segmentos de commitlog.", "The collection has no commitlog segments."),
            ["collection_source_mismatch"] = ("A coleta pertence a outra origem ou keyspace.", "The collection belongs to another source or keyspace."),
            ["segment_chain_invalid"] = ("A cadeia de segmentos de commitlog está inválida. Preserve os artefatos.", "The commitlog segment chain is invalid. Preserve the artifacts."),
            ["commitlog_unreadable"] = ("Um segmento de commitlog não pôde ser lido.", "A commitlog segment could not be read."),
            ["scratch_exists"] = ("Já existe um diretório temporário para esta operação. Reconcilie antes de repetir.", "A scratch directory already exists for this operation. Reconcile before retrying."),
            ["report_exists"] = ("Já existe um relatório para esta operação.", "A report already exists for this operation."),
            ["invalid_identity"] = ("Identificadores da operação inválidos.", "Invalid operation identifiers."),
            ["native_tool_failed"] = ("Uma ferramenta nativa do Cassandra (nodetool) falhou.", "A native Cassandra tool (nodetool) failed."),
            ["native_tool_timeout"] = ("Uma ferramenta nativa do Cassandra (nodetool) excedeu o tempo limite. Reconcilie antes de repetir.", "A native Cassandra tool (nodetool) timed out. Reconcile before retrying."),
            ["unsupported_operation"] = ("Operação Cassandra não suportada.", "Unsupported Cassandra operation."),
            ["cancelled"] = ("A operação Cassandra foi cancelada.", "The Cassandra operation was cancelled."),
            ["restore_target_mismatch"] = ("O conteúdo do banco restaurado não confere com os dados reconstruídos. O banco novo foi preservado para inspeção.", "The restored database content did not match the rebuilt data. The new database was preserved for inspection."),
            ["collection_failed"] = ("A coleta Cassandra falhou. Preserve os artefatos e confira o estado antes de tentar novamente.", "Cassandra collection failed. Preserve the artifacts and inspect the state before retrying."),
        };

    public static bool Known(string? code) => code is not null && Texts.ContainsKey(code);
    // Raised by the snapshot preflight before flush/snapshot: no native effect exists.
    public static bool SnapshotPrecondition(string? code) => code is "cassandra_counter_tables_unsupported" or "views_not_supported" or
        "triggers_not_supported" or "functions_not_supported" or "aggregates_not_supported" or "unsupported_version" or
        "unsupported_partitioner" or "single_node_required" or "keyspace_not_found" or "invalid_keyspace" or
        "unsupported_table_name" or "unsupported_source_layout" or "schema_changed_during_snapshot";
    // Raised by the agent before any runtime container exists: definitive, retry is safe after the cause is fixed.
    public static bool AdmissionRefusal(string? code) => code is "cassandra_insufficient_memory" or "cassandra_collector_already_running";
    public static bool DefinitiveRefusal(string operation, string? code) =>
        AdmissionRefusal(code) || operation == "snapshot" && SnapshotPrecondition(code);
    public static string PortugueseMessage(string code) => Texts.TryGetValue(code, out var text) ? text.Pt : "Operação Cassandra não confirmada. Reconcile antes de repetir.";
    // The collector shares the source network namespace: after a source restart it can never reconnect, so a
    // restart surfaces as source_state_unavailable. Renewal is safe: it takes and verifies a fresh base.
    public static bool RenewChain(string? code) => code is "schema_changed" or "cassandra_truncate_detected" or "cassandra_node_restarted" or
        "cassandra_source_state_unavailable" or "collection_failed" or "collector_did_not_stop_cleanly";
    public static string Message(string code) => Texts.TryGetValue(code, out var text)
        ? LocalizedText.Select(text.Pt, text.En)
        : LocalizedText.Select("Operação Cassandra não confirmada. Reconcilie antes de repetir.", "Cassandra operation unconfirmed. Reconcile before retrying.");
}
