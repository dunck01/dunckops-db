# Política de segurança

## Versões suportadas

Correções de segurança são publicadas na release mais recente. Atualize com
`update.sh` (ou um bundle offline novo) para recebê-las.

## Como relatar uma vulnerabilidade

**Não abra uma issue pública.** Use o relato privado do GitHub em
*Security → Report a vulnerability* neste repositório.

Inclua, se possível:

- versão do DunckOps e engine afetada;
- passos para reproduzir e impacto esperado;
- logs ou evidências **sem** segredos, tokens ou connection strings.

Você receberá uma confirmação de recebimento e, após a análise, um plano de
correção. Pedimos que a divulgação pública aguarde a release com a correção.

## Escopo

Estão no escopo a API, o Worker, o painel web, o Docker Agent, os instaladores e
as imagens de runtime publicadas por este projeto. Vulnerabilidades em engines ou
bibliotecas de terceiros devem ser relatadas também ao projeto de origem.
