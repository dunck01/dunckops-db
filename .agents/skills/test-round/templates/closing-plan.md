# Plano de fechamento da rodada <N>

Responda em português do Brasil. Fecha as pendências de `artifacts/release-test/correcoes-rodada-<N>.md`. Execute tudo, registre e só então entregue.

## Regras
- Mesmas regras do plano de correções. Ações autorizadas nos bancos de demonstração nesta etapa: <ex.: rerun da proteção, reinício da VM> — nada além disso.
- Simulações de falha só em bancos descartáveis do projeto `Teste Fechamento <N>`.

## 1. Retestes ponta a ponta do que ficou sem prova
- <achado>: <como reproduzir de verdade; se não reproduzir naturalmente, como simular (ex.: parar o docker-agent 60–90 s durante a admissão)>; esperado: <...>.

## 2. Achados novos surgidos nas correções
- <achado>: investigar a causa, corrigir para o usuário nunca ficar travado, mensagem segura em pt-BR e en, retestar.

## 3. Revisão das mudanças sensíveis
- Autorização/tokens: teste com `curl` TODAS as rotas que mudam conta, membros, empresa e dados (não só as do achado) e registre os códigos HTTP.
- Remoção de dados/volumes: confirme por leitura e teste que só remove o que pertence à operação.
- Rode uma revisão de código do diff completo.

## 4. Validação final
Builds, `i18n-check --changed`, `pnpm ci:local`. Se o código mudou, reimplante (skill `deploy-vm`) e repita o essencial.

## Limpeza
Apague o projeto de teste e tudo o que ele criou; confirme os bancos de demonstração rodando e os nativos coletando (`lab.mjs state`).

## Entrega
Seção "Fechamento" em `correcoes-rodada-<N>.md`: resultado de cada item com evidência, arquivos alterados e motivo, builds/CI, estado final da VM, o que ficou sem comprovação e por quê.
