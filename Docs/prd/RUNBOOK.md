# DunckOps - RUNBOOK

## 17. Riscos e Mitigacoes

| Risco | Mitigacao |
|---|---|
| Vazamento de credenciais | Criptografia, RBAC e mascaramento |
| Restore incorreto | Restaurar sempre em clone no MVP |
| Sobrecarga no banco | Coleta leve e intervalada |
| Comando perigoso | Scheduler com allowlist de comandos |
| Falha em backup | Alertas e estado visual de saude |
| Dependencia de VPS | Abstracao por providers |
| Apagar WAL indevido | Usar WAL-G para limpeza, nunca delecao manual |
| Concorrencia de jobs | Locks por arquivo no control database |
| Bucket S3/R2 mal configurado | Validacao ativa de leitura, escrita e listagem antes de ativar PITR |
| Custo de storage para o fornecedor | Backups, WALs e dumps permanecem no storage do cliente |
| Exposicao indevida de bancos | Preferir instalacao local/rede privada e evitar abertura publica do PostgreSQL |
| Complexidade de SaaS + agent | Adiar para fase futura apos validar self-hosted completo |
| Credencial de teste exposta | Nunca commitar e rotacionar imediatamente se for compartilhada em texto |
| Compose inconsistente no monorepo | Manter `docker-compose.yml` como contrato principal de execucao local/self-hosted |

