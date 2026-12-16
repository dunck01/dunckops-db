---
name: browser-e2e
description: Executa validacao E2E do portal DunckOps com Playwright, incluindo autenticacao, bancos, backups, restores, clones, jobs e evidencias.
compatibility: opencode
metadata:
  scope: self-hosted
  runner: playwright
---

## Quando usar

Use esta skill quando o ambiente web, a API e o agente estiverem acessiveis, especialmente dentro de uma VM Multipass.

## Regras

- Use somente ambientes de teste. Nunca aponte Playwright para producao real.
- Leia `BASE_URL` e credenciais de teste do ambiente; nunca grave segredos em scripts, logs, screenshots ou traces.
- Antes de iniciar fluxos destrutivos, confirme que o banco, storage e VPS sao descartaveis.
- Prefira locators por papel, nome acessivel ou label; nao dependa de classes CSS geradas.
- Aguarde estados observaveis da UI/API, nao use sleeps longos como sincronizacao principal.
- Capture screenshot, trace e console/network somente quando o fluxo falhar ou quando a evidencia for necessaria.
- Salve artefatos em `artifacts/playwright/` e nao os versione.

## Fluxo

1. Verifique a saude da web, API, agente, PostgreSQL, Hangfire e storage.
2. Autentique com uma conta de teste e confirme o escopo da empresa.
3. Execute os fluxos de setup, storage, banco, politica, backup, lista de jobs, restore e clone.
4. Valide estados finais pela UI e por uma chamada API independente quando possivel.
5. Para cada falha, preserve URL, passo, resposta HTTP relevante, screenshot e trace.
6. Informe claramente o que foi executado, o que foi bloqueado por ambiente e qual dado ficou criado.

## Comandos

- Instale dependencias apenas com `pnpm`.
- Use `pnpm exec playwright test` quando houver specs.
- Use `pnpm exec playwright install chromium` apenas quando o browser nao estiver instalado.
- Nao altere testes automatizados existentes sem pedido explicito.
