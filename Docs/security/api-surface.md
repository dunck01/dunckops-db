# API Surface

A superficie da API .NET (`apps/api-dotnet`) deve ser controlada por roteamento, RBAC, autorizacao por escopo e regras do proxy reverso. A separacao de deploy nao substitui autenticacao, permissao por rota nem validacao de tenant.

## DunckOps Self-Hosted

Rotas esperadas para a instancia operacional:

- Auth e identidade da instancia (bootstrap em `/setup`: aberto ate a primeira conta existir, ou protegido pelo `DUNCKOPS_SETUP_TOKEN` opcional).
- Projetos, bancos, backups, restores, storage, servidores e SQL Client.
- Auditoria, alertas, dashboard e observabilidade.
- Health e metricas operacionais.

A API nao faz chamadas de licenca, entitlement ou telemetria para servicos externos.

## Desenvolvimento Completo

Ambientes locais ou internos podem expor todas as rotas para testes integrados, desde que nao usem segredos reais de producao e nao sejam publicados na internet.

## Checklist

- Rotas sensiveis continuam protegidas por sessao/API key, RBAC e escopo de tenant.
- CORS em producao deve usar allowlist.
- Sem `DUNCKOPS_SETUP_TOKEN`, quem acessar `/setup` primeiro cria o Owner; o instalador avisa para criar a conta logo. Com ele (opcional, `.env` com permissao `600`), o instalador o mostra uma vez no terminal, como fragmento do link de primeiro acesso (`/setup#token=...`): o fragmento nao e enviado ao servidor nem aparece em logs de proxy, a tela o remove da barra de endereco e o token deixa de valer quando o primeiro administrador existe.
- O scheduler operacional roda somente no ambiente DunckOps.
- `/metrics`, Swagger UI e endpoints internos devem ser protegidos por rede, proxy ou ambiente.
