# Runbook: Rotacao Emergencial de SECRET_ENCRYPTION_KEY

## Sinais

- Suspeita de exposicao da chave.
- Vazamento de ambiente, backup ou log contendo `SECRET_ENCRYPTION_KEY`.
- Mudanca obrigatoria de cofre/KMS.

## Acao Imediata

- Congelar operacoes que criam ou alteram segredos.
- Restringir acesso ao ambiente comprometido.
- Fazer backup criptografado do banco da plataforma antes da rotacao.
- Identificar versao atual da chave e escopo dos segredos afetados.

## Rotacao

- Criar nova chave forte e registrar nova versao no cofre.
- Executar processo de recriptografia versionada dos segredos.
- Reiniciar API e worker com a nova versao.
- Testar leitura de connection strings, storage configs e tokens.
- Revogar a chave antiga somente apos validar todos os segredos recriptografados.

## Pos-Incidente

- Rotacionar credenciais de banco/storage que podem ter sido expostas.
- Auditar logs, snippets e respostas HTTP do periodo.
- Registrar timeline, impacto, responsaveis e melhoria preventiva.
