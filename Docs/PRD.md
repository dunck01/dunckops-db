# PRD - DunckOps Self-Hosted

## Visão

DunckOps Self-Hosted é a camada operacional para backup, PITR, restore e governança local de bancos de dados rodando na VPS do cliente.

## Escopo

- Operação local na VPS do cliente
- Backups, restore, PITR e restore drills
- Storage local e replicação geográfica
- Auditoria, métricas e jobs operacionais
- Integração com Docker Agent e runtime de backup

## Open Source

- Projeto open source (Apache-2.0) e self-hosted: todas as funcionalidades ficam disponíveis em qualquer instalação.
- Fora de escopo: licenças, planos, cotas comerciais, billing, telemetria ou chamadas obrigatórias a serviços externos.
- Limites vêm apenas de restrições técnicas, configuração ou capacidade.

## Padrão Arquitetural

- DDD monolítico
- CQRS com MediatR
- EF Core para persistência e migrações
- Minimal APIs na superfície HTTP
- Hangfire para jobs assíncronos

## Entidades Principais

- User
- Company
- CompanyMember
- Project
- Server
- DatabaseInstance
- StorageConfig
- Secret
- Backup
- RestoreJob
- BackupPolicy
- JobExecution
- JobLogEvent
- MetricSnapshot
- Alert
- AuditLog
- PitrGap

## Roadmap

### Fase 1 - Base operacional
- Remover resíduos comerciais
- Padronizar CQRS e EF Core
- Manter fluxo de backup/restore estável

### Fase 2 - Observabilidade
- Melhorar métricas, auditoria e trilha de execução
- Refinar logs em tempo real
- Harden do Docker Agent e jobs

### Fase 3 - Robustez
- Melhorar validações, tolerância a falhas e automações
- Melhorar replicação e smoke checks de produção
- Consolidar documentação operacional
