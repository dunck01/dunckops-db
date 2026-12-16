# Ferramentas por engine sob demanda

Instalação e atualização baixam somente serviços principais. Flags de recursos
não implicam download de todos os runtimes. `ENGINE_RUNTIME_PRELOAD=true` mantém
o pré-download opcional para operadores que desejam preparar todas as ferramentas.
O bundle offline continua sendo uma distribuição completa.

Na criação/importação gerenciada, o agente prepara as ferramentas configuradas
da engine selecionada, conforme os recursos habilitados. Não baixa ferramentas
de outras engines nem todas as versões dos servidores. Na cópia MySQL/MariaDB,
seleciona o runtime da família efetivamente detectada na origem.

Para containers existentes, os executores de operações verificam suas imagens
antes do uso e baixam o que faltar. Não há monitoramento automático de qualquer
container externo: ele deve passar pelo cadastro/autorização da plataforma.
Diagnósticos e consultas de status continuam sem download.

## Regras de segurança e cache

- Inspecionar primeiro a imagem local; reutilizar sem baixar novamente.
- Serializar downloads e reinspecionar após adquirir o lock.
- Respeitar cancelamento e falhas reportadas pelo daemon Docker.
- Baixar automaticamente somente runtimes GHCR configurados pelo operador,
  com tags de release X.Y.Z, e imagens oficiais compatíveis de servidores.
- Overrides locais/customizados ausentes e referências não versionadas não
  autorizam downloads arbitrários.
- `ENGINE_PROVISIONING_ALLOW_IMAGE_PULL=false` preserva operação offline:
  imagens devem estar instaladas previamente.
- Falha no download impede a operação; não gera backup ou integridade fictícios.

Essa alteração exige nova publicação para alcançar instalações existentes.
Não modifica a release 0.1.141 já publicada.
