# Runbook: Backup Travado

## Sinais

- Job `backup` fica `pending` por mais de 15 minutos.
- Job `backup` fica `running` por mais de 6 horas.
- Alerta `JobDelayed` ou `WorkerSchedulerStalled` ativo.
- `LockExpiresAt` expirado em backup ainda pendente/em execucao.

## Acao Imediata

- Verificar `/health` e Hangfire Dashboard.
- Confirmar que o worker esta rodando e conectado ao mesmo banco da API.
- Verificar logs pelo `CorrelationId` do job.
- Confirmar conectividade com PostgreSQL de origem e storage S3/R2.
- Nao iniciar varios backups manuais do mesmo banco antes de entender o lock.

## Diagnostico

- Se pending: checar fila Hangfire, worker ausente ou scheduler parado.
- Se running: checar processo WAL-G/Docker/SSH no runner.
- Se falha de storage: testar credencial, bucket, endpoint e permissao de escrita/listagem.
- Se falha de credencial: rotacionar segredo e testar conexao.
- Se WAL: validar `archive_mode`, `archive_command`, espaco em disco e retencao.

## Recuperacao

- Reiniciar worker uma vez se ele estiver sem heartbeat.
- Corrigir credencial/storage e reexecutar backup pelo painel.
- Se lock expirou, liberar apenas apos confirmar que nao ha processo real em execucao.
- Registrar causa raiz e anexar logs sem segredos ao incidente.
