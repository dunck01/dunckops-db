import { t } from '../lib/i18n';
import { useState } from 'react';
import { Card, CardContent, CardHeader, CardTitle } from './ui/Card';
import { Button } from './ui/Button';
import { Input } from './ui/Input';
import { useAllDatabases } from '../hooks/useDatabases';
import {
  SELECTABLE_PERMISSIONS,
  PERMISSION_TEMPLATES,
  useMembers,
  useAddMember,
  useRemoveMember,
  useChangeMemberPassword,
  useUpdateMember,
  type Member,
  type MemberAccessScope,
} from '../hooks/useMembers';
import type { DatabasePermission } from '../hooks/useUsers';
import { Users, UserPlus, Trash, Key, Pencil, ShieldCheck, X, Check, Shield, User } from 'lucide-react';
import { useCompany } from '../hooks/useCompany';
import { useMe } from '../hooks/useAuth';
import { usePermissions } from '../hooks/usePermissions';
import { useConfirmDialog } from './ui/ConfirmDialog';
import { useToast } from '../contexts/ToastContext';
import { getApiErrorMessage } from '../lib/apiError';
import { MemberDatabaseAccessEditor } from './MemberDatabaseAccessEditor';

const emptyForm = {
  name: '',
  email: '',
  password: '',
  memberType: 'user' as 'user' | 'admin',
  selectedPermissions: ['data:read', 'backup:view'] as DatabasePermission[],
  databaseIds: [] as string[],
};

