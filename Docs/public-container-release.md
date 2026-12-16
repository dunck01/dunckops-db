# Acesso público às imagens de instalação

O instalador de produção não deve exigir credenciais GitHub na VPS.
Push autenticado no GHCR não comprova que uma imagem permite pull anônimo.
Pacotes novos do GHCR podem nascer privados, independentemente da visibilidade
do repositório de código.

## Configuração inicial no GitHub

Na conta proprietária, abrir cada pacote abaixo em **Packages → Package settings
→ Change visibility → Public**. Tornar público é irreversível; alterar somente
os runtimes de distribuição listados, nunca todos os pacotes da conta.

- dunckops-api
- dunckops-worker
- dunckops-web
- dunckops-docker-agent
- dunckops-backup-runtime
- dunckops-engine-artifacts-runtime
- dunckops-mysql-snapshot-runtime
- dunckops-mariadb-snapshot-runtime
- dunckops-mysql-operations-runtime
- dunckops-mariadb-operations-runtime
- dunckops-mongo-operations-runtime
- dunckops-cassandra-operations-runtime
- dunckops-engine-copy-runtime

GitHub documenta a alteração de visibilidade pela interface de configurações
do pacote. Não confundir concessão de acesso a um repositório ou workflow com
permissão pública de download.

## Gate de publicação

`infra/scripts/publish-local.ps1` verifica anonimamente os manifests de todas
as imagens e variantes versionadas, após o push e antes de atualizar os assets
de distribuição, `version.json`, a tag Git e a GitHub Release. Uma falha bloqueia
a divulgação da nova versão. A verificação não usa credenciais do Docker.

Verificação pontual, sem build ou publicação:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "& './infra/scripts/check-public-images.ps1' -Owner dunck01 -ImageReferences @('dunckops-api:0.1.141','dunckops-mysql-snapshot-runtime:0.1.141')"
```

Depois de corrigir a visibilidade, a mesma tag publicada fica acessível sem
rebuild. Repetir a instalação somente após confirmar acesso anônimo. Não
desativar flags, introduzir tokens na VPS nem fixar overrides antigos como
substituto para corrigir a distribuição pública.
