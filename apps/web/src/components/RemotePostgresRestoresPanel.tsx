import { useState } from 'react';
import { isAxiosError } from 'axios';
import type { RemotePostgresRestore, RemotePostgresBackup } from '@dunckops/contracts';
import { useRemotePostgresRestoreAction, useRemotePostgresRestores } from '../hooks/useRemotePostgres';
import { Button } from './ui/Button';
import { createOperationId } from '../lib/createOperationId';
import { getApiErrorMessage } from '../lib/apiError';
import { t } from '../lib/i18n';

function stateLabel(state: RemotePostgresRestore['state']) {
  switch (state) {
    case 'queued': return t('Restauração enfileirada; sem despacho confirmado');
    case 'dispatching': return t('Restauração despachada; resultado ainda não confirmado');
    case 'running': return t('Restauração física em execução');
    case 'completed': return t('Restauração física concluída e verificada');
    case 'failed': return t('Execução de restauração terminou sem sucesso; recursos preservados');
    case 'verification_required': return t('Restauração anteriormente concluída não pôde ser confirmada; verificação necessária');
    default: return t('Resultado de restauração incerto; somente reconciliar');
  }
}

function fixtureProof(value: string | null) {
  try {
    const proof = JSON.parse(value ?? 'null');
    if (proof?.match !== true || !Number.isSafeInteger(proof.restoredRowCount) || proof.restoredRowCount <= 0 ||
      proof.restoredRowCount !== proof.expectedRowCount || !/^[0-9a-f]{32}$/.test(proof.restoredChecksumMd5) ||
      proof.restoredChecksumMd5 !== proof.expectedChecksumMd5) return null;
    return { count: proof.restoredRowCount as number, md5: proof.restoredChecksumMd5 as string };
  } catch {
    return null;
  }
}

