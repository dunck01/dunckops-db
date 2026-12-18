# Contribuindo com o DunckOps

Obrigado pelo interesse! Issues, discussões e pull requests são bem-vindos.

## Antes de começar

- Leia `agents.md`: ele descreve os pilares do produto (proteção automática e
  verificável), o isolamento entre engines e as regras de localização.
- Para mudanças grandes, abra antes uma issue ou discussão para alinhar a ideia.
- Vulnerabilidades não devem virar issue pública: veja [SECURITY.md](SECURITY.md).

## Ambiente

Requisitos: Node 22+, pnpm, .NET SDK 10 e Docker (ou Podman).

```bash
pnpm install
pnpm local:up        # PostgreSQL e MinIO locais
pnpm dev:control     # API, Worker e web
```

## Regras do código

- Use sempre `pnpm` (não adicione lockfiles de npm ou yarn).
- Backend em DDD + CQRS: endpoints despacham comandos/queries do MediatR; a
  lógica fica em `Application`/`Infrastructure`.
- Migrations do EF Core somente via `pnpm db:migration <Nome>`.
- Todo texto visível ao usuário precisa de pt-BR e en
  (`node .agents/skills/i18n-check/scripts/i18n-check.mjs --changed`).
- Cada engine usa a própria terminologia e o próprio formato de connection string.
- Nunca commite segredos, endereços de laboratório ou dados pessoais
  (`pnpm secrets:check`).
- Não adicione verificação de licença, planos, telemetria ou chamadas externas
  obrigatórias: o projeto é 100% open source e self-hosted.

## Validação

```bash
pnpm ci:local        # build, lint, testes e verificações
```

O GitHub Actions roda a mesma validação em todo pull request (`.github/workflows/ci.yml`).

Mudanças em backup, restore, PITR, storage ou instalação devem ser validadas em
uma VM real (veja `.agents/skills/vm-lab` e `.agents/skills/test-round`).

## Pull requests

- Um assunto por PR, com descrição do problema, da solução e de como foi testado.
- Mantenha o histórico limpo e use [Conventional Commits](https://www.conventionalcommits.org/)
  (`feat:`, `fix:`, `perf:`, `docs:`, `chore:`...). Ao entrar na `main`, `feat`, `fix` e `perf`
  publicam uma nova versão automaticamente; os demais tipos não geram release.
- Ao enviar uma contribuição, você concorda em licenciá-la sob a Apache-2.0.
