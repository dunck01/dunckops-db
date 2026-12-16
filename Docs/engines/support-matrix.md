# Engine Support Matrix

Esta matriz define o que o produto pode comunicar publicamente. MySQL, MariaDB e MongoDB possuem implementacoes experimentais opt-in; Apache Cassandra e experimental opt-in sem backup/PITR. Redis permanece em roadmap.

## Current Position

O produto e multi-engine por implementacao, com PostgreSQL como fluxo de producao estabelecido. Os demais perfis nao devem ser apresentados como prontos para producao.

| Engine | Backup | PITR | Restore para clone | SQL/schema browser | Status | Observacoes |
|---|---:|---:|---:|---:|---|---|
| PostgreSQL | Sim | Sim, via WAL | Sim | Sim | Suportado primeiro | Implementacao atual usa WAL-G e conceitos PostgreSQL |
| MongoDB | Sim, logico | Sim, replica set/oplog | Sim, alvo isolado | Parcial | Disponivel | Sem sharding; corte exclusivo e limites por perfil |
| MySQL | Sim, logico/fisico por perfil | Sim, binlog | Sim, alvo isolado | Parcial | Disponivel | Versoes/familias limitadas; perfil InnoDB; sem garantia de producao |
| MariaDB | Sim, logico/fisico por perfil | Sim, binlog | Sim, alvo isolado | Parcial | Disponivel | Versoes/familias limitadas; perfil InnoDB; sem garantia de producao |
| Redis | Futuro | Parcial | Parcial | Nao | Futuro | Recuperacao depende de RDB/AOF e configuracao de fsync |
| Cassandra | Sim, snapshot de keyspace (nodetool) | Sim, commitlog archiving | Restore verificado em node isolado | Sim (CQL somente leitura, editor por chave primaria) | Disponivel | 5.0.x node unico; sem counters/MV/triggers/UDF/UDA; cobertura PITR exige dois segmentos de commitlog fechados; snapshot nao atomico entre tabelas |

## Technical Capability Matrix

Esta matriz e o contrato minimo antes de iniciar programacao de qualquer adapter novo. Se uma celula estiver marcada como `bloqueante`, o adapter nao deve ser anunciado como suportado ate que a deteccao automatica exista no backend e a UI consiga refletir a limitacao.

| Engine | Topologia minima | Backup aceitavel | PITR real | Restore seguro | Credenciais minimas | Bloqueadores obrigatorios |
|---|---|---|---|---|---|---|
| PostgreSQL | Single node ou container com WAL archive | WAL-G full/incremental ou logico documentado | WAL archive habilitado e testado | Clone/novo volume, nunca sobrescrever origem | Backup/WAL, SQL read-only separado | `archive_mode`, storage S3/R2, permissao de restore, versao suportada |
| MongoDB | Replica set para PITR; standalone apenas dump/restore | `mongodump` ou snapshot fisico consistente | Oplog disponivel com janela suficiente | Nova instancia/novo db, sem sobrescrever origem | Backup role + read-only separado | Replica set, oplog window, authSource, sharding validado quando existir |
| MySQL | Single node com binlog para PITR | `mysqldump`, `mysqlpump` ou fisico homologado | Binlog habilitado, retido e com coordenadas | Nova instancia/schema isolado | Backup role + read-only separado | `log_bin`, retention, GTID/binlog position, engine InnoDB preferencial |
| MariaDB | Single node com binlog para PITR | `mariadb-dump` ou fisico homologado | Binlog habilitado e retido | Nova instancia/schema isolado | Backup role + read-only separado | Compatibilidade de binlog/GTID por versao, retention, engine InnoDB preferencial |
| Redis | Persistencia RDB/AOF conhecida | Copia de RDB/AOF ou snapshot externo | Somente se AOF permitir replay confiavel | Nova instancia isolada | ACL read/admin conforme operacao | AOF/RDB habilitado, fsync documentado, impacto de fork/snapshot |
| Cassandra | Cluster com snapshots coordenados | Snapshot + incremental backup por node | Commitlog archive por node | Cluster/keyspace isolado com validacao | Credencial operacional restrita | Topologia, tokens, keyspaces, commitlog archive, consistencia pos-restore |

## Public Wording

Use:

