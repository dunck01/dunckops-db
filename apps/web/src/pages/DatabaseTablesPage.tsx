import { t } from '../lib/i18n';
import { Link, useParams } from "react-router-dom";
import { AlertTriangle } from "lucide-react";
import { SqlClientPage } from "./SqlClientPage";
import { useDatabase } from "../hooks/useDatabases";
import { useMe } from "../hooks/useAuth";
import { useDatabaseAccess } from "../hooks/useUsers";
import { Button } from "../components/ui/Button";

export function DatabaseTablesPage() {
  const { id } = useParams<{ id: string }>();
  const { data, isLoading } = useDatabase(id);
  const { data: me, isLoading: isMeLoading } = useMe();
  const { data: databaseAccess, isLoading: isAccessLoading } = useDatabaseAccess(
    me?.user?.id,
  );
  const canReadData =
    me?.member?.role === "owner" ||
    me?.member?.role === "admin" ||
    databaseAccess?.items.some(
      (grant) =>
        grant.databaseInstanceId === id &&
        grant.permissions.includes("data:read"),
    ) === true;

  const db = data?.database;
  const capabilities = db?.capabilities;
  const supportsSqlClient = capabilities?.supportsSqlClient ?? true;
  const supportsSchemaBrowser = capabilities?.supportsSchemaBrowser ?? true;
  const supportsTables = supportsSqlClient || supportsSchemaBrowser;

  if (isLoading || isMeLoading || (me?.user?.id && isAccessLoading)) {
    return (
      <div className="flex h-[calc(100vh-8rem)] items-center justify-center text-sm text-slate-500">{t("Verificando acesso aos dados...")}</div>
    );
  }

  if (!canReadData) {
    return (
      <div className="mx-auto flex max-w-2xl flex-col items-center justify-center gap-4 rounded-2xl border border-red-400/30 bg-red-500/10 p-8 text-center text-red-100">
        <AlertTriangle className="h-8 w-8 text-red-300" />
        <div>
          <h1 className="text-lg font-semibold">{t("Acesso negado")}</h1>
          <p className="mt-2 text-sm text-red-100/80">{t("Seu usuário não possui grant")} <code>data:read</code> {t("para este banco.")}</p>
        </div>
        <Link to={`/databases/${id}`}>
          <Button variant="secondary">{t("Voltar para o banco")}</Button>
        </Link>
      </div>
    );
  }

  if (!supportsTables) {
    return (
      <div className="mx-auto flex max-w-2xl flex-col items-center justify-center gap-4 rounded-2xl border border-amber-400/30 bg-amber-500/10 p-8 text-center text-amber-100">
        <AlertTriangle className="h-8 w-8 text-amber-300" />
        <div>
          <h1 className="text-lg font-semibold">{db?.engine === "mongodb" ? t("Coleções indisponíveis") : t("Tabelas indisponíveis")}</h1>
          <p className="mt-2 text-sm text-amber-100/80">{db?.engine === "mongodb" ? t("Esta engine não expõe navegador de coleções nem execução de consultas pela capability atual.") : t("Esta engine não expõe schema browser nem execução SQL pela capability atual.")}</p>
        </div>
        <Link to={`/databases/${id}`}>
          <Button variant="secondary">{t("Voltar para o banco")}</Button>
        </Link>
      </div>
    );
  }

  return (
    <SqlClientPage
      fullscreen
      backTo={`/databases/${id}`}
      databaseName={db?.name}
      supportsSqlClient={supportsSqlClient}
      supportsSchemaBrowser={supportsSchemaBrowser}
      engine={db?.engine}
    />
  );
}
