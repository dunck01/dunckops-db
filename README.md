# DunckOps Platform

DunckOps Platform é uma plataforma **open source e self-hosted** de backup, PITR, restore verificado e operação de bancos de dados, rodando na sua própria VPS. Site: [get.dunckops.com](https://get.dunckops.com). Licença [Apache-2.0](LICENSE): todas as funcionalidades estão disponíveis, sem planos, limites comerciais ou chamadas a serviços externos.

A distribuição pública (`install.sh`, `update.sh`, `version.json`, compose por versão) fica em `get.dunckops.com`; as imagens ficam no GHCR.

## O que o produto faz

- **Motores:** PostgreSQL 14 a 19, MySQL 8.4, MariaDB 11.4, MongoDB 8.0/8.2 e Apache Cassandra 5.0 (node único). Cópias aceitas a partir de MySQL 8.0, MariaDB 10.11 e MongoDB 7.0.
- **Proteção automática:** ao criar, copiar ou vincular um banco, o produto faz backup verificado, liga a coleta contínua do log nativo (WAL com WAL-G, binlog, oplog ou commitlog) e testa o restore.
- **PITR:** recuperação para um instante UTC dentro da janela comprovada. No PostgreSQL, a janela só é liberada com prova de base, timeline, LSN e WAL contínuo verificado.
- **Restore:** sempre em um banco novo, isolado e já protegido, com prova de igualdade dos dados. PostgreSQL também tem branches e banco espelho com atraso (5 min a 24 h).
- **Verificação recorrente:** os backups são restaurados em ambiente isolado (diária, semanal ou manual) e o resultado vira alerta.
- **Bancos externos e em nuvem** (RDS, Cloud SQL, Atlas): dumps lógicos nativos criptografados para PostgreSQL, MySQL, MariaDB e MongoDB, com prova de restore semanal e restauração em banco gerenciado. Sem PITR.
- **Destinos de storage:** S3, Cloudflare R2, MinIO próprio, S3 compatível, Azure Blob, SFTP e disco local/NAS, com réplica em segundo destino e retenção GFS (hora, dia, semana, mês e ano).
- **Servidores remotos:** agente dedicado via SSH para PostgreSQL e bancos nativos vazios criados no servidor; backup, PITR, verificação e restore passam pelo túnel do agente.
- **Operação:** alertas (e-mail, webhook, Slack, Teams, Discord, Telegram, Mattermost), cliente SQL, explorador de tabelas, métricas, papéis por usuário, 2FA, tokens de API, log de auditoria, atualização pelo painel, instalação offline Enterprise e interface em pt-BR e en.

Limites e detalhes por motor: `agents.md` ("Current Engine Surface") e `Docs/engine-operations.md`.

## Componentes

- `apps/api-dotnet` - API e Worker .NET 10 (DDD + CQRS com MediatR, EF Core, Hangfire)
- `apps/web` - painel operacional (React/Vite)
- `apps/docker-agent` - agente na VPS: containers, runtimes por motor, atualizações
- `infra/docker/*` - runtimes de backup e operação por motor (WAL-G, XtraBackup/Mariabackup, mongodump, nodetool)
- `packages/contracts` - contratos compartilhados do painel

### Camadas .NET

1. `Domain` - entidades, enums e regras puras
2. `Application` - Commands, Queries, jobs, interfaces e DTOs
3. `Infrastructure` - EF Core, adapters, runners, storage e integrações locais
4. `Api` - Minimal APIs e endpoints HTTP
5. `Worker` - processamento assíncrono e jobs recorrentes

## Padrões Obrigatórios

- DDD monolítico, CQRS em todos os fluxos novos, MediatR para Commands/Queries
- EF Core para leitura/escrita e migrações (sempre pelos wrappers `pnpm db:*`)
- Endpoints finos, sem regra de negócio inline
- Queries de leitura com `AsNoTracking()` quando aplicável
- `DateTime.UtcNow` para timestamps operacionais
- Todo texto visível em pt-BR e en; terminologia nativa de cada motor

## Como Rodar

### Instalacao em VPS

O fluxo de instalacao usa imagens publicas no GHCR. O instalador gera os secrets locais no `.env` privado da VPS (permissao `600`) e sobe o Postgres de controle junto com a plataforma. Ao final, o instalador mostra o endereco do painel: abra, informe nome, email e senha e pronto. Demais usuarios usam contas locais da VPS.

```bash
# Mensagens em portugues; sem DUNCKOPS_LANG o instalador segue o idioma do servidor (ingles na maioria das VPS).
curl -fsSL https://get.dunckops.com/install.sh | DUNCKOPS_LANG=pt-BR bash
# Versao especifica (release X.Y.Z publicada, sem v; nunca latest):
curl -fsSL https://get.dunckops.com/install.sh | DUNCKOPS_LANG=pt-BR DUNCKOPS_VERSION=X.Y.Z bash
```

O instalador se reexecuta com `sudo` quando preciso. O idioma (`pt-BR` ou `en`) fica gravado no `.env` e vale tambem para `update.sh`, `rollback.sh` e `dunckops reset-password`. Ambientes isolados usam o [bundle offline](infra/offline/README.md), com o mesmo primeiro acesso em `/setup`. Preserve `.env` e volumes em atualizacoes e recuperacao.

### Infra local

```bash
pnpm local:up
```

### Dev

```bash
pnpm dev:web
pnpm dev:api
```

### Build

```bash
pnpm build
pnpm build:web
pnpm build:api
```

### Banco

```bash
pnpm db:migration NomeDaMigration
pnpm db:update
pnpm db:rollback <Migration|0>
pnpm db:remove
pnpm db:migrations
```

### Checks

```bash
pnpm contracts:check
pnpm secrets:check
pnpm ci:local          # lint, testes, contratos, segredos e builds (obrigatório antes de release)
```

### Testes funcionais (VM de laboratório)

O ambiente local não reproduz permissões entre containers, instalação nem atualização. Teste funcional roda na VM do lab (valores em `.env.lab`, skill `vm-lab`):

```bash
pnpm lab:reset -- --local                                          # reinstala como cliente + código atual
pnpm lab:smoke -- --quick                                          # ~10 min, depois de cada correção
pnpm lab:smoke -- --engines postgresql,mongodb,mysql,mariadb,cassandra   # matriz completa, antes de release
```

### Release

```bash
pnpm release:next      # roda ci:local, publica imagens no GHCR e os arquivos de distribuicao (get.dunckops.com)
```

## Migrações

- Sempre gerar migration via EF Core wrappers.
- Nunca criar migration manual.
- Ajustes pequenos em migration gerada são permitidos quando necessários.

## Documentação

- `agents.md` - regras do repo, pilares do produto e superfície atual de motores
- `Docs/PRD.md` - visão e roadmap do self-hosted
- `Docs/engine-operations.md`, `Docs/physical-snapshots.md`, `Docs/logical-backups.md`, `Docs/storage-destinations.md` - como cada fluxo funciona
- `Docs/runbooks/` - backup travado, restore falho, falha de storage, rotação de chaves
- `.agents/skills/` - fluxos de trabalho (lab, deploy na VM, rodada de testes, i18n, release)
- `apps/site/` - site público do projeto (`pnpm dev:site`, `pnpm build:site`)

## Portas na VPS e Coolify

Instaladores online e offline verificam sockets TCP e portas publicadas pelo Docker.
Padroes: Web `8585`, API `8586`. Instalacoes anteriores a 0.1.197 mantem Web `9000` e API `9100`;
as antigas com MinIO embutido tambem MinIO API `9002` e console `9001`.
Em instalacao nova, padrao ocupado recebe primeira alternativa livre desde `8587`,
sem reutilizar portas dos outros servicos. Valores escolhidos ficam no `.env` da
instalacao e aparecem no resumo como bindings completos. Porta propria:
`curl -fsSL https://get.dunckops.com/install.sh | WEB_PORT=8080 bash`.
Acesso depende da rede/firewall existente. Nunca use HTTP publico para senhas
ou tokens de setup.
Docker Agent de producao nao publica porta no host.

Escolha explicita online: `curl -fsSL https://get.dunckops.com/install.sh | sudo env WEB_PORT=9200 bash`.
Offline: `sudo env WEB_PORT=9200 bash install-offline.sh`.
Diagnostico remoto distingue IPv4 publico de saida (possivelmente NAT) de endereco
local de rota/interface: online consulta `https://api.ipify.org`
com timeout de conexao de 2s e total de 5s; falhas usam IP local da rota/interface.
Offline usa apenas deteccao local, evitando bridges Docker no fallback de interfaces.
Sem endereco, use host/DNS administrativo conhecido.
O instalador detecta IP existente, nao aloca IP nem garante acesso por firewall/NAT; CORS nao e alterado para esse IP.
Tambem aceitam `API_PORT`, `LOCAL_MINIO_API_PORT` e `LOCAL_MINIO_CONSOLE_PORT`.
Portas explicitas ou persistidas nunca mudam silenciosamente: conflito interrompe
instalacao com orientacao para escolher outra porta. Bindings da propria instalacao
Compose sao preservados conforme projeto efetivo, diretorio e servico; atualizacao
ignora overrides de portas herdados do shell e usa `.env`/defaults do Compose.
Aceita `PORTA`, `IPv4:PORTA` e `[IPv6]:PORTA`, incluindo valores entre aspas e
comentarios inline conforme parser do Compose. Bindings restritos nunca viram wildcard.
Instalacoes novas nao sobem MinIO: os backups ficam no volume de disco local (`/backups`, ou NAS via
`DUNCKOPS_BACKUP_NFS`) ou num S3/MinIO proprio cadastrado no painel. Instalacoes anteriores a 0.1.188
mantem o MinIO embutido (`COMPOSE_PROFILES=minio`) e as portas `LOCAL_MINIO_*`.
CORS personalizado permanece intacto. Comparacoes IPv6 ambiguas falham conservadoramente.

Preflight exige `ss` (pacote `iproute2`) ou `netstat` (`net-tools`), `curl` e acesso ao Docker.
Outra aplicacao pode ocupar porta depois da verificacao. Sucesso exige startup Docker
e HTTP local Web/API, com ate 30 tentativas por servico (timeout 3s, pausa 2s).
Falha mostra status e comando de logs privados, sem anunciar sucesso.
Instalador nao interrompe servicos existentes nem altera Coolify, proxy ou firewall.
Opcionalmente, configure manualmente proxy reverso existente do Coolify para encaminhar
dominio HTTPS a porta Web escolhida, usando endereco alcancavel pelo proxy (localhost
do container do proxy nao e localhost da VPS). Ajuste CORS para dominio quando necessario.

Alternativa segura: execute na sua maquina, editando usuario, host e porta SSH reais:

```bash
SSH_USER='usuario'; SSH_HOST='host-ou-dns-da-vps'; SSH_PORT='22'
ssh -N -o ExitOnForwardFailure=yes -L 127.0.0.1:8585:127.0.0.1:8585 -p "$SSH_PORT" "$SSH_USER@$SSH_HOST"
```

Com tunel ativo, abra `http://localhost:8585/login` (offline: `/setup`). Substitua
ambas portas `8585` pela Web selecionada; destino deve ser host local do binding
(`0.0.0.0` usa `127.0.0.1`, `::` usa `[::1]`). Resumo imprime comando correspondente.
Porta local deve estar livre. IP detectado serve somente diagnostico, nao prova acesso externo.
Diretorio personalizado: inclua `DUNCKOPS_INSTALL_DIR=/seu/diretorio` no `sudo env`
do comando online/offline. Em conflito, resumo fornece comando executavel com esse diretorio.

## Contribuindo

Issues e pull requests são bem-vindos: veja [CONTRIBUTING.md](CONTRIBUTING.md). Vulnerabilidades devem ser relatadas em privado, conforme [SECURITY.md](SECURITY.md).

## Apoie o projeto

O DunckOps é gratuito e continua assim. Se ele é útil para você ou para sua empresa, considere [patrocinar no GitHub Sponsors](https://github.com/sponsors/dunck01): o apoio financia tempo de desenvolvimento, a infraestrutura de testes dos cinco motores e a distribuição das releases. Patrocinar é opcional e não libera nenhum recurso; dar uma estrela no repositório e contribuir também ajudam muito.

## Licença

Distribuído sob a licença [Apache-2.0](LICENSE). Componentes de terceiros mantêm suas próprias licenças: veja [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
