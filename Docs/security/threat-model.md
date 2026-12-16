# Threat Model

## Escopo

Este modelo cobre `apps/api-dotnet`, `apps/web`, worker Hangfire, Docker Agent, conexoes SSH, storage S3/R2 e os bancos dos clientes.

## Ativos Criticos

| Ativo | Risco principal | Controle esperado |
|---|---|---|
| Connection strings | Exfiltracao de credenciais de banco | Criptografia com `SECRET_ENCRYPTION_KEY`, mascaramento em logs e UI. |
| Chave `SECRET_ENCRYPTION_KEY` | Decriptacao de todos os segredos persistidos | Rotacao versionada, cofre/KMS em producao, runbook de emergencia. |
| Docker Agent/socket | Controle administrativo do host | Sem porta publica em producao, chave obrigatoria, proxy allowlist, labels, usuario nao-root, bloqueio de `DOCKER_ALLOW_ANY_CONTAINER=true` em producao. |
| SSH remoto | Execucao arbitraria em servidores de cliente | Host key pinning, usuario dedicado, comandos parametrizados, sem sudo amplo. |
| WAL/backups | Perda de recuperabilidade ou exposicao de dados | Bucket privado, credencial dedicada, retention, restore drill e alertas. |
| Cookies/sessoes | Account takeover | HttpOnly, SameSite, CSRF double-submit, MFA owner/admin, revogacao remota. |

## Fronteiras de Confianca

- Browser para API: todo input e nao confiavel; usar RBAC, validacao e ProblemDetails.
- API para worker: jobs devem carregar apenas IDs e recuperar segredos no servidor.
- API/worker para Docker Agent: permitir apenas operacoes explicitamente listadas.
- O bind `docker.sock:ro` nao torna a API Docker read-only; quem acessa o socket pode solicitar operacoes mutaveis ao daemon.
- API/worker para SSH: nunca interpolar input em shell remoto sem parametrizacao.
- Banco do cliente para SQL Client: usar usuario read-only dedicado por padrao.

## Principais Ameacas

| Ameaca | Exemplo | Mitigacao |
|---|---|---|
| Shell injection | Nome de banco usado em comando WAL-G/SSH | Scripts parametrizados e allowlist de argumentos. |
| SSRF/storage abuse | Endpoint S3 custom apontando para rede interna | Validar endpoint, timeout curto e bloquear metadados cloud quando aplicavel. |
| Privilege escalation | Viewer executando restore ou SQL write | `IAuthorizationService` por command/query e bloqueio no backend. |
| Data leak em logs | Connection string em excecao | Mascaramento central e nunca retornar segredo completo ao frontend. |
| Restore destrutivo | Restaurar por cima da origem | UI e API exigem destino isolado/capability e confirmacao forte. |
| Worker stalled | Jobs pendentes indefinidamente | Healthcheck Hangfire e `OperationalHealthCheckJob` gerando alertas. |
| Compromisso de credencial SQL | Query interativa com usuario privilegiado | Usuario read-only separado e write mode desabilitado em producao. |

## Requisitos de Aceite

- Build .NET e frontend passam antes de release.
- Nenhum endpoint sensivel ignora MediatR/RBAC.
- Nenhum segredo completo aparece em resposta HTTP, toast, snippet ou log.
- Todo adapter novo tem capability detection e release gate completo.
- Runbooks abaixo existem e foram ensaiados pelo menos uma vez em staging.