> PostgreSQL com fluxo de producao estabelecido; MySQL, MariaDB e MongoDB com perfis experimentais opt-in.

Avoid:

> Suporta qualquer banco de dados.

Avoid:

> PITR universal para todos os bancos.

## PostgreSQL Support Level

PostgreSQL e o primeiro engine oficial porque oferece um caminho claro para:

- Backup full.
- WAL archive.
- PITR.
- Restore para clone.
- SQL client.
- Schema/table browser.
- Metricas operacionais.

### PostgreSQL Backend Preconditions

Antes de cadastrar uma instancia PostgreSQL como suportada para backup, restore e PITR, o backend deve validar ou exigir explicitamente estas precondicoes:

| Area | Requisito minimo | Bloqueia PITR? | Observacoes operacionais |
|---|---|---:|---|
| Versao | PostgreSQL 13+ homologado | Sim, se fora da matriz | Versoes antigas podem ter diferencas de WAL, permissao e ferramentas WAL-G. |
| Rede | API/worker consegue acessar host e porta do PostgreSQL | Sim | Self-hosted deve liberar firewall/security group apenas para o DunckOps. |
| Storage | Bucket S3/R2 **ou** volume local `dunckops-local-backups` montado em `/backups` | Sim | S3 precisa de escrita/leitura/listagem. Local usa `WALG_FILE_PREFIX` no mesmo volume da API, worker e PostgreSQL. |
| WAL archive | `archive_mode=on` e `archive_command` funcional | Sim | Sem WAL archive confiavel nao existe PITR, apenas backup/restore do ultimo full. |
| WAL retention | Janela de WAL compativel com RPO/RTO contratado | Sim | Monitorar falhas de WAL e alertar quando `failed_wal_count` crescer. |
| Credencial backup | Usuario dedicado para backup/WAL, separado do app e do SQL Client | Sim | Nao reutilizar `postgres`, usuario de migracao ou usuario read-only interativo. |
| Credencial SQL Client | Usuario read-only dedicado | Nao | Necessario para browsing/query segura; write mode deve ficar bloqueado em producao. |
| Restore seguro | Diretório/instancia alvo isolado e permissao de criar clone | Sim | Nunca restaurar diretamente por cima da origem sem runbook manual aprovado. |
| SSH/runner | Runner local, SSH ou Docker Agent configurado conforme ambiente | Sim | Host key pinning e usuario SSH restrito sao obrigatorios em remoto. |

Checklist minimo de validacao pelo adapter PostgreSQL:

- Executar teste de conexao autenticado sem retornar connection string ou senha ao frontend.
- Detectar versao e expor em `DatabaseInstanceDto.version`.
- Detectar ou exigir declaracao de `archive_mode`/WAL archive antes de marcar `supportsPitr=true`.
- Confirmar caminho de storage e credencial WAL-G antes de permitir backup fisico/PITR.
- Bloquear restore/preview se o destino nao for isolado ou se a capability detectada negar clone/PITR.
- Registrar logs com correlation id e mascaramento de segredos para cada etapa de backup/restore.

## MongoDB Support Requirements

Para que MongoDB seja considerado suportado, o adapter precisa validar:

- Modo standalone, replica set ou sharded cluster.
- Se replica set/oplog esta disponivel para recuperacao pontual.
- Janela de oplog.
- Permissoes de backup e restore.
- Restore em nova instancia sem sobrescrever origem.

## MySQL/MariaDB Support Requirements

Para que MySQL/MariaDB seja considerado suportado, o adapter precisa validar:

- Binlog habilitado.
- Retencao de binlog suficiente.
- Coordenadas ou timestamps de restore.
- Estrategia de backup logico/fisico.
- Restore em nova instancia sem sobrescrever origem.

## Redis Support Requirements

Para Redis, a comunicacao deve ser mais cautelosa:

- Snapshot RDB e AOF nao equivalem automaticamente a PITR confiavel.
- A recuperacao depende da configuracao de persistencia e fsync.
- O produto deve apresentar restore como recuperacao por artefato, nao como PITR completo, salvo validacao especifica.

## Cassandra Support Requirements

Cassandra nao deve ser tratada como suporte inicial. Antes disso, o produto precisa de:

- Runbook por topologia.
- Snapshots por node.
- Incremental backups.
- Commitlog archiving.
- Restauracao por keyspace/tabela quando aplicavel.
- Validacao de consistencia depois do restore.

