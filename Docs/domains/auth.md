# Auth Domain

Path: `apps/api-dotnet/DunckOps.Application` e endpoints em `apps/api-dotnet/DunckOps.Api`.

Escopo:

- Registro, login, refresh e logout.
- Reset de senha.
- Hash/verificacao de senha.
- Tokens de acesso, refresh, API key e token de setup.
- Setup inicial da instancia.
- MFA para `owner` e `admin`.
- Lockout/backoff e revogacao de sessoes.

Auth e propria da API .NET, com sessoes persistidas, cookies HttpOnly, protecao CSRF quando aplicavel e respostas padronizadas em ProblemDetails.
