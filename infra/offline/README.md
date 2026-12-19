# Instalacao offline DunckOps

## Antes de comecar

- Use uma VPS Linux `amd64` com Docker Engine e Docker Compose v2 ja instalados.
- Reserve espaco em disco para o bundle, imagens Docker e dados da plataforma.
- Para operacoes multi-engine, instale previamente no Docker do host as imagens de engine exigidas. Bundle nao inclui imagens de banco de clientes nem runtimes de snapshot/copia/operacao.
- Use um pendrive ou midia removivel confiavel.

## Em uma maquina com internet

1. Acesse `https://github.com/dunck01/dunckops-db/releases/latest`.
2. Baixe `dunckops-offline-vX.Y.Z.tar.xz` e `dunckops-offline-vX.Y.Z.tar.xz.sha256` e confira: `sha256sum -c dunckops-offline-vX.Y.Z.tar.xz.sha256`.
3. Copie os dois arquivos para o pendrive.

## Na VPS isolada

1. Copie o bundle para um diretorio local.
2. Extraia o arquivo: `tar -xf dunckops-offline-vX.Y.Z.tar.xz` (requer `xz-utils`, padrao nas distros).
3. Entre no diretorio extraido.
4. Execute `sudo bash install-offline.sh`.
5. Abra `/setup` apenas em dominio HTTPS do proxy existente ou localhost via tunel SSH indicado no resumo. Nunca envie token/senha por HTTP publico.

Portas padrao ocupadas em instalacao nova recebem alternativas livres desde `9003`.
Web e API (e as portas do MinIO embutido, so em instalacoes antigas que ja o tem) sao verificadas e persistidas no `.env`; reinstalacao
preserva valores existentes. Escolha explicita: `sudo env WEB_PORT=9200 bash install-offline.sh`.
Diagnostico remoto usa IPv4 local de rota/interface, sem consulta externa; nao garante
acesso por firewall/NAT. Sem endereco, use host/DNS administrativo conhecido.
Bindings aceitam `PORTA`, `IPv4:PORTA` e `[IPv6]:PORTA`, aspas e comentarios do Compose.
Restricoes de host sao preservadas. Sucesso exige HTTP local Web/API (ate 30 tentativas
por servico, timeout 3s e pausa 2s), nao alcance externo.
Conflito explicito interrompe instalacao, sem parar outros servicos. Requer `curl` e `ss`
(`iproute2`) ou `netstat` (`net-tools`). Coolify/proxy/firewall nao sao alterados;
proxy HTTPS existente pode ser configurado manualmente para porta Web escolhida.
Instalacoes novas nao sobem MinIO: os backups vao para o volume de disco local (`/backups`, ou NAS via
`DUNCKOPS_BACKUP_NFS`) ou para um S3/MinIO proprio cadastrado no painel.

Na sua maquina, edite acesso SSH real e mantenha tunel ativo:

```bash
SSH_USER='usuario'; SSH_HOST='host-ou-dns-da-vps'; SSH_PORT='22'
ssh -N -o ExitOnForwardFailure=yes -L 127.0.0.1:9000:127.0.0.1:9000 -p "$SSH_PORT" "$SSH_USER@$SSH_HOST"
```

Abra `http://localhost:9000/setup`. Substitua portas e destino pelo comando gerado
no resumo, inclusive IPv6/binding restrito; porta local deve estar livre.
Para diretorio personalizado, use `sudo env DUNCKOPS_INSTALL_DIR=/seu/diretorio WEB_PORT=9200 bash /caminho/real/install-offline.sh`.
Conflitos imprimem caminho absoluto do bundle e preservam diretorio de instalacao.

O bundle inclui dependencias da plataforma: API, Worker, Web, Docker Agent, runtime de backup e PostgreSQL 17 interno. Imagens e ferramentas de engines de clientes ficam sob responsabilidade do operador.

## Imagens Core opcionais

Bundles offline nao incluem imagens de engines nem runtimes de snapshot/copia/
operacao. O operador deve instalar previamente a versao suportada do banco e
runtimes aprovados exigidos fora do bundle. Com `MULTI_ENGINE_OPERATIONS_ENABLED=true`,
o agente anuncia somente engines/versoes locais; operacoes sem imagem ou runtime
necessario falham sem pull. Instalar todas as versoes suportadas nao e necessario.

Com MULTI habilitado, a instalacao nao exige todas as versoes suportadas. O
operador instala apenas engines/versoes que pretende administrar e os runtimes
de operacao correspondentes. O agente anuncia imagens locais e nao baixa imagens
de engine quando `ENGINE_PROVISIONING_ALLOW_IMAGE_PULL=false`; Compose usa
`up --pull never`.

Secrets ficam em `/opt/dunckops/.env` (ou `DUNCKOPS_INSTALL_DIR/.env`), com permissao `600`; o instalador mostra apenas o link de primeiro acesso, com o token de setup no fragmento (`/setup#token=...`). `DUNCKOPS_SETUP_TOKEN` e gerado aleatoriamente com 64 caracteres e permanece estavel em reinstalacoes/atualizacoes.

## Primeiro acesso

1. Abra o link mostrado no final da instalacao (`http://<ip>:9000/setup#token=...`). Sem ele, abra `/setup` e cole o valor de `sudo grep '^DUNCKOPS_SETUP_TOKEN=' /opt/dunckops/.env`.
2. Informe nome, email e senha: essa conta e o Owner local. A organizacao pode ser renomeada depois em Configuracoes.
3. Apos o bootstrap, use o login local da VPS; nao ha `/setup` em instancia ja configurada.

## Atualizacoes

Baixe um bundle de versao mais nova, transfira-o pela midia removivel e execute o instalador novamente no mesmo diretorio de instalacao. `.env`, token e volumes sao preservados. Mantenha backup privado de `.env` junto aos dados para recuperacao.

Configuracao manual aceita o alias `Setup__Token` (token aleatorio com pelo menos 32 caracteres). Use valores em uma linha; instaladores escapam valores para `.env` sem executar seu conteudo. Valores persistidos prevalecem sobre ambiente do processo em reinstalacoes.