## Release Gate For A New Engine

Um engine so pode sair do status roadmap/experimental quando houver:

- Adapter implementado e registrado no `IEngineAdapterRegistry`.
- `DetectCapabilitiesAsync` cobrindo pre-condicoes e limitacoes reais do engine.
- Teste automatizado de conexao com credencial valida e credencial invalida.
- Teste automatizado de backup com artefato verificavel.
- Teste automatizado de restore para clone ou destino isolado.
- Teste automatizado de caminho negativo para feature sem capability.
- Documentacao de pre-condicoes, permissoes, versoes homologadas e limitacoes.
- UI baseada em capabilities, sem mostrar acoes indisponiveis.
- Runbook de incidentes especifico do engine.
- Checklist de seguranca revisado: segredos mascarados, logs sem connection string, RBAC aplicado.
- README e docs atualizados sem claims exagerados.
- Aprovacao manual de release com evidencias anexadas.

## Limites operacionais conhecidos (PostgreSQL)

Estes limites descrevem o comportamento **atual do orquestrador**, nao resultados medidos de 10/100/500 GB. Nao ha benchmark homologado nesta etapa.

| Area | Comportamento atual | Implicacao |
|---|---|---|
| Engine oficial | PostgreSQL 13+ em Docker/clone, WAL-G, PITR em S3 **e** storage local | MySQL/MariaDB/MongoDB possuem perfis experimentais |
| Restore | Apenas clone Docker isolado | Restore externo continua bloqueado |
| Timeout de backup/clone | Runtime de backup 12 h; clone 2 h; HTTP do agente 12 h (configuravel) | Operacoes grandes nao dependem mais de 5/10 minutos |
| Concorrencia | 1 backup e 1 restore por banco; 2 operacoes por host (`Jobs:MaxBackupsPerDatabase`, `Jobs:MaxRestoresPerDatabase`, `Jobs:MaxOperationsPerServer`) | Jobs extras sao adiados 1 minuto |
| Disco para clone | Exige tamanho estimado + 20% + 5 GiB livres no host do agente | Clone falha cedo se o disco nao couber |
| Worker Hangfire | Ate 8 workers (`Hangfire:WorkerCount`); filas `critical`, `restore`, `backup`, `replication`, `default` | Evita saturar o host com `ProcessorCount * 2` |
| Replicacao | Catalogo WAL/artefatos, WAL primeiro, lotes configuraveis (`Replication:WalBatchSize` padrao 200) | Nao lista o bucket inteiro a cada ciclo |
| Integridade | SHA-256 na primeira verificacao; reconciliação reusa hash se tamanho e `LastModified` nao mudaram | Restore nao trata evidencia antiga como "sem backup" |
| Metricas de storage | Soma de `WalArchiveArtifacts` + `BackupArtifacts`; listagem S3 so se o catalogo estiver vazio | Evita varrer 100 mil objetos a cada 5 minutos |
| RPO/RTO medidos | Nao medidos | Nao publicar SLA de 10/100/500 GB ate haver drill com carga real |

Para homologar faixa de tamanho: registrar tamanho fisico, comprimido, taxa WAL, hardware, rede, versao PostgreSQL, tempo por etapa e validacao de dados em clone. Ate la, comunicar apenas PostgreSQL-first com os limites acima.

Checklist formal de aceite:

| Gate | Evidencia exigida | Bloqueia release? |
|---|---|---:|
| Capabilities | Print/log do endpoint de database retornando flags corretas para ambiente suportado e nao suportado | Sim |
| Backup | Job completo com duracao, status, artefato e log sem segredo | Sim |
| Restore | Clone validado por query/checksum ou validacao equivalente do engine | Sim |
| PITR | Restore em timestamp intermediario validado, quando a capability for anunciada | Sim |
| RBAC | Viewer bloqueado para escrita, operator limitado, owner/admin auditados | Sim |
| UI | Abas, botoes e previews ocultos/desabilitados conforme capabilities | Sim |
| Observabilidade | Metricas e logs com correlation id para backup/restore/erro principal | Sim |
| Runbook | Procedimento de falha de backup, restore e storage revisado | Sim |
| Docs | README/docs sem promessa fora da matriz | Sim |
