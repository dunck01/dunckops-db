# Production Deploy Checklist

## Pre-Deploy

- Confirmar `ASPNETCORE_ENVIRONMENT=Production`.
- Confirmar `DOCKER_ALLOW_ANY_CONTAINER=false` ou ausente.
- Definir `SECRET_ENCRYPTION_KEY` com valor forte, versionado e armazenado em cofre.
- Configurar banco PostgreSQL da plataforma com backup proprio.
- Configurar storage S3/R2 privado para artefatos de clientes.
- Configurar HTTPS, proxy reverso e headers de seguranca.
- Validar `SameSite`, dominio de cookies e CSRF para o dominio final.
## Build

- Rodar `pnpm install` pela raiz.
- Rodar `pnpm --filter web run build`.
- Rodar `dotnet build "apps/api-dotnet/DunckOps.slnx"`.
- Gerar/publicar imagem da API como usuario nao-root.
- Gerar/publicar imagem do worker separado da API HTTP.

## Runtime

- Painel (porta `8585`, ou a gravada em `WEB_PORT`) exposto apenas por proxy HTTPS.
- Worker Hangfire ativo e visivel no healthcheck.
- `/health` saudavel antes de liberar trafego.
- `/metrics` protegido por rede/allowlist quando exposto para Prometheus.
- Docker Agent sem porta publicada no host, acessivel apenas pela API/worker na rede interna e com allowlist por labels.
- SSH remoto usando usuario dedicado e host key pinning.

## Post-Deploy

- Criar banco de teste e executar teste de conexao.
- Executar backup full de teste.
- Executar restore validation ou restore drill.
- Confirmar dashboard com duracao de jobs e sem falhas recentes.
- Confirmar alertas, auditoria, correlation id e logs estruturados.
- Confirmar que viewer nao consegue backup/restore/write mode.
- Confirmar que owner/admin com MFA conseguem operar fluxo completo.

## Rollback

- Manter imagem anterior da API, worker e web.
- Nao reverter migration sem plano explicito de dados.
- Pausar worker antes de rollback se houver jobs em execucao.
- Registrar incidente com correlation ids e versao implantada.