export function RemotePostgresRestoresPanel({
  serverId,
  provisionId,
  completedBackups,
}: {
  serverId: string;
  provisionId: string;
  completedBackups: RemotePostgresBackup[];
}) {
  const [open, setOpen] = useState(false);
  const [acknowledged, setAcknowledged] = useState(false);
  const eligibleBackups = completedBackups.filter(b => b.fixtureCapturedAtUtc &&
    b.fixtureRowCount !== null && b.fixtureRowCount > 0 && /^[0-9a-f]{32}$/.test(b.fixtureChecksumMd5 ?? ''));
  const [selectedBackupId, setSelectedBackupId] = useState('');
  const [targetName, setTargetName] = useState('hml_pg17_restore');

  const storageKey = `dunckops.remote-postgres-restore-intent.${serverId}.${provisionId}`;
  const [intent, setIntent] = useState(() => {
    try {
      const saved = localStorage.getItem(storageKey);
      return { id: saved || createOperationId(), pending: !!saved, storageAvailable: true };
    } catch {
      return { id: createOperationId(), pending: false, storageAvailable: false };
    }
  });

  const restores = useRemotePostgresRestores(serverId, provisionId, open);
  const action = useRemotePostgresRestoreAction(serverId, provisionId);
  const items = restores.data?.items ?? [];
  const uncertain = intent.pending && !items.some(x => x.id === intent.id);
  const occupied = items.some(x => ['queued', 'dispatching', 'running', 'reconciliation_required'].includes(x.state));

  const activeBackupId = eligibleBackups.some(b => b.id === selectedBackupId) ? selectedBackupId : eligibleBackups[0]?.id || '';

  return (
    <section className="space-y-3 border-t border-slate-700 pt-3">
      <Button type="button" variant="secondary" onClick={() => setOpen(!open)}>
        {t('Restaurações físicas em destino isolado')}
      </Button>
      {open && (
        <>
          <p className="text-sm text-amber-200">
            {t('Restauração física do cluster PostgreSQL em destino isolado com volume, container e portas independentes. O volume de backup é montado estritamente como somente leitura e verificado com pg_verifybackup antes da cópia. PITR, espelho e DR ainda não disponíveis.')}
          </p>
          <p className="text-xs text-slate-400">
            {t('A autenticação do novo cluster é isolada com credencial criptografada exclusiva. Recursos parciais são preservados; não há retry automático.')}
          </p>

          {restores.data && !restores.data.enabled && (
            <p role="alert">{t('Restauração física remota desabilitada neste ambiente.')}</p>
          )}
          {restores.isError && <p role="alert">{getApiErrorMessage(restores.error)}</p>}
          {!intent.storageAvailable && (
            <p role="alert">{t('Armazenamento do navegador indisponível. Não é possível registrar uma solicitação segura de restauração.')}</p>
          )}
          {uncertain && (
            <p role="alert">
              {t('Solicitação de restauração não confirmada. Atualize e confira o mesmo ID antes de qualquer nova solicitação.')} {intent.id}
            </p>
          )}

          {eligibleBackups.length === 0 ? (
            <p className="text-xs text-slate-400">{t('Nenhum backup concluído com referência histórica dos dados fictícios. Prepare os dados e crie um novo backup.')}</p>
          ) : (
            <div className="space-y-2 rounded border border-slate-700 p-3 text-xs">
              <div>
                <label className="block mb-1 font-medium">{t('Backup de origem:')}</label>
                <select
                  className="w-full rounded bg-slate-800 border border-slate-600 p-1 text-slate-200"
                  value={activeBackupId}
                  onChange={e => setSelectedBackupId(e.target.value)}
                >
                  {eligibleBackups.map(b => (
                    <option key={b.id} value={b.id}>
                      {b.id} ({b.manifestSha256?.substring(0, 12)}...)
                    </option>
                  ))}
                </select>
              </div>

              <div>
                <label className="block mb-1 font-medium">{t('Nome do destino isolado:')}</label>
                <input
                  type="text"
                  className="w-full rounded bg-slate-800 border border-slate-600 p-1 text-slate-200"
                  value={targetName}
                  onChange={e => setTargetName(e.target.value)}
                  placeholder="hml_pg17_restore"
                />
              </div>

              <label className="flex gap-2 text-sm pt-1">
                <input type="checkbox" checked={acknowledged} onChange={e => setAcknowledged(e.target.checked)} />
                {t('Confirmo a restauração física em destino isolado e reconheço criação de novo volume e container dedicados na VPS.')}
              </label>

              <Button
                type="button"
                disabled={
                  !acknowledged ||
                  !activeBackupId ||
                  !targetName ||
                  !restores.data?.enabled ||
                  restores.isError ||
                  restores.isFetching ||
                  action.isPending ||
                  occupied ||
                  uncertain ||
                  !intent.storageAvailable
                }
                onClick={() => {
                  const id = items.some(x => x.id === intent.id) ? createOperationId() : intent.id;
                  try {
                    localStorage.setItem(storageKey, id);
                  } catch {
                    setIntent({ id, pending: false, storageAvailable: false });
                    return;
                  }
                  setIntent({ id, pending: true, storageAvailable: true });
                  action.mutate(
                    {
                      restoreId: id,
                      backupId: activeBackupId,
                      targetName,
                      isolatedDestinationAcknowledged: true,
                    },
                    {
                      onSuccess: () => {
                        try {
                          if (localStorage.getItem(storageKey) === id) localStorage.removeItem(storageKey);
                        } catch {
                          /* ignore */
                        }
                        setIntent({ id: createOperationId(), pending: false, storageAvailable: true });
                        setAcknowledged(false);
                      },
                      onError: err => {
                        const code = isAxiosError(err) ? err.response?.data?.code : undefined;
                        if (
                          [
                            'remote_postgres.restore_worker_unavailable',
                            'remote_postgres.restore_conflict',
                            'remote_postgres.restore_invalid_target_name',
                             'remote_postgres.restore_target_name_conflict',
                             'remote_postgres.restore_fixture_reference_missing',
                          ].includes(code)
                        ) {
                          try {
                            if (localStorage.getItem(storageKey) === id) localStorage.removeItem(storageKey);
                          } catch {
                            /* ignore */
                          }
                          setIntent({ id, pending: false, storageAvailable: true });
                        }
                      },
                    }
                  );
                }}
              >
                {t('Enfileirar restauração em destino isolado')}
              </Button>
            </div>
          )}

          <Button
            type="button"
            variant="secondary"
            disabled={action.isPending || restores.isFetching}
            onClick={async () => {
              const result = await restores.refetch();
              if (result.data?.items.some(x => x.id === intent.id)) {
                try {
                  if (localStorage.getItem(storageKey) === intent.id) localStorage.removeItem(storageKey);
                } catch {
                  /* ignore */
                }
                setIntent({ id: createOperationId(), pending: false, storageAvailable: true });
              }
            }}
          >
            {t('Atualizar restaurações remotas')}
          </Button>

          {action.isError && <p role="alert">{getApiErrorMessage(action.error)}</p>}

          {items.map(restore => {
            const proof = fixtureProof(restore.comparisonProof);
            return (
            <article key={restore.id} className="space-y-1 rounded border border-slate-700 p-3 text-xs break-all">
              <p className="text-sm font-semibold">{stateLabel(restore.state)}</p>
              <p>{t('Operação:')} {restore.id}</p>
              <p>{t('Backup de origem:')} {restore.backupId}</p>
              <p>{t('Nome do destino:')} {restore.targetName}</p>
              {restore.targetContainerId && <p>{t('Container de destino:')} {restore.targetContainerId}</p>}
              {restore.targetVolumeName && <p>{t('Volume de destino na VPS:')} {restore.targetVolumeName}</p>}
              {restore.targetPort && <p>{t('Endereço interno na VPS alvo:')} 127.0.0.1:{restore.targetPort}</p>}
              {restore.verifiedManifestSha256 && (
                <>
                  <p>SHA-256 (backup_manifest verificado): {restore.verifiedManifestSha256}</p>
                  <p>{t('Bytes restaurados:')} {restore.restoredBytes} · {t('Arquivos:')} {restore.restoredFileCount}</p>
                </>
              )}
              {proof && restore.state === 'completed' && (
                <div className="mt-2 rounded bg-slate-800 p-2 text-emerald-300">
                  <p className="font-medium">{t('Prova matemática de integridade:')}</p>
                  <p>{t('Registros comparados com a referência histórica:')} {proof.count}</p>
                  <p>MD5: {proof.md5}</p>
                </div>
              )}
              {restore.state !== 'queued' && (
                <Button
                  type="button"
                  variant="secondary"
                  disabled={action.isPending}
                  onClick={() => action.mutate({ restoreId: restore.id, reconcile: true })}
                >
                  {t('Reconciliar restauração sem reexecutar')}
                </Button>
              )}
            </article>
            );
          })}
        </>
      )}
    </section>
  );
}
