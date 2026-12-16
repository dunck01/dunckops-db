import { t } from '../lib/i18n';
import { useState, useEffect } from 'react';
import { Check, X, Shield, ChevronDown, ChevronUp } from 'lucide-react';
import type { DatabaseInstance } from '../hooks/useDatabases';
import {
  SELECTABLE_PERMISSIONS,
  PERMISSION_TEMPLATES,
  useUpdateMember,
  type Member,
  type MemberAccessScope,
} from '../hooks/useMembers';
import { useDatabaseAccess, useUpdateDatabaseAccess, type DatabasePermission } from '../hooks/useUsers';
import { getApiErrorMessage } from '../lib/apiError';
import { useToast } from '../contexts/ToastContext';
import { Button } from './ui/Button';

interface MemberDatabaseAccessEditorProps {
  member: Member;
  databases: DatabaseInstance[];
  companyId?: string;
  onClose: () => void;
}

interface BankGrantState {
  enabled: boolean;
  permissions: DatabasePermission[];
  isExpanded?: boolean;
}

export function MemberDatabaseAccessEditor({
  member,
  databases,
  companyId,
  onClose,
}: MemberDatabaseAccessEditorProps) {
  const { data, isLoading, isError } = useDatabaseAccess(member.userId);
  const updateAccess = useUpdateDatabaseAccess();
  const updateMember = useUpdateMember(companyId);
  const { success, error: toastError } = useToast();

  const [grantStates, setGrantStates] = useState<Record<string, BankGrantState>>({});
  const [accessScope, setAccessScope] = useState<MemberAccessScope>(
    member.accessScope.toLowerCase() === 'alldatabases' ? 'AllDatabases' : 'SelectedDatabases',
  );

  const grants = data?.items ?? [];
  const databaseById = new Map(databases.map((database) => [database.id, database]));
  const databaseIds = Array.from(
    new Set([
      ...databases.map((database) => database.id),
      ...grants.map((grant) => grant.databaseInstanceId),
    ]),
  );

  useEffect(() => {
    if (!data) return;
    const initial: Record<string, BankGrantState> = {};
    const grantMap = new Map(data.items.map((g) => [g.databaseInstanceId, g]));

    for (const dbId of databaseIds) {
      const g = grantMap.get(dbId);
      if (g) {
        initial[dbId] = {
          enabled: true,
          permissions: g.permissions.filter(
            (permission): permission is DatabasePermission =>
              permission !== 'database:view' && SELECTABLE_PERMISSIONS.some((item) => item.id === permission),
          ),
          isExpanded: true,
        };
      } else {
        initial[dbId] = {
          enabled: false,
          permissions: ['data:read', 'backup:view'],
          isExpanded: false,
        };
      }
    }
    setGrantStates(initial);
  }, [data]);

  const toggleDatabaseEnabled = (dbId: string) => {
    setGrantStates((prev) => {
      const current = prev[dbId] ?? { enabled: false, permissions: ['data:read', 'backup:view'], isExpanded: false };
      const nextEnabled = !current.enabled;
      return {
        ...prev,
        [dbId]: {
          ...current,
          enabled: nextEnabled,
          isExpanded: nextEnabled,
        },
      };
    });
  };

  const toggleExpand = (dbId: string) => {
    setGrantStates((prev) => {
      const current = prev[dbId] ?? { enabled: false, permissions: [], isExpanded: false };
      return {
        ...prev,
        [dbId]: { ...current, isExpanded: !current.isExpanded },
      };
    });
  };

  const togglePermission = (dbId: string, permId: DatabasePermission) => {
    setGrantStates((prev) => {
      const current = prev[dbId] ?? { enabled: true, permissions: [], isExpanded: true };
      const exists = current.permissions.includes(permId);
      const nextPerms = exists
        ? current.permissions.filter((p) => p !== permId)
        : [...current.permissions, permId];
      return {
        ...prev,
        [dbId]: {
          ...current,
          enabled: true,
          permissions: nextPerms,
        },
      };
    });
  };

  const applyTemplateToBank = (dbId: string, templateKey: keyof typeof PERMISSION_TEMPLATES) => {
    setGrantStates((prev) => ({
      ...prev,
      [dbId]: {
        enabled: true,
        isExpanded: true,
        permissions: [...PERMISSION_TEMPLATES[templateKey].permissions],
      },
    }));
  };

  const scopeChanged = accessScope === 'SelectedDatabases' && member.accessScope.toLowerCase() === 'alldatabases';

  const save = async () => {
    const nextGrants = [];
    for (const [dbId, state] of Object.entries(grantStates)) {
      if (state.enabled && state.permissions.length > 0) {
        nextGrants.push({
          databaseInstanceId: dbId,
          permissions: Array.from(new Set(['database:view' as DatabasePermission, ...state.permissions])),
        });
      }
    }

    try {
      if (scopeChanged) {
        const role = 'User';
        await updateMember.mutateAsync({
          targetUserId: member.userId,
          role,
          accessScope: 'SelectedDatabases',
        });
      }
      await updateAccess.mutateAsync({
        userId: member.userId,
        databaseAccess: nextGrants,
      });
      success(t("Permissões e acessos do membro atualizados com sucesso!"));
      onClose();
    } catch (err: unknown) {
      toastError(t("Erro ao atualizar acessos"), getApiErrorMessage(err));
    }
  };

  if (isLoading) {
    return <p className="text-sm text-slate-400">{t("Carregando permissões do membro...")}</p>;
  }

  if (isError || !data) {
    return (
      <div className="space-y-3 text-sm text-red-300">
        <p>{t("Não foi possível carregar permissões atuais. Nenhuma alteração foi feita.")}</p>
        <Button variant="secondary" size="sm" onClick={onClose}>
          <X className="mr-2 h-4 w-4" /> {t("Fechar")}</Button>
      </div>
    );
  }

  return (
    <div className="space-y-4 rounded-xl border border-primary-500/30 bg-slate-950/70 p-4">
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div>
          <div className="flex items-center gap-2">
            <Shield className="h-4 w-4 text-primary-400" />
            <h4 className="font-semibold text-slate-100">{t("Permissões Selecionáveis por Banco:")} {member.name}</h4>
          </div>
          <p className="mt-1 text-xs text-slate-400">{t("Marque os bancos que o usuário pode acessar e selecione exatamente as permissões autorizadas para cada um.")}</p>
        </div>
        <Button variant="ghost" size="sm" onClick={onClose} aria-label={t("Fechar editor de acessos")}>
          <X className="h-4 w-4" />
        </Button>
      </div>

      {accessScope === 'AllDatabases' && member.role !== 'owner' && (
        <div className="flex flex-wrap items-center justify-between gap-3 rounded-lg border border-amber-400/20 bg-amber-500/10 p-3">
          <p className="text-xs text-amber-100">{t("Este membro tem escopo global. Reduza para bancos selecionados para aplicar permissões granulares por banco.")}</p>
          <Button variant="secondary" size="sm" onClick={() => setAccessScope('SelectedDatabases')}>{t("Restringir escopo")}</Button>
        </div>
      )}

      {databaseIds.length === 0 ? (
        <p className="text-sm text-slate-400">{t("Nenhum banco disponível para esta empresa.")}</p>
      ) : (
        <div className="max-h-[28rem] space-y-3 overflow-y-auto pr-1">
          {databaseIds.map((databaseId) => {
            const state = grantStates[databaseId] ?? { enabled: false, permissions: [], isExpanded: false };
            const database = databaseById.get(databaseId);
            const isEnabled = state.enabled;
            const isExpanded = state.isExpanded;

            return (
              <div
                key={databaseId}
                className={`rounded-lg border transition-colors ${
                  isEnabled ? 'border-primary-500/40 bg-slate-900/60' : 'border-white/5 bg-slate-950/40 opacity-70'
                }`}
              >
                <div className="flex flex-wrap items-center justify-between gap-3 p-3">
                  <label className="flex items-center gap-3 cursor-pointer">
                    <input
                      type="checkbox"
                      checked={isEnabled}
                      onChange={() => toggleDatabaseEnabled(databaseId)}
                      className="rounded border-white/20 bg-slate-900 text-primary-500 focus:ring-primary-500"
                    />
                    <div>
                      <p className="text-sm font-semibold text-slate-200">
                        {database?.name ?? databaseId}
                      </p>
                      <p className="text-xs text-slate-500">
                        {database?.databaseName ?? t("Banco de dados")} · {isEnabled ? t("{{v0}} permissões ativas", { v0: state.permissions.length }) : t("Sem acesso")}
                      </p>
                    </div>
                  </label>

                  {isEnabled && (
                    <div className="flex items-center gap-2">
                      <div className="hidden sm:flex gap-1 text-xs">
                        <button
                          type="button"
                          onClick={() => applyTemplateToBank(databaseId, 'readOnly')}
                          className="rounded bg-slate-800 px-2 py-0.5 text-slate-300 hover:bg-slate-700"
                        >{t("Leitura")}</button>
                        <button
                          type="button"
                          onClick={() => applyTemplateToBank(databaseId, 'dataEditor')}
                          className="rounded bg-slate-800 px-2 py-0.5 text-slate-300 hover:bg-slate-700"
                        >{t("Escrita")}</button>
                        <button
                          type="button"
                          onClick={() => applyTemplateToBank(databaseId, 'full')}
                          className="rounded bg-primary-600/30 px-2 py-0.5 text-primary-200 hover:bg-primary-600/50"
                        >{t("Todas")}</button>
                      </div>
                      <button
                        type="button"
                        onClick={() => toggleExpand(databaseId)}
                        className="rounded p-1 text-slate-400 hover:text-slate-200"
                        title={isExpanded ? t("Recolher permissões") : t("Expandir permissões")}
                      >
                        {isExpanded ? <ChevronUp className="h-4 w-4" /> : <ChevronDown className="h-4 w-4" />}
                      </button>
                    </div>
                  )}
                </div>

                {isEnabled && isExpanded && (
                  <div className="border-t border-white/5 bg-slate-950/60 p-3">
                    <p className="mb-2 text-xs font-medium text-slate-300">{t("Permissões específicas para este banco:")}</p>
                    <div className="grid gap-2 sm:grid-cols-2 lg:grid-cols-3">
                      {SELECTABLE_PERMISSIONS.map((perm) => {
                        const isChecked = state.permissions.includes(perm.id);
                        return (
                          <label
                            key={perm.id}
                            className={`flex cursor-pointer items-start gap-2 rounded border p-2 text-xs transition-colors ${
                              isChecked
                                ? 'border-primary-500/50 bg-primary-500/10 text-slate-200'
                                : 'border-white/5 bg-slate-900/30 text-slate-400 hover:border-white/10 hover:text-slate-300'
                            }`}
                          >
                            <input
                              type="checkbox"
                              checked={isChecked}
                              onChange={() => togglePermission(databaseId, perm.id)}
                              className="mt-0.5 rounded border-white/20 bg-slate-900 text-primary-500 focus:ring-primary-500"
                            />
                            <div>
                              <p className="font-semibold text-slate-200">{perm.label}</p>
                              <p className="text-[10px] leading-tight text-slate-400">{perm.description}</p>
                            </div>
                          </label>
                        );
                      })}
                    </div>
                  </div>
                )}
              </div>
            );
          })}
        </div>
      )}

      <div className="flex justify-end gap-2 border-t border-white/5 pt-3">
        <Button variant="secondary" size="sm" onClick={onClose}>{t("Cancelar")}</Button>
        <Button
          variant="primary"
          size="sm"
          onClick={save}
          isLoading={updateAccess.isPending || updateMember.isPending}
        >
          <Check className="mr-2 h-4 w-4" /> {t("Salvar Permissões")}</Button>
      </div>
    </div>
  );
}
