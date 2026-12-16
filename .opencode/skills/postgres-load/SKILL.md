---
name: postgres-load
description: Gera bancos PostgreSQL de varios gigabytes e carga continua para validar WAL, PITR, retenção, clones, espaco e desempenho do DunckOps.
compatibility: opencode
metadata:
  scope: self-hosted
  workload: pgbench
---

## Quando usar

Use esta skill quando for necessario testar crescimento, churn de WAL, backups longos, retencao e restores em bancos de 10 GB ou mais.

## Regras

- Exija ambiente descartavel e uma variavel de seguranca como `DUNCKOPS_TEST_ENV=true`.
- Nunca execute carga contra um banco de producao.
- Meça o tamanho real com `pg_database_size`, nao apenas o fator de escala.
- Registre CPU, memoria, disco, WAL gerado, throughput, latencia, checkpoints e vacuum.
- Interrompa a carga de forma controlada antes de iniciar restore ou remover dados.

## Perfis

- Smoke: 1-10 GB, baixa concorrencia, validacao funcional.
- Operacional: 50 GB, inserts e updates continuos, backups recorrentes.
- Stress: 100 GB ou mais, concorrencia alta, storage secundario e falhas controladas.

## Fluxo

1. Inicialize o schema com `pgbench` ou dataset sintetico reproduzivel.
2. Crie carga com scripts SQL customizados para inserts, updates, deletes e leituras.
3. Execute a carga por duracao definida ou ate atingir o tamanho alvo.
4. Rode backup full, WAL, PITR, clone e retencao durante a carga.
5. Pare a carga, valide o banco restaurado e compare contagens/checksums de amostras.
6. Guarde resultados em `artifacts/load/` sem incluir credenciais.

## Comandos base

```text
pgbench -i -s <scale> <database>
pgbench -c <clients> -j <jobs> -T <seconds> -f <script.sql> <database>
```

Use os wrappers `pnpm` do repositorio para infraestrutura e migrations. Nao crie ou altere testes automatizados existentes sem pedido explicito.
