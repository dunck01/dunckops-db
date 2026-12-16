# Rodada <N> de testes — <tema>

Responda em português do Brasil.

## Objetivo
Validar, pela interface real, <o que mudou>. Execute o roteiro inteiro, registre todos os achados (inclusive texto, visual e tradução) e só então entregue. Não pare no primeiro problema, a menos que ele impeça de continuar.

## Regras obrigatórias
- NÃO corrija código, NÃO faça commit, push ou release, NÃO crie nem altere testes automatizados.
- Bancos de demonstração (`LAB_DEMO_DATABASES` em `.env.lab`): só leitura. Exceções autorizadas nesta rodada: <ex.: reinício da VM no item X>.
- Testes em bancos novos no projeto `Teste Rodada <N>`; apague tudo no fim.
- Passos de usuário pela interface (Playwright headless, 1440x900, pt-BR); API/SQL só para preparar e conferir. Sem senhas ou tokens completos em evidências.
- Recuar datas por SQL só em linhas dos seus bancos de teste.
- Evidências em `artifacts/release-test/rodada-<N>/` (não versionar).
- Use as skills `vm-lab` (estado, SQL, API) e `i18n-check`.

## O que mudou e precisa ser validado
1. <mudança 1: comportamento esperado>
2. <mudança 2>

## Roteiro
Para cada item registre: passou/falhou, o que fez, esperado, obtido, evidência.
1. <passo concreto, dados a preparar, esperado exato (mensagem, estado, código HTTP)>
2. <...>
N. Idiomas: percorra em inglês todas as telas novas; aponte textos sem tradução e códigos crus.
N+1. Memória e disco: `lab.mjs state` antes e depois.

## Armadilhas conhecidas (não são defeitos)
Ver `.agents/skills/vm-lab/SKILL.md`, seção "Known traps".

## Limpeza
Exclua os bancos de teste pela tela com remoção do container; remova containers auxiliares, arquivos temporários, tokens e membros criados; apague o projeto. Liste o que sobrou.

## Entrega
Relatório no formato de `.agents/skills/test-round/templates/report.md`. Não proponha nem aplique correções.
