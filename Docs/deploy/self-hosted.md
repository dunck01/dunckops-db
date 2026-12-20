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
API_PORT=8586
WEB_PORT=8585
CORS_ORIGINS=https://app.example.com
```

O painel self-hosted pode rodar em rede privada. Quando exposto, use HTTPS e CORS allowlist restrita.

## Instalacao

O instalador publico fica em `https://get.dunckops.com/install.sh` e usa imagens publicas do GHCR. Os secrets locais da VPS sao gerados no `.env`, com permissao `600`, e nenhum deles e impresso. Ao final, o instalador mostra o endereco de primeiro acesso (`http://<ip>:8585/setup`). O painel usa a porta `8585` (instalacoes anteriores mantem a porta gravada no `.env`, normalmente `9000`); se estiver ocupada, o instalador escolhe a proxima livre. Para escolher outra: `curl -fsSL https://get.dunckops.com/install.sh | WEB_PORT=8080 bash`. As mensagens dos scripts saem em `pt-BR` ou `en`: `DUNCKOPS_LANG=pt-BR` (ou `en`) na linha do instalador; sem ele, vale o idioma do servidor (`LANG`). A escolha fica no `.env` e e seguida por `update.sh`, `rollback.sh` e `dunckops reset-password`.

O pacote self-hosted sobe os servicos locais necessarios por padrao: `dunckops-db` (Postgres de controle), `backups-init`, `api`, `worker`, `web` e `docker-agent`. Instalacoes novas usam `dunckops-control-db` para o Postgres de controle: o `postgres:17-alpine` oficial sem o JIT (LLVM, ~200 MB), com os mesmos binarios e formato de dados; instalacoes anteriores seguem com `postgres:17-alpine` (`DUNCKOPS_CONTROL_DB_IMAGE` no `.env`). Ferramentas de cada engine so sao baixadas quando a engine e usada. Quando o proprio instalador instala o Docker, ele limpa o cache de pacotes e desliga o image store do containerd (`/etc/docker/daemon.json`), que guardaria uma copia compactada extra de cada imagem; um Docker ja existente nao e alterado. Os dados ficam em volumes Docker persistentes da propria VPS. Cada projeto novo recebe o storage padrao "Disco local" (volume `dunckops-local-backups`, montado em `/backups`; NAS via `DUNCKOPS_BACKUP_NFS`). Para tirar os backups da VPS, cadastre um MinIO/S3 proprio, R2, Azure Blob ou SFTP e use-o como destino ou replica. Instalacoes anteriores a 0.1.188 mantem o MinIO embutido: o instalador e o `update.sh` detectam as credenciais `LOCAL_MINIO_*` no `.env` e gravam `COMPOSE_PROFILES=minio`.

O painel mostra um link discreto e estatico para apoiar o projeto (GitHub Sponsors, sem rastreamento, nao libera nada). Para esconder, por exemplo em instalacoes entregues a clientes, defina `DUNCKOPS_HIDE_SUPPORT_LINKS=true` no `.env` e rode `docker compose up -d api`.

## Primeiro Acesso (`/setup`)

Online e offline usam o mesmo fluxo. Abra o endereco mostrado no final da instalacao e informe nome, email e senha: essa conta e o Owner. A organizacao e criada como "Minha organizacao" e pode ser renomeada em Configuracoes. Abrir o painel antes do setup leva direto a `/setup`. Equipe e demais usuarios acessam com contas locais desta VPS. Nao ha seed legado de admin; instancia ja configurada nao pode repetir o bootstrap.

- Ate a primeira conta existir, quem abrir `/setup` pode cria-la (como Coolify e similares). Crie a conta logo apos instalar, antes de divulgar o endereco.
- Opcional: para fechar essa janela, defina `DUNCKOPS_SETUP_TOKEN` (alias `Setup__Token`, minimo 32 caracteres) no `.env` antes de subir os containers. Com ele, o instalador mostra `/setup#token=...` e a tela exige o token. Valor curto demais deixa `/setup` indisponivel. Instaladores escapam valores para `.env` sem executar seu conteudo.
- Ambientes isolados usam `infra/scripts/install-offline.sh`, distribuido no [bundle offline](../../infra/offline/README.md).

Com o token opcional, ele vai no fragmento do link (depois de `#`): o navegador nao o envia ao servidor nem a proxies, a tela o tira da barra de endereco e ele perde o efeito quando o primeiro administrador e criado. Sem o link, a tela pede o valor de `sudo grep '^DUNCKOPS_SETUP_TOKEN=' /opt/dunckops/.env` (aspas sao ignoradas). Para uso continuo, publique o painel atras de HTTPS ou use tunel SSH. Nao publique `.env`, `docker inspect` ou saida de `docker compose config`, pois podem conter secrets.

## Esqueci A Senha

Nao ha recuperacao por email. Membros pedem a um Owner/Admin a redefinicao em Configuracoes > Membros. O Owner (ou o unico administrador) gera no servidor um codigo de uso unico:

```bash
sudo docker exec -it dunckops-api dunckops reset-password voce@email.com
```

