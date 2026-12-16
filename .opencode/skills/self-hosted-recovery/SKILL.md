---
name: self-hosted-recovery
description: Valida a operacao self-hosted em Multipass/Docker, incluindo migrations, agente, storage, backup, WAL, PITR, restore, retencao e falhas controladas.
compatibility: opencode
metadata:
  scope: self-hosted
  environment: multipass
---

## Quando usar

Use esta skill para homologacao operacional do self-hosted em uma VM que simula uma VPS de producao.

## Preflight

- Confirme o nome da VM, IP, portas, mounts e o diretorio do deployment.
- Confirme que o ambiente esta marcado como teste e que os dados podem ser removidos.
- Verifique Docker, Compose, PostgreSQL, MinIO/S3, API, Worker, agente e health endpoints.
- Execute migrations pelos wrappers `pnpm db:update`; nunca use `dotnet ef` diretamente.
- Registre versoes, imagens, configuracao efetiva e espaco livre antes do teste.

## Cenarios obrigatorios

1. Criar um banco e uma politica de backup.
2. Executar full backup e confirmar manifest, artefatos, sentinela e WAL.
3. Produzir carga de escrita e validar continuidade WAL.
4. Restaurar para clone isolado em ponto atual e em ponto historico.
5. Aplicar retencao e confirmar que a base-ancora ainda permite PITR no inicio da janela.
6. Replicar para storage secundario e restaurar usando somente a copia secundaria.
7. Interromper storage, agente e worker separadamente; confirmar estado recuperavel e alertas.
8. Reexecutar jobs pendentes sem duplicar backup ou efeitos.

## Seguranca operacional

- Nunca execute `down -v`, remocao de volume, delete de storage ou reset sem confirmacao explicita do ambiente descartavel.
- Nao use dados reais de clientes.
- Preserve logs da API, Worker, agente, PostgreSQL e Compose em `artifacts/recovery/`.
- Ao final, liste volumes, bancos, clones e objetos criados; limpe somente apos confirmacao.

## Resultado

Emita um relatorio com inicio/fim, tamanho do banco, WAL produzido, duracao, lag, ponto solicitado, ponto recuperado, checksum, falhas injetadas e criterio aprovado/reprovado.
