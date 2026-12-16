# Operacoes Manuais Por Engine

A UI `/engine-operations` executa operacoes nativas no contexto da empresa
autenticada. Capturas (`physical-snapshot`, `snapshot`, `fullsnapshot`) usam
jobs duraveis, catalogo e publicacao criptografada no storage configurado na
origem registrada. A captura so conclui apos a publicacao; `native_completed`
nao comprova publicacao remota. As demais operacoes mantem seus fluxos nativos.
Nao implica failover automatico nem garantia geral de recuperacao. PostgreSQL
segue seu fluxo existente.

## Captura e recuperacao remota

- Registrar a origem em `/api/v1/engine-sources`, com storage do mesmo projeto.
- Informar o ID Docker canonico da origem.
- A UI submete a captura a `/api/v1/engine-jobs/`, com `publishRemote=true`, e
  acompanha o job. Fechar a pagina ou atingir o limite de espera nao cancela o job.
- Falha de publicacao nao autoriza repetir a captura; retomar a publicacao do
  mesmo job preserva identidade e evita duplicacao de efeitos nativos.
- Recuperacao explicita de replica sempre le e autentica a replica selecionada,
  mesmo se os artefatos locais ja existirem. Presenca local nao comprova storage.
- Publicacao/recuperacao de arquivos nao certifica restore: executar recuperacao
  nativa isolada e comparar dados antes de aprovar recuperabilidade.
- O fluxo classico de backups ainda nao integra o catalogo nativo. Nao executar
  previews com placeholders nem interpretar registros legados como evidencias.

- [MySQL/MariaDB](mysql-operations.md): perfis MySQL 8.4.11 e MariaDB 11.4.13
  ensaiados com restore, binlogs/PITR e standby; somente dentro dos limites descritos.
- [MongoDB](mongo-operations.md): perfil 8.0.12 com replica set autenticado,
  restore/PITR de corte exclusivo ensaiado; transacoes/retryable writes nao suportados.
- [Snapshots fisicos](physical-snapshots.md): base MySQL/MariaDB de instancia
  inteira; `prepared` nao significa restore validado.

## Preparacao Manual

Usuario admin, empresa e vinculo ativos. Origem previamente provisionada pelo operador, com labels exatas
`pitr.managed=true` e `pitr.company-id=<UUID-canonico-minusculo-da-empresa>`.
`DOCKER_ALLOW_ANY_CONTAINER` nao dispensa ownership. Confira versao, topologia,
TLS, privilegios e mounts no guia da engine antes de conceder labels.

API e agent devem receber `MULTI_ENGINE_OPERATIONS_ENABLED=true`; padrao `false`.
Snapshots fisicos exigem tambem `PHYSICAL_SNAPSHOTS_ENABLED=true`. Runtimes devem
estar instalados localmente e volume `DUNCKOPS_LOCAL_BACKUP_VOLUME` provisionado
conforme guia. Ferramentas Compose ficam no profile `tools`, excluido do start
padrao; use-o para build/pull, nao para iniciar servidores. Overrides de ferramentas
exigem imagem local existente. MySQL/MariaDB usam `MYSQL_RESTORE_SERVER_IMAGE=mysql:8.4.11`
e `MARIADB_RESTORE_SERVER_IMAGE=mariadb:11.4.13`. Install/update so baixam esses
servidores com multi-engine habilitado e `MULTI_ENGINE_RESTORE_SERVER_IMAGES_PULL=true`;
bundle offline de release os inclui sempre, sem habilitar operacoes.

Stop de collector/actor proprio continua permitido com flag desativada, mantendo autenticacao admin, empresa/vinculo ativos e ownership. Isso
nao libera novas operacoes, resume ou promocao. Stop nao remove origem nem arquivos
selados; timeout/cleanup desconhecido exige inspecao manual, nunca falso sucesso.