- O codigo vale 30 minutos e uma unica vez; so o mais recente funciona. No banco fica apenas o hash SHA-256.
- Use-o em "Esqueci minha senha" na tela de login, ou abra `http://<endereco-do-painel>/reset-password#token=<codigo>`.
- Trocar a senha encerra todas as sessoes abertas da conta e zera o bloqueio por tentativas.
- Perdeu o app autenticador? Acrescente `--disable-mfa`; configure o MFA de novo depois de entrar.
- Emissao e uso ficam no log de auditoria (`auth.password_reset.issued` / `auth.password_reset.completed`).
- So quem tem root no servidor consegue rodar o comando, e quem tem root ja controla banco, `.env` e backups: nada novo fica exposto na web.

## Acesso Aos Bancos Pela Internet

Bancos criados pelo DunckOps escutam so no proprio servidor (`127.0.0.1`). Para usar um banco em aplicacoes fora do
servidor, abra **Acesso pela internet** na pagina do banco: o painel mostra `IP:porta` e copia a URL de conexao.

- Um pequeno repassador (a imagem do agente em modo `tcp-proxy`, ~10 MB de RAM) publica a porta e repassa para o banco
  pela rede Docker. O banco nao e recriado nem reiniciado; fechar o acesso remove o repassador.
- Porta automatica (24000-31999) ou escolhida (1024-65535). **IPs permitidos** aceita IPs e faixas CIDR; vazio = qualquer IP.
- PostgreSQL, MySQL, MariaDB e MongoDB (a URL do MongoDB usa `directConnection=true`). Apache Cassandra ainda nao: use um
  tunel SSH (`ssh -N -L <porta>:127.0.0.1:<porta> usuario@servidor`).
- Portas publicadas pelo Docker passam por cima do `ufw`. Se o provedor da VPS tiver firewall no painel dele, libere a porta la.

## Atualizacao E Recuperacao

Instaladores nao geram token de setup; se o `.env` tiver um (inclusive o alias `Setup__Token`), ele e mantido, com prioridade sobre variaveis do processo. `scripts/update.sh` preserva `.env` e volumes; nao gera novos IDs. Faca backup privado de `.env` junto dos dados e restaure ambos na mesma instalacao. Nao apague `.env` entre bundles.

## Imagens Proprias E Agente Remoto

Instalacoes com as imagens oficiais (`ghcr.io/dunck01`) nao precisam de nenhuma configuracao: cada release publica `releases/vX.Y.Z/agent-release-envelope.json`, assinado com a chave do projeto, e a API traz a chave publica embutida. O envelope aprova o digest exato da imagem do Docker Agent que servidores remotos (SSH) podem baixar. A assinatura garante procedencia, nao licenca: nada e bloqueado por ela, e sem envelope valido o painel cai para aprovacao manual.

Quem compila e publica as proprias imagens (fork, registry proprio) tem tres caminhos:

1. **Fork com chave propria (recomendado).** Gere a chave e troque o trust anchor embutido:

   ```bash
   infra/scripts/rotate-agent-release-key.sh minhaorg-release-2027
   git add infra/offline/agent-release-public.pem apps/api-dotnet/DunckOps.Infrastructure/Services/AgentReleaseApproval.cs
   ```

   A chave privada fica em `~/.config/dunckops/agent-release-signing-key.pem` (ou `AGENT_RELEASE_SIGNING_KEY_FILE`), nunca no Git. Publique com `REGISTRY_OWNER=minhaorg pnpm release:next`: as imagens vao para `ghcr.io/minhaorg`, o Docker Agent leva o owner embutido (runtimes dos motores no servidor remoto saem do mesmo registry) e o envelope e assinado com a sua chave. Nas instalacoes, defina `REGISTRY_OWNER=minhaorg` no `.env`. Perder a chave nao quebra nada: gere outra no proximo release.

2. **Imagens oficiais da API com agente proprio.** Mantenha a API oficial e adicione a sua chave publica, sem substituir a do projeto:

   ```bash
   AGENT_RELEASE_TRUSTED_KEYS={"minhaorg-release-2027":"-----BEGIN PUBLIC KEY-----\n...\n-----END PUBLIC KEY-----"}
   ```

   Assine o envelope com `AGENT_RELEASE_SIGNING_KEY_FILE=... node infra/scripts/sign-agent-release.mjs manifest.json envelope.json minhaorg-release-2027` (formato do manifest em `publish-local.ps1`) e coloque-o em `/opt/dunckops/agent-release/envelope.json`. `scripts/update.sh` substitui esse arquivo pelo envelope oficial da release; recoloque o seu depois de cada atualizacao.

3. **Aprovacao manual, sem chave.** Informe no `.env` `AGENT_APPROVED_IMAGE_DIGEST=ghcr.io/minhaorg/dunckops-docker-agent@sha256:<digest>` (ou o image id) e `AGENT_APPROVED_VERSION=X.Y.Z`. Nesse modo a imagem precisa estar carregada no servidor remoto; ela nao e baixada automaticamente.

Imagens do agente remoto aceitas: `ghcr.io/<owner>/dunckops-docker-agent@sha256:<digest>` ou um digest/image id local.
