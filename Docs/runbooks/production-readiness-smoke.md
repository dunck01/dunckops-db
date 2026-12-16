# Smoke Manual de Prontidao Operacional

Use este roteiro antes de vender ou publicar uma versao candidata. Ele gera evidencia real de que backup, PITR e restore funcionam fora do ambiente de desenvolvimento.

## Ambiente

- [ ] VPS limpa com Docker e rede de producao simulada.
- [ ] PostgreSQL de teste com dados iniciais identificaveis.
- [ ] Storage S3/R2 privado configurado.
- [ ] API, Worker, Web e Docker Agent rodando.
- [ ] Empresa e Owner criados em `/setup`.

## Prova de backup

- [ ] Cadastrar servidor.
- [ ] Cadastrar banco PostgreSQL.
- [ ] Validar conexao.
- [ ] Criar politica de backup.
- [ ] Executar backup full.
- [ ] Confirmar job concluido.
- [ ] Confirmar arquivo no storage.
- [ ] Confirmar evento em auditoria.

## Prova de PITR

- [ ] Inserir registro `antes_do_incidente`.
- [ ] Aguardar WAL/backup cobrir o ponto.
- [ ] Registrar timestamp exato.
- [ ] Inserir registro `depois_do_incidente`.
- [ ] Executar restore PITR para o timestamp salvo.
- [ ] Confirmar que `antes_do_incidente` existe.
- [ ] Confirmar que `depois_do_incidente` nao existe.
- [ ] Salvar print/log do resultado.

## Prova de restore isolado

- [ ] Restaurar em clone isolado.
- [ ] Confirmar que o banco original nao foi alterado.
- [ ] Validar conexao no clone.
- [ ] Executar query de verificacao.
- [ ] Destruir clone apos validacao.

## Resiliencia

- [ ] Derrubar API durante job e confirmar recuperacao/erro rastreavel.
- [ ] Reiniciar Worker e confirmar retomada ou falha segura.
- [ ] Simular storage indisponivel e confirmar alerta.

## RBAC e operacoes destrutivas

- [ ] Usuario viewer nao consegue executar restore/destruir clone.
- [ ] Operacao destrutiva exige confirmacao forte.
- [ ] Evento aparece em auditoria com usuario e correlation id.

## Resultado

- [ ] Data da execucao:
- [ ] Versao/commit testado:
- [ ] Ambiente:
- [ ] Evidencias salvas em:
- [ ] Aprovado para venda: sim/nao
