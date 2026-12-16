# Engine Adapters Architecture

O produto deve evoluir de uma plataforma DunckOps PostgreSQL-first para uma plataforma multi-engine de recuperabilidade. Para isso, cada banco precisa ser implementado por um adapter isolado, com capacidades declaradas explicitamente.

## Principle

Nao assumir que todos os bancos suportam o mesmo fluxo de backup, PITR e restore.

Cada engine deve responder:

- Como testar conexao.
- Como detectar versao, topologia e capacidades.
- Como executar backup.
- Como listar pontos de recuperacao.
- Como restaurar para clone.
- Quais metricas sao confiaveis.
- Quais pre-condicoes precisam existir para PITR.

## Adapter Contract

Interface conceitual:

```ts
type DatabaseEngine = 'postgres' | 'mongodb' | 'mysql' | 'mariadb' | 'redis' | 'cassandra';

type EngineCapabilities = {
  supportsLogicalBackup: boolean;
  supportsPhysicalBackup: boolean;
  supportsIncrementalBackup: boolean;
  supportsPitr: boolean;
  supportsCloneRestore: boolean;
  supportsSchemaBrowser: boolean;
  supportsSqlClient: boolean;
  requiresReplicaSet: boolean;
  requiresWalArchive: boolean;
  requiresBinlog: boolean;
  requiresCommitlogArchive: boolean;
  notes: string[];
};

type DatabaseEngineAdapter = {
  engine: DatabaseEngine;
  detectCapabilities(instance: DatabaseInstance): Promise<EngineCapabilities>;
  testConnection(instance: DatabaseInstance): Promise<ConnectionResult>;
  runBackup(job: BackupJob): Promise<BackupResult>;
  listRecoveryPoints(instance: DatabaseInstance): Promise<RecoveryPoint[]>;
  restoreToClone(job: RestoreJob): Promise<RestoreResult>;
  collectMetrics(instance: DatabaseInstance): Promise<EngineMetrics>;
};
```

## Capability-Driven UI

A interface deve se basear nas capacidades retornadas pelo adapter.

Exemplos:

- Se `supportsPitr=false`, a UI nao deve mostrar restore pontual como disponivel.
- Se `requiresReplicaSet=true`, a UI deve orientar o usuario a habilitar replica set antes de prometer PITR em MongoDB.
- Se `supportsCloneRestore=false`, restore deve ser tratado como runbook/manual ou recurso indisponivel.
- Se `supportsSqlClient=false`, o SQL client/table editor nao deve aparecer para aquele engine.

## PostgreSQL Adapter

Status: primeiro adapter oficial.

Capacidades esperadas:

- Teste via connection string.
- Backup com WAL-G.
- PITR via WAL archive.
- Restore para clone.
- Coleta de metricas basicas.
- SQL client e schema browser.

Pre-condicoes:

- Storage S3/R2 configurado.
- WAL archive funcional.
- Credenciais com permissao suficiente.
- Restore sempre direcionado para instancia/volume isolado.

## MongoDB Adapter

Status: planejado.

Capacidades possiveis:

- Backup com `mongodump` ou snapshot fisico conforme topologia.
- Restore com `mongorestore`.
- PITR apenas quando houver replica set/oplog suficiente ou mecanismo equivalente.

Pre-condicoes importantes:

- Replica set para PITR real.
- Janela de oplog conhecida.
- Validacao de topologia standalone/replica set/sharded.

## MySQL/MariaDB Adapter

Status: planejado.

Capacidades possiveis:

- Backup logico com `mysqldump` ou fisico com ferramenta dedicada.
- PITR via binlog quando habilitado.
- Restore para nova instancia.

Pre-condicoes importantes:

- Binlog habilitado e retido.
- Coordenadas de restore consistentes.
- Credenciais separadas para backup e leitura.

## Redis Adapter

Status: futuro.

Capacidades possiveis:

- Snapshot RDB.
- AOF para recuperacao aproximada.
- Restore para nova instancia.

Limitacao:

- PITR granular depende da configuracao de AOF, fsync e estrategia de persistencia.

## Cassandra Adapter

Status: futuro/experimental.

Capacidades possiveis:

- Snapshots por node.
- Incremental backups.
- Commitlog archiving.

Limitacao:

- Restore confiavel depende de topologia, tokens, keyspaces, consistencia e coordenacao por node. Nao deve ser prometido como recurso simples no MVP.

## Implementation Order

1. Manter PostgreSQL como adapter completo e robusto.
2. Extrair o codigo PostgreSQL atual para fronteiras de adapter.
3. Adicionar `engine` e `capabilities` aos contratos e schema.
4. Fazer a UI renderizar recursos com base em capabilities.
5. Implementar MongoDB como segundo adapter.
6. Implementar MySQL/MariaDB como terceiro adapter.
7. Avaliar Redis e Cassandra apenas depois de runbooks e testes especificos.

## Non-Negotiables

- Nenhum adapter deve expor segredos completos ao frontend.
- Restore destrutivo sobre origem continua fora do MVP.
- Todo adapter precisa de testes de backup, restore e falha.
- Toda promessa na documentacao deve refletir a matriz real de suporte.
