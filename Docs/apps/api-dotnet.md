# API .NET App

`apps/api-dotnet` e o backend oficial do DunckOps. A API roda em .NET 10, Minimal APIs, DDD/CQRS com MediatR, EF Core, Hangfire, Serilog, OpenTelemetry e ProblemDetails.

URL local padrao: `http://localhost:9000`.

## Arquitetura

| Camada | Projeto | Responsabilidade |
|---|---|---|
| API | `DunckOps.Api` | Minimal APIs, autenticação, autorização HTTP, middlewares, healthchecks, Swagger, Hangfire Dashboard. |
| Application | `DunckOps.Application` | Commands, Queries, DTOs, jobs agendados, contratos de serviços e orquestração por MediatR. |
| Domain | `DunckOps.Domain` | Entidades, enums, modelos de capability e regras centrais do domínio. |
| Infrastructure | `DunckOps.Infrastructure` | EF Core, adapters de engine, Docker Agent, tokens, storage, serviços externos e migrations. |
| Worker | `DunckOps.Worker` | Processamento de filas Hangfire separado da API HTTP. |

Projeto open source: a API não tem licença, planos, cotas comerciais nem chamadas externas de entitlement.

## Auth

- Login emite cookie HttpOnly e sessão persistida.
- MFA e obrigatório para roles `owner` e `admin` quando configurado.
- Lockout/backoff protege login e reset de senha contra força bruta.
- CSRF usa estratégia double-submit quando cookies são usados em cenários cross-domain.
- Sessões podem ser listadas e revogadas remotamente pelo usuário.
- Convites por e-mail substituem criação direta de senha por admin.

## API Profiles

A superfície HTTP é separada por grupos de endpoints e autorização, não por múltiplas APIs antigas.

| Perfil lógico | Endpoints principais | Uso |
|---|---|---|
| DunckOps | `/api/v1/projects`, `/databases`, `/backups`, `/restores`, `/storage`, `/servers`, `/jobs`, `/alerts` | Operação local/self-hosted. |
| Admin | `/api/v1/admin/*` | Estatísticas globais, operação de plataforma e suporte. |

## RBAC

Regras de autorização devem passar por `IAuthorizationService` antes de qualquer operação sensível.

| Permissão | Exemplos de uso |
|---|---|
| `view` | Listar banco, ver schema, ver métricas e histórico. |
| `backup` | Iniciar backup, preview operacional e políticas de retenção. |
| `restore` | Validar restore, preview de restore e criar clone. |
| `admin`/owner | Gerenciar membros, storage, servidores e configurações críticas. |

Usuários com escopo `selected_databases` só podem acessar bancos explicitamente liberados em `DatabaseAccess`.

## Jobs Paralelos

Hangfire é usado para filas e recorrência. A API agenda; o worker processa.

| Job | Recorrência/Fila | Objetivo |
|---|---|---|
| Backup | Sob demanda/política | Criar artefato full, incremental ou WAL conforme capability. |
| Restore | Sob demanda | Criar clone ou validar ponto de restauração. |
| Restore Drill | Diário | Validar automaticamente backups ainda não verificados. |
| Operational Health Check | A cada 5 minutos | Criar alertas para jobs atrasados, locks expirados e falhas repetidas. |

Jobs devem gravar `StartedAt`, `CompletedAt`, `DurationMs`, `Status`, `Attempts`, `CorrelationId` e `ErrorMessage` mascarada.

## Observabilidade

- `CorrelationIdMiddleware` propaga `X-Correlation-ID` e `X-Request-ID`.
- `GlobalExceptionHandler` padroniza erros em ProblemDetails RFC 7807.
- Serilog fornece logs estruturados no console.
- Prometheus expõe `/metrics` e OpenTelemetry instrumenta HTTP client/server.
- Dashboard agrega duração de backup, restore, validação e falhas por categoria.

## PostgreSQL Preconditions

Para `supportsPitr=true`, PostgreSQL precisa de WAL archive funcional, storage S3/R2 acessível, credencial dedicada de backup/WAL, rede liberada para API/worker e destino isolado para restore. A matriz completa está em `Docs/engines/support-matrix.md`.

## Build

Comando recomendado pela raiz do monorepo:

```bash
dotnet build "apps/api-dotnet/DunckOps.slnx"
```
