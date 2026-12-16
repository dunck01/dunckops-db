# Self-Hosted Deploy

Deploy operacional instalado no ambiente do cliente.

## Apps

```text
apps/web
apps/api-dotnet
```

## Superficie Da API

Disponivel:

- Auth e identity locais (Owner criado em `/setup`, demais usuarios locais, MFA).
- Projetos, bancos, backups, restores, storage, servidores e SQL client.
- Observability operacional.
- Scheduler de backups/restores/metricas.

O DunckOps e open source (Apache-2.0): nao ha licenca, plano, cota comercial nem chamada a servico externo de entitlement.

## Env Principal

```text
ASPNETCORE_ENVIRONMENT=Production
ASPNETCORE_URLS=http://+:8080
API_PORT=9100
WEB_PORT=9000
CORS_ORIGINS=https://app.example.com
```

O painel self-hosted pode rodar em rede privada. Quando exposto, use HTTPS e CORS allowlist restrita.

## Instalacao

O instalador publico fica em `https://get.dunckops.com/install.sh` e usa imagens publicas do GHCR. Os secrets locais da VPS e o token de setup (`DUNCKOPS_SETUP_TOKEN`, 64 caracteres aleatorios) sao gerados no `.env`, com permissao `600`. O instalador nao imprime secrets.

O pacote self-hosted sobe os servicos locais necessarios por padrao: `dunckops-db` (Postgres), `minio`, `minio-init`, `api`, `worker`, `web` e `docker-agent`. Os dados ficam em volumes Docker persistentes da propria VPS.

## Primeiro Acesso (`/setup`)

Online e offline usam o mesmo fluxo. Em `/setup`, informe o token de instalacao e defina empresa, nome, email e senha do Owner. Equipe e demais usuarios acessam com contas locais desta VPS. Nao ha seed legado de admin nem cadastro anonimo de administrador; instancia ja configurada nao pode repetir o bootstrap.

- API recebe `Setup__Token` a partir de `Setup__Token` ou `DUNCKOPS_SETUP_TOKEN`; minimo 32 caracteres e aleatorio. Instaladores escapam valores para `.env` sem executar seu conteudo.
- Para deploy manual, defina o token no `.env` antes de subir os containers; sem token valido, `/setup` fica indisponivel.
- Ambientes isolados usam `infra/scripts/install-offline.sh`, distribuido no [bundle offline](../../infra/offline/README.md).

Consulte `.env` apenas em terminal administrativo privado, por exemplo `sudo grep '^DUNCKOPS_SETUP_TOKEN=' /opt/dunckops/.env`. Copie somente valor do token, sem aspas delimitadoras, para o campo de senha em `/setup`; nunca use o token como parametro de URL ou argumento de comando. Use HTTPS ou tunel SSH. Nao publique `.env`, `docker inspect` ou saida de `docker compose config`, pois podem conter secrets.

## Atualizacao E Recuperacao

Instaladores reutilizam o token persistido, inclusive o alias `Setup__Token`, com prioridade sobre variaveis do processo. `scripts/update.sh` preserva `.env` e volumes; nao gera novos IDs. Faca backup privado de `.env` junto dos dados e restaure ambos na mesma instalacao. Nao apague `.env` entre bundles.
