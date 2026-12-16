# Plano de correções da rodada <N>

Responda em português do Brasil. Corrija todos os achados de `artifacts/release-test/rodada-<N>/relatorio.md` num único lote, depois reteste na VM e só então entregue.

## Regras
- NÃO faça commit, push ou release. NÃO crie nem altere testes automatizados. Só pnpm. Toda string visível em pt-BR e en; terminologia nativa de cada motor.
- Antes de mexer num fluxo de banco (criação, clone, backup, restore, conexão), leia o fluxo inteiro do motor (skill `engine-map`) e respeite os pilares do `agents.md`.
- Corrija a causa na função compartilhada; procure todos os chamadores antes de editar.
- Retestes só em bancos descartáveis no projeto `Teste Correcoes <N>` (skill `vm-lab`); implante com a skill `deploy-vm`.
- Pare e pergunte antes de qualquer ação destrutiva ou que mude uma garantia do produto.

## Correções (por gravidade)
### A1 — <título>
- Causa provável: <...> (`<arquivo>`)
- Correção esperada: <comportamento, não implementação>
- Reteste: <passos e resultado esperado>

### M1 — <...>
### B1 — <...>

## Validação
- `dotnet build apps/api-dotnet/DunckOps.slnx` (0 erros, sem avisos novos), build do docker-agent, `pnpm --filter web build`, `node .agents/skills/i18n-check/scripts/i18n-check.mjs --changed`, `pnpm ci:local`.
- Implante e reteste cada item na VM.

## Entrega
`artifacts/release-test/correcoes-rodada-<N>.md`: builds, arquivos alterados e motivo, reteste de cada achado com evidência, o que ficou sem comprovação e por quê, estado final da VM.
