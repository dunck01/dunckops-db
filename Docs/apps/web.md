# Web App

`apps/web` e o painel operacional DunckOps.

URL local: `http://localhost:5173`.

Responsabilidades:

- Projetos, bancos, backups, restores, storage, servidores, SQL client, auditoria e observabilidade operacional.
- Primeiro acesso em `/setup` (token de instalacao + empresa e Owner) e login local com MFA.
- Projeto open source: sem telas de licenca, plano ou upsell.

## Fluxos Operacionais

| Fluxo | Telas principais | Hooks TanStack | Observacoes |
|---|---|---|---|
| Onboarding operacional | `Dashboard`, `Projects`, `StorageConfigPage`, `ServersPage`, `Databases` | `useDashboard`, `useProjects`, `useStorage`, `useServers`, `useDatabases` | Deve conduzir projeto -> storage -> servidor -> banco sem expor segredos completos. |
| Backup | `DatabaseDetail`, `BackupPoliciesPage`, `JobsPage` | `useBackups`, `useBackupPolicy`, `useSaveBackupPolicy`, `useJobs` | Acoes de backup respeitam capabilities do engine e RBAC. |
| Restore/PITR | `DatabaseDetail`, `RestoreWizard`, `JobDetailPage` | `useRestore`, `useValidateRestore`, `usePitrTimeline`, `useJob` | Restore deve usar confirmacao forte e destino isolado/clone. |
| SQL Client | `SqlClientPage`, `SqlClientComponents` | `useSqlClient`, `useDatabaseSchema`, `useExecuteQuery` | Cancelamento usa `AbortController`; historico mascara dados sensiveis. |
| Auditoria e alertas | `AuditLogsPage`, `AlertsPage`, `Dashboard` | `useAuditLogs`, `useAlerts`, `useAcknowledgeAlert` | Eventos precisam de nomes legiveis, filtros e correlation id quando disponivel. |
| Membros e permissoes | `SettingsPage`, `MembersSettings` | `useMembers`, `usePermissions`, `useAuth` | Usuarios restritos devem ver empty state especifico quando nao tiverem bancos liberados. |

## Estado dos Hooks TanStack

- Queries de leitura usam `useQuery` com `queryKey` estavel por recurso: `['dashboard']`, `['database', id]`, `['jobs', filters]`.
- Mutations devem invalidar queries relacionadas no `onSuccess`, por exemplo jobs, dashboard, backup policy e detalhes do banco.
- Formularios devem usar `FormAlert` para erro inline e `useToast` para sucesso/falha operacional.
- Operacoes destrutivas devem usar `useConfirmDialog` com texto digitado quando houver risco de perda de dado ou acesso.
- Queries dependentes precisam de `enabled: !!id` ou id `undefined` para evitar chamadas incompletas.
- Polling deve ser usado apenas para telas operacionais vivas: jobs ativos, alertas e metricas.
- Mensagens de API devem passar por `getApiErrorMessage` para preservar ProblemDetails sem vazar detalhes brutos.

## Capabilities na UI

A tela de detalhes do banco recebe `capabilities` do backend e deve ocultar ou bloquear:

- Backups/PITR quando o engine nao suportar backup fisico/logico ou PITR.
- Restore Wizard quando `supportsCloneRestore` e `supportsPitr` forem falsos.
- SQL Client quando `supportsSqlClient=false`.
- Schema browser quando `supportsSchemaBrowser=false`.

Quando capabilities ainda nao estiverem carregadas, a UI pode assumir suporte temporario para evitar flicker, mas deve corrigir imediatamente quando o DTO chegar.

## SQL Client Read-Only

O SQL Client deve usar uma credencial PostgreSQL separada da credencial de backup. A conta de backup precisa de permissoes operacionais para WAL/PITR; a conta do SQL Client deve ser limitada a leitura para reduzir impacto caso uma sessao web, token ou connection string seja comprometida.

Modelo recomendado por banco gerenciado:

```sql
CREATE ROLE dunckops_sql_readonly LOGIN PASSWORD '<senha-forte>';
GRANT CONNECT ON DATABASE app_db TO dunckops_sql_readonly;
GRANT USAGE ON SCHEMA public TO dunckops_sql_readonly;
GRANT SELECT ON ALL TABLES IN SCHEMA public TO dunckops_sql_readonly;
GRANT SELECT ON ALL SEQUENCES IN SCHEMA public TO dunckops_sql_readonly;
ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT ON TABLES TO dunckops_sql_readonly;
ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT ON SEQUENCES TO dunckops_sql_readonly;
```

Regras operacionais:

- Use esta credencial na connection string cadastrada para consultas interativas quando o SQL Client estiver habilitado.
- Nao reutilize usuario `postgres`, usuario da aplicacao, usuario de migracao ou usuario usado pelo WAL-G/backup.
- Revogue a credencial com `ALTER ROLE dunckops_sql_readonly NOLOGIN;` ou rotacione a senha se houver suspeita de exposicao.
