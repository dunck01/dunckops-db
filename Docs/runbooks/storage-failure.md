# Runbook: Falha de Storage S3/R2

## Sinais

- Backup falha com bucket, S3, R2, access denied ou timeout.
- Preview de backup/restore nao consegue listar artefatos.
- WAL archive aumenta `failed_wal_count`.

## Acao Imediata

- Verificar endpoint, regiao, bucket e credenciais.
- Confirmar que a credencial permite `PutObject`, `GetObject`, `ListBucket` e delete conforme retencao.
- Testar conectividade do worker, nao apenas da maquina do operador.
- Pausar retencao destrutiva ate confirmar consistencia.

## Diagnostico

- Se `AccessDenied`: revisar policy e escopo do bucket.
- Se timeout: revisar DNS, proxy, firewall e endpoint custom.
- Se objeto ausente: checar prefixo/path e consistencia entre backup e restore.
- Se custo/limite: verificar quota, lifecycle rules e bloqueios do provedor.

## Recuperacao

- Corrigir storage config e executar teste pelo painel.
- Reexecutar backup full apos falha prolongada de WAL.
- Rotacionar credencial se houve exposicao.
- Registrar periodo sem WAL valido e recalcular RPO.
