# DunckOps - SECURITY

## 17. Riscos e Mitigacoes

| Risco | Mitigacao |
|---|---|
| Vazamento de credenciais | Criptografia, RBAC e mascaramento |
| Restore incorreto | Restaurar sempre em clone no MVP |
| Sobrecarga no banco | Coleta leve e intervalada |
| Comando perigoso | Scheduler com allowlist de comandos |
| Falha em backup | Alertas e estado visual de saude |
| Dependencia de VPS | Abstracao por providers |
| Apagar WAL indevido | Usar WAL-G para limpeza, nunca delecao manual |
| Concorrencia de jobs | Locks por arquivo no control database |
| Bucket S3/R2 mal configurado | Validacao ativa de leitura, escrita e listagem antes de ativar PITR |
| Custo de storage para o fornecedor | Backups, WALs e dumps permanecem no storage do cliente |
| Exposicao indevida de bancos | Preferir instalacao local/rede privada e evitar abertura publica do PostgreSQL |
| Complexidade de SaaS + agent | Adiar para fase futura apos validar self-hosted completo |
| Credencial de teste exposta | Nunca commitar e rotacionar imediatamente se for compartilhada em texto |
| Compose inconsistente no monorepo | Manter `docker-compose.yml` como contrato principal de execucao local/self-hosted |


### 6.8.1 Multi-tenant e Controle de Acesso

O produto deve usar `Company` como tenant raiz. Todos os projetos, bancos, storages, backups, restores, secrets e logs pertencem a uma empresa.

Requisitos:

- Usuario autentica por email e senha no frontend.
- API key continua existindo apenas para automacoes e deve ser vinculada a uma empresa.
- Cada usuario pertence a empresa por meio de um membro (`CompanyMember`).
- Cada membro possui role fixa: `owner`, `admin`, `operator` ou `viewer`.
- `owner` e `admin` podem enxergar todos os bancos da empresa.
- `operator` e `viewer` podem ter acesso a todos os bancos ou somente a bancos selecionados.
- Acesso granular por banco deve permitir: ver, testar conexao, ver backups, rodar backup, ver PITR e rodar restore.
- Endpoints diretos por ID devem validar `companyId` e permissao, nunca apenas o ID do recurso.
- Auditoria deve registrar empresa, usuario ou API key responsavel, IP e user agent quando disponivel.


### 6.8.1 Multi-tenant e Controle de Acesso

O produto deve usar `Company` como tenant raiz. Todos os projetos, bancos, storages, backups, restores, secrets e logs pertencem a uma empresa.

Requisitos:

- Usuario autentica por email e senha no frontend.
- API key continua existindo apenas para automacoes e deve ser vinculada a uma empresa.
- Cada usuario pertence a empresa por meio de um membro (`CompanyMember`).
- Cada membro possui role fixa: `owner`, `admin`, `operator` ou `viewer`.
- `owner` e `admin` podem enxergar todos os bancos da empresa.
- `operator` e `viewer` podem ter acesso a todos os bancos ou somente a bancos selecionados.
- Acesso granular por banco deve permitir: ver, testar conexao, ver backups, rodar backup, ver PITR e rodar restore.
- Endpoints diretos por ID devem validar `companyId` e permissao, nunca apenas o ID do recurso.
- Auditoria deve registrar empresa, usuario ou API key responsavel, IP e user agent quando disponivel.

