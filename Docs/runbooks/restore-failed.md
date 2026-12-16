# Runbook: Restore Corrompido ou Nao Inicia

## Sinais

- Job `restore` ou `validation_restore` falha.
- Restore fica `pending/running` alem do limite esperado.
- Clone sobe sem aceitar conexao ou com checksum divergente.

## Acao Imediata

- Bloquear novas tentativas destrutivas no mesmo alvo.
- Confirmar que o restore esta apontando para destino isolado, nunca para a origem.
- Verificar backup full base, WALs necessarios e timestamp solicitado.
- Coletar logs com correlation id e mascarar connection strings.

## Diagnostico

- Se falta WAL: validar janela de archive e listar artefatos no bucket.
- Se erro de permissao: verificar usuario do runner, diretorio alvo e storage.
- Se erro de versao: comparar versao PostgreSQL de origem e destino.
- Se clone nao inicia: verificar `postgresql.conf`, `recovery.signal`, portas e data directory.
- Se validacao falha: comparar queries/checksums definidos no procedimento do cliente.

## Recuperacao

- Recriar destino limpo e repetir restore usando o ultimo backup full valido.
- Escolher timestamp anterior se WAL intermediario estiver indisponivel.
- Escalar para restore manual se a UI/API nao tiver capability segura para o caso.
- Documentar RPO real atingido e impacto ao cliente.