export function MembersSettings() {
  const { data: company } = useCompany();
  const { data: me } = useMe();
  const { data: members, isLoading } = useMembers(company?.id);
  const addMember = useAddMember(company?.id);
  const updateMember = useUpdateMember(company?.id);
  const removeMember = useRemoveMember(company?.id);
  const changePassword = useChangeMemberPassword(company?.id);

  const { can } = usePermissions();
  const canManageMembers = can('manage_members');
  const { data: databaseResult, isLoading: databasesLoading, isError: databasesError } = useAllDatabases(canManageMembers);
  const databases = databaseResult?.items ?? [];
  const { confirm, dialog } = useConfirmDialog();
  const { success, error: toastError } = useToast();

  const [form, setForm] = useState(emptyForm);
  const [editingUserId, setEditingUserId] = useState<string | null>(null);
  const [accessEditingUserId, setAccessEditingUserId] = useState<string | null>(null);
  const [editForm, setEditForm] = useState({
    name: '',
    email: '',
    role: 'User' as 'User' | 'Admin' | 'Owner',
    accessScope: 'SelectedDatabases' as MemberAccessScope,
  });

  const togglePermission = (permId: DatabasePermission) => {
    setForm((curr) => {
      const exists = curr.selectedPermissions.includes(permId);
      const next = exists
        ? curr.selectedPermissions.filter((p) => p !== permId)
        : [...curr.selectedPermissions, permId];
      return { ...curr, selectedPermissions: next };
    });
  };

  const applyTemplate = (templateKey: keyof typeof PERMISSION_TEMPLATES) => {
    setForm((curr) => ({
      ...curr,
      selectedPermissions: [...PERMISSION_TEMPLATES[templateKey].permissions],
    }));
  };

  const handleAdd = (event: React.FormEvent) => {
    event.preventDefault();
    if (form.password.length < 6) {
      toastError(t("Senha muito curta"), t("A senha deve ter no mínimo 6 caracteres."));
      return;
    }
    if (databasesLoading || databasesError) {
      toastError(t("Bancos indisponíveis"), t("Aguarde ou recarregue a lista de bancos antes de conceder acessos."));
      return;
    }

    if (form.memberType === 'admin') {
      addMember.mutate(
        {
          name: form.name,
          email: form.email,
          password: form.password,
          role: 'Admin',
          accessScope: 'AllDatabases',
          databaseIds: [],
        },
        {
          onSuccess: () => {
            success(t("Administrador adicionado com sucesso!"));
            setForm(emptyForm);
          },
          onError: (err: unknown) => {
            toastError(t("Erro ao adicionar administrador"), getApiErrorMessage(err));
          },
        },
      );
      return;
    }

    const databaseIds = form.databaseIds;
    if (databaseIds.length === 0) {
      toastError(t("Selecione bancos"), t("Escolha ao menos um banco para este usuário."));
      return;
    }
    if (form.selectedPermissions.length === 0) {
      toastError(t("Selecione permissões"), t("Escolha ao menos uma permissão para este usuário."));
      return;
    }

    const permissions: DatabasePermission[] = Array.from(
      new Set(['database:view' as DatabasePermission, ...form.selectedPermissions]),
    );

    addMember.mutate(
      {
        name: form.name,
        email: form.email,
        password: form.password,
        role: 'User',
        permissions,
        accessScope: 'SelectedDatabases',
        databaseIds,
      },
      {
        onSuccess: () => {
          success(t("Membro adicionado com permissões selecionadas!"));
          setForm(emptyForm);
        },
        onError: (err: unknown) => {
          toastError(t("Erro ao adicionar membro"), getApiErrorMessage(err));
        },
      },
    );
  };

  const startEditing = (member: Member) => {
    setEditingUserId(member.userId);
    setEditForm({
      name: member.name,
      email: member.email,
      role: member.role === 'owner' ? 'Owner' : member.role === 'admin' ? 'Admin' : 'User',
      accessScope: member.accessScope.toLowerCase() === 'alldatabases' ? 'AllDatabases' : 'SelectedDatabases',
    });
  };

  const handleEditSave = (targetUserId: string) => {
    updateMember.mutate(
      { targetUserId, ...editForm },
      {
        onSuccess: () => {
          success(t("Dados do membro atualizados."));
          setEditingUserId(null);
        },
        onError: (err: unknown) => {
          toastError(t("Erro ao atualizar membro"), getApiErrorMessage(err));
        },
      },
    );
  };

  if (isLoading) return <p className="text-sm text-slate-500">{t("Carregando membros...")}</p>;

  return (
    <>
      {dialog}
      <Card>
        <CardHeader>
          <div className="flex items-center gap-2">
            <Users className="h-5 w-5 text-primary-400" />
            <CardTitle>{t("Membros da Equipe")}</CardTitle>
          </div>
        </CardHeader>
        <CardContent className="space-y-6">
          {canManageMembers && (
            <div className="space-y-4 rounded-xl border border-white/5 bg-white/[0.02] p-4">
              <h4 className="flex items-center gap-2 text-sm font-semibold text-slate-200">
                <UserPlus className="h-4 w-4 text-slate-400" /> {t("Adicionar Novo Membro")}</h4>
              <form onSubmit={handleAdd} className="space-y-4">
                <div className="grid gap-4 md:grid-cols-3">
                  <Input
                    label={t("Nome")}
                    placeholder={t("Ex: João Silva")}
                    value={form.name}
                    onChange={(event) => setForm({ ...form, name: event.target.value })}
                    required
                  />
                  <Input
                    label="Email"
                    type="email"
                    placeholder="joao@empresa.com"
                    value={form.email}
                    onChange={(event) => setForm({ ...form, email: event.target.value })}
                    required
                  />
                  <Input
                    label={t("Senha Inicial")}
                    type="password"
                    placeholder={t("Mínimo 6 caracteres")}
                    value={form.password}
                    onChange={(event) => setForm({ ...form, password: event.target.value })}
                    required
                  />
                </div>

                <div>
                  <label className="mb-2 block text-sm font-medium text-slate-300">{t("Tipo de conta")}</label>
                  <div className="grid gap-3 sm:grid-cols-2">
                    <button
                      type="button"
                      onClick={() => setForm({ ...form, memberType: 'user' })}
                      className={`flex items-start gap-3 rounded-lg border p-3 text-left transition-colors ${
                        form.memberType === 'user'
                          ? 'border-primary-500 bg-primary-500/10 text-white'
                          : 'border-white/10 bg-slate-900/60 text-slate-300 hover:border-white/20'
                      }`}
                    >
                      <User className={`mt-0.5 h-5 w-5 ${form.memberType === 'user' ? 'text-primary-400' : 'text-slate-400'}`} />
                      <div>
                        <p className="text-sm font-semibold">{t("User padrão")}</p>
                        <p className="text-xs text-slate-400">{t("Acesso somente aos bancos e às permissões concedidas abaixo.")}</p>
                      </div>
                    </button>
                    <button
                      type="button"
                      onClick={() => setForm({ ...form, memberType: 'admin' })}
                      className={`flex items-start gap-3 rounded-lg border p-3 text-left transition-colors ${
                        form.memberType === 'admin'
                          ? 'border-primary-500 bg-primary-500/10 text-white'
                          : 'border-white/10 bg-slate-900/60 text-slate-300 hover:border-white/20'
                      }`}
                    >
                      <Shield className={`mt-0.5 h-5 w-5 ${form.memberType === 'admin' ? 'text-primary-400' : 'text-slate-400'}`} />
                      <div>
                      <p className="text-sm font-semibold">Admin</p>
                        <p className="text-xs text-slate-400">{t("Acesso total à empresa, configurações e todos os bancos.")}</p>
                      </div>
                    </button>
                  </div>
                </div>

                {form.memberType === 'user' && (
                  <div className="space-y-4 rounded-lg border border-white/10 bg-slate-950/40 p-4">
                    <fieldset className="space-y-2">
                      <legend className="mb-2 text-sm font-medium text-slate-200">{t("Bancos com acesso (")}{form.databaseIds.length} {t("selecionado")}{form.databaseIds.length === 1 ? '' : 's'})
                      </legend>
                      {databasesLoading ? (
                        <p className="text-xs text-slate-500">{t("Carregando bancos da empresa...")}</p>
                      ) : databasesError ? (
                        <p className="text-xs text-red-300">{t("Não foi possível carregar bancos.")}</p>
                      ) : databases.length === 0 ? (
                        <p className="text-xs text-slate-500">{t("Nenhum banco disponível.")}</p>
                      ) : (
                        <div className="grid max-h-40 gap-2 overflow-y-auto rounded-lg border border-white/10 p-3 sm:grid-cols-2">
                          {databases.map((database) => {
                            const selected = form.databaseIds.includes(database.id);
                            return (
                              <label key={database.id} className="flex items-center gap-2 text-sm text-slate-300 hover:text-white cursor-pointer">
                                <input
                                  type="checkbox"
                                  checked={selected}
                                  onChange={(event) =>
                                    setForm({
                                      ...form,
                                      databaseIds: event.target.checked
                                        ? [...form.databaseIds, database.id]
                                        : form.databaseIds.filter((id) => id !== database.id),
                                    })
                                  }
                                  className="rounded border-white/20 bg-slate-900 text-primary-500 focus:ring-primary-500"
                                />
                                <span className="truncate">{database.name}</span>
                              </label>
                            );
                          })}
                        </div>
                      )}
                    </fieldset>

                    <div className="space-y-3">
                      <div className="flex flex-wrap items-center justify-between gap-2">
                        <label className="text-sm font-medium text-slate-200">{t("Permissões Selecionáveis (")}{form.selectedPermissions.length} {t("marcadas)")}</label>
                        <div className="flex flex-wrap gap-1.5 text-xs">
                          <button
                            type="button"
                            onClick={() => applyTemplate('readOnly')}
                            className="rounded bg-slate-800 px-2 py-1 text-slate-300 hover:bg-slate-700 hover:text-white"
                          >{t("Apenas Leitura")}</button>
                          <button
                            type="button"
                            onClick={() => applyTemplate('dataEditor')}
                            className="rounded bg-slate-800 px-2 py-1 text-slate-300 hover:bg-slate-700 hover:text-white"
                          >{t("Editor de Dados")}</button>
                          <button
                            type="button"
                            onClick={() => applyTemplate('devops')}
                            className="rounded bg-slate-800 px-2 py-1 text-slate-300 hover:bg-slate-700 hover:text-white"
                          >{t("Operações & Backup")}</button>
                          <button
                            type="button"
                            onClick={() => applyTemplate('full')}
                            className="rounded bg-primary-600/30 px-2 py-1 text-primary-200 hover:bg-primary-600/50"
                          >{t("Marcar Todas")}</button>
                          <button
                            type="button"
                            onClick={() => setForm({ ...form, selectedPermissions: [] })}
                            className="rounded bg-slate-800 px-2 py-1 text-slate-400 hover:bg-slate-700 hover:text-red-300"
                          >{t("Limpar")}</button>
                        </div>
                      </div>

                      <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-3">
                        {SELECTABLE_PERMISSIONS.map((perm) => {
                          const isChecked = form.selectedPermissions.includes(perm.id);
                          return (
                            <label
                              key={perm.id}
                              className={`flex cursor-pointer items-start gap-2.5 rounded-lg border p-2.5 text-xs transition-colors ${
                                isChecked
                                  ? 'border-primary-500/50 bg-primary-500/10 text-slate-200'
                                  : 'border-white/5 bg-slate-900/40 text-slate-400 hover:border-white/10 hover:text-slate-300'
                              }`}
                            >
                              <input
                                type="checkbox"
                                checked={isChecked}
                                onChange={() => togglePermission(perm.id)}
                                className="mt-0.5 rounded border-white/20 bg-slate-900 text-primary-500 focus:ring-primary-500"
                              />
                              <div>
                                <p className="font-semibold text-slate-200">{perm.label}</p>
                                <p className="mt-0.5 text-[11px] leading-tight text-slate-400">{perm.description}</p>
                              </div>
                            </label>
                          );
                        })}
                      </div>
                    </div>
                  </div>
                )}

                <div>
                  <Button type="submit" isLoading={addMember.isPending}>{t("Adicionar")} {form.memberType === 'admin' ? 'Admin' : 'User'}
                  </Button>
                </div>
              </form>
            </div>
          )}

          <div className="space-y-3">
            {members?.map((member) => {
              const isEditing = editingUserId === member.userId;
              const isEditingAccess = accessEditingUserId === member.userId;
              const canManageTarget = member.userId !== me?.user?.id && (
                me?.member?.role === 'owner' ||
                (member.role !== 'owner' && member.role !== 'admin')
              );

              return (
                <div key={member.id} className="space-y-3 rounded-xl border border-white/5 bg-white/[0.02] p-4">
                  {isEditing ? (
                    <div className="space-y-4">
                      <h4 className="text-sm font-semibold text-primary-200">{t("Dados básicos do membro")}</h4>
                      <div className="grid gap-4 md:grid-cols-2">
                        <Input
                          label={t("Nome")}
                          value={editForm.name}
                          onChange={(event) => setEditForm({ ...editForm, name: event.target.value })}
                          required
                        />
                        <Input
                          label="Email"
                          type="email"
                          value={editForm.email}
                          onChange={(event) => setEditForm({ ...editForm, email: event.target.value })}
                          required
                        />
                      </div>
                      <p className="text-xs text-slate-500">{t("Papel, escopo e grants não mudam nesta edição.")}</p>
                      <div className="flex justify-end gap-2">
                        <Button variant="secondary" size="sm" onClick={() => setEditingUserId(null)}>
                          <X className="mr-2 h-4 w-4" /> {t("Cancelar")}</Button>
                        <Button variant="primary" size="sm" onClick={() => handleEditSave(member.userId)} isLoading={updateMember.isPending}>
                          <Check className="mr-2 h-4 w-4" /> {t("Salvar dados")}</Button>
                      </div>
                    </div>
                  ) : (
                    <div className="flex flex-wrap items-center justify-between gap-3 text-sm">
                      <div>
                        <p className="font-medium text-slate-200">{member.name}</p>
                        <p className="text-xs text-slate-500">
                           {member.email} {t("· Tipo:")} <strong className="text-primary-400">
                             {member.role === 'owner' ? 'Owner' : member.role === 'admin' ? 'Admin' : 'User'}
                          </strong>
                        </p>
                      </div>
                      {canManageMembers && canManageTarget && (
                        <div className="flex flex-wrap gap-2">
                          <Button variant="secondary" size="sm" title={t("Editar dados básicos")} onClick={() => startEditing(member)}>
                            <Pencil className="h-4 w-4" />
                          </Button>
                          {member.role === 'user' && (
                            <Button
                              variant="secondary"
                              size="sm"
                              title={t("Configurar permissões por banco")}
                              onClick={() => setAccessEditingUserId(isEditingAccess ? null : member.userId)}
                            >
                              <ShieldCheck className="h-4 w-4" />
                            </Button>
                          )}
                          <Button
                            variant="secondary"
                            size="sm"
                            title={t("Alterar senha")}
                            onClick={() => {
                              const newPass = window.prompt(t("Digite a nova senha para {{v0}}:", { v0: member.name }));
                              if (!newPass) return;
                              if (newPass.length < 6) {
                                toastError(t("Senha muito curta"), t("A senha deve ter pelo menos 6 caracteres."));
                                return;
                              }
                              changePassword.mutate({ targetUserId: member.userId, newPassword: newPass }, {
                                onSuccess: () => success(t("Senha alterada!"), t("A senha do membro foi alterada com sucesso.")),
                                onError: (err: unknown) => toastError(t("Erro ao alterar senha"), getApiErrorMessage(err)),
                              });
                            }}
                          >
                            <Key className="h-4 w-4" />
                          </Button>
                          <Button
                            variant="danger"
                            size="sm"
                            title={t("Remover membro")}
                            onClick={async () => {
                              const ok = await confirm({
                                title: t("Remover {{v0}}?", { v0: member.name }),
                                description: t("Este membro perderá acesso ao painel e aos bancos vinculados imediatamente."),
                                confirmText: member.email,
                                confirmLabel: t("Remover membro"),
                                variant: 'danger',
                              });
                              if (ok) {
                                removeMember.mutate(member.userId, {
                                  onSuccess: () => success(t("Membro removido!")),
                                  onError: (err: unknown) => toastError(t("Erro ao remover membro"), getApiErrorMessage(err)),
                                });
                              }
                            }}
                          >
                            <Trash className="h-4 w-4" />
                          </Button>
                        </div>
                      )}
                    </div>
                  )}

                  {canManageMembers && canManageTarget && isEditingAccess && (
                    <MemberDatabaseAccessEditor
                      key={member.userId}
                      member={member}
                      databases={databases}
                      companyId={company?.id}
                      onClose={() => setAccessEditingUserId(null)}
                    />
                  )}
                </div>
              );
            })}
            {(!members || members.length === 0) && (
              <p className="text-xs text-slate-500">{t("Nenhum membro encontrado.")}</p>
            )}
          </div>
        </CardContent>
      </Card>
    </>
  );
}
