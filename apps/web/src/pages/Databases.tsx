import { t } from '../lib/i18n';
import { DatabaseConnectionDiagnostic } from "../components/DatabaseConnectionDiagnostic";
import { RemotePostgresCatalog } from '../components/RemotePostgresCatalog';
import { useRemotePostgresCatalog } from '../hooks/useRemotePostgres';
import { useDeferredValue, useEffect, useState } from "react";
import { useParams, Link, useNavigate } from "react-router-dom";

import {
  useDatabases,
  useCreateDatabase,
  useDeleteDatabase,
  usePostgresRuntimeVersions,
  usePreflightPostgresImport,
  useProvisioningCapabilities,
  useScanVpsContainers,
  useDatabaseConnectionDiagnostic,
} from "../hooks/useDatabases";
import { useStorageConfigs } from "../hooks/useStorage";
import { useServers } from "../hooks/useServers";
import {
  Card,
  CardContent,
  CardHeader,
  CardTitle,
} from "../components/ui/Card";
import { Button } from "../components/ui/Button";
import { Input } from "../components/ui/Input";
import { Select } from "../components/ui/Select";
import { StatusBadge } from "../components/ui/StatusBadge";
import { Pagination } from "../components/ui/Pagination";
import { useConfirmDialog } from "../components/ui/ConfirmDialog";
import { EmptyState } from "../components/ui/EmptyState";
import { FormAlert } from "../components/ui/FormAlert";
import { useToast } from "../contexts/ToastContext";
import { useMe } from "../hooks/useAuth";
import { getApiErrorMessage } from "../lib/apiError";
import { getEngineLogTerm, getDatabaseEndpoint, formatEngineVersion } from "../lib/utils";
import {
  ArrowLeft,
  Plus,
  Trash2,
  Database,
  GitBranch,
  RefreshCw,
  ShieldCheck,
  Search,
  ServerCog,
  Cloud,
} from "lucide-react";

function getEngineBadge(engine?: string) {
  const norm = (engine || "postgresql").toLowerCase();
  switch (norm) {
    case "mysql":
      return { label: "MySQL", className: "bg-amber-500/10 text-amber-400 border-amber-500/30" };
    case "mariadb":
      return { label: "MariaDB", className: "bg-teal-500/10 text-teal-400 border-teal-500/30" };
    case "mongodb":
      return { label: "MongoDB", className: "bg-emerald-500/10 text-emerald-400 border-emerald-500/30" };
    case "cassandra":
      return { label: "Cassandra", className: "bg-violet-500/10 text-violet-300 border-violet-500/30" };
    default:
      return { label: "PostgreSQL", className: "bg-sky-500/10 text-sky-400 border-sky-500/30" };
  }
}

export function Databases() {
  const { id } = useParams<{ id: string }>();
  const navigate = useNavigate();
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(10);
  const [search, setSearch] = useState("");
  const deferredSearch = useDeferredValue(search);
  const [showForm, setShowForm] = useState(false);
  const [showPreflight, setShowPreflight] = useState(false);
  const [creationMode, setCreationMode] = useState<"empty" | "copy" | "import" | "external">(
    "empty",
  );
  const [externalTestStatus, setExternalTestStatus] = useState<{ ok: boolean; message: string } | null>(null);
  const externalDiagnostic = useDatabaseConnectionDiagnostic();
  const [selectedContainerId, setSelectedContainerId] = useState("");
  const [nativeProtectionIoAccepted, setNativeProtectionIoAccepted] = useState(false);
  const [encryptBackups, setEncryptBackups] = useState(false);
  const { data: databasesData, isLoading } = useDatabases(
    id!,
    page,
    pageSize,
    deferredSearch,
  );
  const { data: storages } = useStorageConfigs(id);
  const { data: me } = useMe();
  const createDb = useCreateDatabase();
  const preflightPostgresImport = usePreflightPostgresImport();
  const deleteDb = useDeleteDatabase();
  const scanContainers = useScanVpsContainers();
  const remoteCatalog = useRemotePostgresCatalog(id);
  const provisioningCapabilities = useProvisioningCapabilities(showForm);
  const servers = useServers(1, 100, showForm);
  const remoteServers = (servers.data?.items ?? []).filter(server => server.agentState === 'active');

  const { confirm, dialog: confirmDialog, checkboxRef, checkbox2Ref, checkbox3Ref } = useConfirmDialog();
  const { success, error: toastError } = useToast();

  const [form, setForm] = useState({
    name: "",
    engine: "postgresql",
    connectionString: "",
    storageConfigId: "",
    provider: "docker",
    serverId: "",
    isProvision: true,
    postgresVersion: "",
    dbUsername: "",
    dbPassword: "",
  });
  const [copyTargetPostgresVersion, setCopyTargetPostgresVersion] = useState("");
  const postgresRuntimeVersions = usePostgresRuntimeVersions(
    showForm && form.engine === 'postgresql' && (creationMode === 'empty' || creationMode === 'copy') && form.isProvision,
  );

  const scannedDockerContainers =
    scanContainers.data?.filter((item) => item.isDocker) ?? [];
  const latestPostgresMajor = postgresRuntimeVersions.data?.find(
    (version) => version.isLatest,
  )?.major;
  const selectedContainer = scannedDockerContainers.find(
    (item) => item.containerId === selectedContainerId,
  );
  const capability = provisioningCapabilities.isError ? undefined : provisioningCapabilities.data?.[form.engine];
  const engineLabel = ({ postgresql: "PostgreSQL", mysql: "MySQL", mariadb: "MariaDB", mongodb: "MongoDB", cassandra: "Apache Cassandra" } as Record<string, string>)[form.engine] ?? form.engine;
  const emptyAvailable = form.engine === "postgresql" || (capability?.emptyProvisioning === true && !!capability.versions?.length);
  const copyAvailable = form.engine === "postgresql" || capability?.logicalCopy === true;
  const modeAvailable = creationMode === "import" || creationMode === "external" || (creationMode === "empty" ? emptyAvailable : copyAvailable);
  const targetVersionAvailable = creationMode !== "empty" || form.engine === "postgresql" ||
    capability?.versions?.includes(form.postgresVersion) === true;
  const nativeProtectionRequired = creationMode !== "import" && creationMode !== "external" && (form.engine === "mysql" || form.engine === "mariadb" || form.engine === "mongodb" || form.engine === "cassandra");
  const nativeProtectionValid = !nativeProtectionRequired || nativeProtectionIoAccepted;

  useEffect(() => {
    if (form.engine === "postgresql" || !capability?.versions?.length) return;
    if (!capability.versions.includes(form.postgresVersion)) {
      setForm(current => ({ ...current, postgresVersion: capability.versions![0] }));
    }
  }, [form.engine, form.postgresVersion, capability]);

  useEffect(() => {
    if (
      creationMode !== "empty" ||
      form.postgresVersion ||
      form.engine !== "postgresql" ||
      !latestPostgresMajor
    ) {
      return;
    }

    setForm((current) => ({ ...current, postgresVersion: String(latestPostgresMajor) }));
  }, [creationMode, form.engine, form.postgresVersion, latestPostgresMajor]);

  const resetForm = () => {
    setNativeProtectionIoAccepted(false);
    setEncryptBackups(false);
    setCopyTargetPostgresVersion("");
    setExternalTestStatus(null);
    scanContainers.reset();
    setCreationMode("empty");
    setSelectedContainerId("");
    setForm({
      name: "",
      engine: "postgresql",
      connectionString: "",
      storageConfigId: "",
      provider: "docker",
      serverId: "",
      isProvision: true,
      postgresVersion: latestPostgresMajor ? String(latestPostgresMajor) : "17",
      dbUsername: "",
      dbPassword: "",
    });
  };

  const changeCreationMode = (mode: "empty" | "copy" | "external") => {
    if (mode !== "external" && (mode === "empty" ? !emptyAvailable : !copyAvailable)) return;
    if (mode === creationMode || createDb.isPending || scanContainers.isPending) return;
    setCreationMode(mode);
    setSelectedContainerId("");
    setExternalTestStatus(null);
    setForm((current) => ({
      ...current,
      engine: mode === "external" && current.engine === "cassandra" ? "postgresql" : current.engine,
      connectionString: "",
      provider: mode === "external" ? "external" : "docker",
      isProvision: mode !== "external",
      ...(creationMode === "import"
        ? {
            name: "",
            dbUsername: "",
            dbPassword: "",
          }
        : {}),
    }));
  };

  const handleTestExternalConnection = async () => {
    const raw = form.connectionString.trim();
    if (!raw) {
      toastError(t("Conexão obrigatória"), t("Informe uma URL de conexão válida para continuar."));
      return;
    }
    setExternalTestStatus(null);
    const engine = (["postgresql", "mysql", "mariadb", "mongodb"].includes(form.engine) ? form.engine : "postgresql") as "postgresql" | "mysql" | "mariadb" | "mongodb";
    const defaultPort = engine === "mysql" || engine === "mariadb" ? 3306 : engine === "mongodb" ? 27017 : 5432;
    let host: string;
    let port: number;
    let databaseName: string;
    let username: string;
    let password: string;
    let authenticationSource = "admin";
    try {
      if (raw.includes("://")) {
        const parsed = new URL(raw);
        host = parsed.hostname;
        port = parsed.port ? Number(parsed.port) : defaultPort;
        databaseName = decodeURIComponent(parsed.pathname.replace(/^\//, ""));
        username = decodeURIComponent(parsed.username || "");
        password = decodeURIComponent(parsed.password || "");
        authenticationSource = parsed.searchParams.get("authSource") || "admin";
      } else {
        const pairs = Object.fromEntries(
          raw.split(";").map(p => p.trim()).filter(Boolean).map(p => {
            const i = p.indexOf("=");
            return i > 0 ? [p.slice(0, i).trim().toLowerCase(), p.slice(i + 1).trim()] : ["", ""];
          }).filter(([k]) => !!k)
        );
        host = pairs.host || pairs.server || "";
        port = pairs.port ? Number(pairs.port) : defaultPort;
        databaseName = pairs.database || pairs["initial catalog"] || "";
        username = pairs.username || pairs["user id"] || pairs.userid || pairs.user || pairs.uid || "";
        password = pairs.password || pairs.pwd || "";
      }
    } catch {
      setExternalTestStatus({ ok: false, message: t("Formato de connection string inválido para teste.") });
      return;
    }
    if (!host || !username) {
      setExternalTestStatus({ ok: false, message: t("Informe host e usuário na URL de conexão para testar.") });
      return;
    }
    const tlsMode: "verify-full" | "required" | "disabled" =
      /sslmode=verify-full|tls=true/i.test(raw) ? "verify-full"
      : /sslmode=require/i.test(raw) ? "required"
      : "disabled";
    try {
      const controller = new AbortController();
      await externalDiagnostic.run(
        {
          engine,
          host,
          port: Number.isFinite(port) && port > 0 ? port : defaultPort,
          databaseName: databaseName || (engine === "mongodb" ? "admin" : "postgres"),
          username,
          password,
          authenticationSource: engine === "mongodb" ? authenticationSource : undefined,
          tlsMode,
        },
        controller.signal,
        (res) => {
          if (res.success) {
            setExternalTestStatus({
              ok: true,
              message: res.message || t("Conexão verificada com sucesso."),
            });
          } else {
            setExternalTestStatus({
              ok: false,
              message: res.message || t("Não foi possível conectar ao banco externo."),
            });
          }
        },
      );
    } catch (err) {
      setExternalTestStatus({
        ok: false,
        message: getApiErrorMessage(err, t("Não foi possível testar a conexão externa.")),
      });
    }
  };

  const applyImportedContainer = (
    containerId: string,
    containers = scannedDockerContainers,
  ) => {
    const container = containers.find(
      (item) => item.containerId === containerId,
    );

    setSelectedContainerId(containerId);
    if (!container) return;

    const detectedEngine = container.engine || container.config?.engine ||
      (container.containerImage.includes("mongo") ? "mongodb" :
       container.containerImage.includes("mariadb") ? "mariadb" :
       container.containerImage.includes("mysql") ? "mysql" :
       "postgresql");

    setForm((current) => ({
      ...current,
      name: container.containerName,
      engine: detectedEngine,
      connectionString: container.config?.connectionString || "",
      dbUsername: container.config?.username || "",
      dbPassword: container.config?.password || "",
      isProvision: false,
    }));
  };

  const loadAvailableContainers = () => {
    if (createDb.isPending || scanContainers.isPending) return;
    scanContainers.mutate(undefined, {
      onSuccess: (items) => {
        const firstDockerContainer = items.find((item) => item.isDocker);
        if (!firstDockerContainer) {
          toastError(
            t("Nenhum container elegível encontrado"),
            t("A busca já excluiu os containers do próprio DunckOps e não encontrou outros bancos Docker disponíveis."),
          );
          return;
        }

        setCreationMode("import");
        setShowForm(true);
        applyImportedContainer(firstDockerContainer.containerId, items);
      },
      onError: (error) =>
        toastError(
          t("Erro ao buscar containers"),
          getApiErrorMessage(
            error,
            t("Verifique o Docker Agent e tente novamente."),
          ),
        ),
    });
  };

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (createDb.isPending || scanContainers.isPending || preflightPostgresImport.isPending) return;
    if (!modeAvailable || !targetVersionAvailable) {
      toastError(t("Modo indisponível"), t("O agente não confirmou suporte a este modo e versão. Vincular um container existente continua disponível."));
      return;
    }
    if (creationMode !== "empty" && !form.connectionString.trim()) {
      toastError(t("Conexão obrigatória"), t("Informe uma URL de conexão válida para continuar."));
      return;
    }
    if (creationMode === "empty" && form.engine === "postgresql" && (
      postgresRuntimeVersions.isLoading || postgresRuntimeVersions.isError ||
      !postgresRuntimeVersions.data?.some((version) => String(version.major) === form.postgresVersion)
    )) return;

    const targetStorageConfigId = form.storageConfigId || undefined;
    let effectivePostgresVersion = creationMode === "empty" ? form.postgresVersion : undefined;

    if (creationMode === "copy" && form.engine === "postgresql") {
      try {
        const preflight = await preflightPostgresImport.runAsync(form.connectionString.trim());
        const recommendedMajor = preflight.recommendedTargetMajor >= 10
          ? preflight.recommendedTargetMajor
          : (latestPostgresMajor ?? 17);

        if (preflight.requiresVersionUpgrade || preflight.serverMajor < 10) {
          const chosenMajor = copyTargetPostgresVersion && Number(copyTargetPostgresVersion) >= 10
            ? Number(copyTargetPostgresVersion)
            : recommendedMajor;
          const ok = await confirm({
            title: t("Sua versão do banco não possui tecnologia de restore no tempo"),
            description: t(
              "Sua versão do banco (PostgreSQL {{v0}}) não possui tecnologia de restore no tempo (PITR). Podemos cloná-lo em uma versão estável mais atual (PostgreSQL {{v1}}) para aplicar as proteções de backup e PITR automaticamente?",
              { v0: preflight.serverVersion || String(preflight.serverMajor), v1: chosenMajor },
            ),
            confirmLabel: t("Sim, clonar no PostgreSQL {{v0}}", { v0: chosenMajor }),
            variant: "warning",
          });
          if (!ok) return;
          effectivePostgresVersion = String(chosenMajor);
        } else if (copyTargetPostgresVersion) {
          const chosenMajor = Number(copyTargetPostgresVersion);
          if (chosenMajor < preflight.serverMajor) {
            toastError(
              t("Downgrade não suportado"),
              t(
                "A versão de destino (PostgreSQL {{v0}}) não pode ser anterior à versão da origem (PostgreSQL {{v1}}).",
                { v0: chosenMajor, v1: preflight.serverMajor },
              ),
            );
            return;
          }
          if (chosenMajor > preflight.serverMajor) {
            const ok = await confirm({
              title: t("Confirmar clonagem em versão mais atual?"),
              description: t(
                "A origem está no PostgreSQL {{v0}}. Podemos cloná-la na versão mais atual selecionada (PostgreSQL {{v1}}) e aplicar as proteções de backup e restore no tempo (PITR) automaticamente?",
                { v0: preflight.serverVersion || String(preflight.serverMajor), v1: chosenMajor },
              ),
              confirmLabel: t("Sim, clonar no PostgreSQL {{v0}}", { v0: chosenMajor }),
              variant: "warning",
            });
            if (!ok) return;
          }
          effectivePostgresVersion = String(chosenMajor);
        } else {
          effectivePostgresVersion = String(preflight.serverMajor);
        }
      } catch (error) {
        toastError(
          t("Erro ao validar banco de origem"),
          getApiErrorMessage(error, t("Não foi possível validar a versão da origem PostgreSQL.")),
        );
        return;
      }
    }

    const payload = {
      projectId: id!,
      name: form.name,
      engine: form.engine,
      connectionString: creationMode === "empty" ? "" : form.connectionString.trim(),
      storageConfigId: targetStorageConfigId,
      provider: creationMode === "external" ? "external" : "docker",
      // A remote server applies only to an empty native database (the dedicated agent creates it).
      serverId: creationMode === "empty" && form.engine !== "postgresql" ? form.serverId || undefined : undefined,
      isProvision: creationMode !== "import" && creationMode !== "external",
      postgresVersion: effectivePostgresVersion,
      dbUsername: creationMode === "external" ? "" : form.dbUsername,
      dbPassword: creationMode === "external" ? "" : form.dbPassword,
      ...(nativeProtectionRequired ? { nativeProtectionIoAccepted } : {}),
      ...(creationMode !== "external" && form.engine === "postgresql" && encryptBackups ? { enableBackupEncryption: true } : {}),
    };

    createDb.mutate(payload, {
      onSuccess: (data) => {
        setShowForm(false);
        resetForm();

        if (creationMode === "external") {
          success(
            t("Banco externo cadastrado"),
            t("Backup lógico criptografado habilitado. Acesse o banco para disparar o primeiro backup ou ajustar a agenda."),
          );
          if ("id" in data && data.id) {
            navigate(`/databases/${data.id}`);
          }
          return;
        }

        if (nativeProtectionRequired) {
          if ("protectionJobId" in data && data.protectionJobId) {
            success(t("Destino criado; proteção ainda não verificada"), t("A criação não significa banco protegido. Acompanhe a captura, a verificação e a coleta no job. Não trate como pronto para produção."));
            navigate(`/jobs/${data.protectionJobId}`, { state: { from: `/projects/${id}/databases` } });
          } else {
            toastError(t("Destino criado; proteção ainda não verificada"), t("A proteção inicial não foi agendada. O destino foi preservado e não está protegido. Não repita a criação sem inspecionar o banco."));
          }
          return;
        }

        if ("jobId" in data) {
          success(t("Inicialização SQL enfileirada"), t("Acompanhe criação, FULL inicial e captura assinada no job. Coleta de logs requer consentimento separado e entitlement PITR."));
          navigate(`/jobs/${data.jobId}`, { state: { from: `/projects/${id}/databases` } });
          return;
        }

        if ("restoreJobId" in data && data.restoreJobId && form.engine === "postgresql") {
          success(
            creationMode === "copy" ? t("Cópia iniciada") : t("Criação de banco vazio iniciada"),
            creationMode === "copy"
              ? t("Acompanhe no job a detecção da versão na origem, a criação do novo container e a cópia lógica dos dados.")
              : t("Acompanhe preparo da imagem e criação do banco vazio na fila de jobs."),
          );
          navigate(`/jobs/${data.restoreJobId}`, {
            state: { from: `/projects/${id}/databases` },
          });
          return;
        }

        success(
          creationMode === "empty" ? t("Banco vazio criado")
            : creationMode === "copy" ? ("copyCompleted" in data && data.copyCompleted === true ? t("Banco copiado") : t("Destino registrado; cópia não confirmada")) : t("Container vinculado"),
          creationMode === "empty"
            ? t("Um novo container vazio foi criado na VPS.")
            : creationMode === "copy"
              ? ("copyCompleted" in data && data.copyCompleted === true
                ? t("Os dados foram copiados para um novo container, sem modificar a origem.")
                : t("A resposta não comprova transferência de dados. Verifique o destino antes de utilizá-lo."))
              : t("O container existente foi vinculado ao painel, sem criar uma duplicata."),
        );
      },
      onError: (error) =>
        toastError(
          creationMode === "copy" ? t("Erro ao copiar banco")
            : creationMode === "import" ? t("Erro ao vincular container")
            : creationMode === "external" ? t("Erro ao cadastrar banco externo") : t("Erro ao criar banco vazio"),
          getApiErrorMessage(
            error,
            creationMode === "external"
              ? t("Verifique a URL de conexão e tente novamente.")
              : t("Verifique o Docker Agent e tente novamente."),
          ),
        ),
    });
  };

  const isRestrictedViewer =
    me?.member?.role === "user" ||
    me?.member?.accessScope === "selected_databases";
  const hasSearch = !!deferredSearch.trim();

  return (
    <div className="mx-auto max-w-7xl space-y-6">
      {confirmDialog}
      <div className="flex flex-col gap-4 sm:flex-row sm:items-end sm:justify-between">
        <div className="flex items-center gap-4">
          <Link to={`/projects/${id}`}>
            <Button variant="ghost" className="px-2">
              <ArrowLeft className="h-4 w-4" />
            </Button>
          </Link>
          <div>
            <p className="text-xs font-semibold uppercase tracking-[0.24em] text-primary-400">{t("Database fleet")}</p>
            <h2 className="mt-1 text-3xl font-bold text-gradient-tech">{t("Bancos de Dados")}</h2>
            <p className="mt-1 text-sm text-slate-500">{t("Crie um banco vazio, copie dados por URL, vincule um container ou cadastre um banco externo / nuvem.")}</p>
          </div>
        </div>
        <div className="flex gap-2">
          <div className="flex flex-wrap items-center gap-3">
            <Input
              placeholder={t("Buscar bancos...")}
              value={search}
              onChange={(e) => {
                setSearch(e.target.value);
                setPage(1);
              }}
              className="w-64"
            />
            <Button
              disabled={createDb.isPending || scanContainers.isPending}
              onClick={() => {
                if (showForm) {
                  resetForm();
                } else {
                  setForm((current) => ({
                    ...current,
                    postgresVersion: current.postgresVersion || (latestPostgresMajor ? String(latestPostgresMajor) : "17"),
                  }));
                }
                setShowForm(!showForm);
              }}
            >
              <Plus className="mr-2 h-4 w-4" />{t("Novo banco")}</Button>
            <Button
              variant="secondary"
              onClick={loadAvailableContainers}
              disabled={createDb.isPending}
              isLoading={scanContainers.isPending}
            >
              <RefreshCw className="mr-2 h-4 w-4" />{t("Buscar Containers")}</Button>
          </div>
        </div>
      </div>

      {showForm && (
        <Card>
          <CardHeader>
            <CardTitle>
              {creationMode === "empty" ? t("Criar banco vazio")
                : creationMode === "copy" ? t("Copiar banco existente")
                : creationMode === "external" ? t("Cadastrar banco externo / nuvem") : t("Vincular container")}
            </CardTitle>
          </CardHeader>
          <CardContent>
            <div className="mb-4 space-y-3">
              <Button type="button" variant="secondary" onClick={() => setShowPreflight(!showPreflight)}>{t("Diagnosticar banco")}</Button>
              {showPreflight && <DatabaseConnectionDiagnostic key={form.engine} initialEngine={form.engine} onClose={() => setShowPreflight(false)} />}
            </div>
            <form onSubmit={handleSubmit} className="space-y-4">
              <fieldset disabled={createDb.isPending || scanContainers.isPending || preflightPostgresImport.isPending} className="min-w-0 space-y-4">
              <p className="text-xs text-slate-500">{t("Campos com")} <span className="font-semibold text-red-400">*</span>{" "}{t("são obrigatórios.")}</p>
              {createDb.isError && (
                <FormAlert
                  variant="error"
                  title={t("Não foi possível concluir a ação")}
                  className="mb-2"
                >
                  {getApiErrorMessage(
                    createDb.error,
                    t("Verifique os dados e tente novamente."),
                  )}
                </FormAlert>
              )}

              <div role="group" aria-label={t("Como adicionar o banco")} className="grid gap-3 md:grid-cols-4">
                {([
                  { mode: "empty", title: t("Criar banco vazio"), description: t("Novo container, sem dados de origem."), icon: Plus },
                  { mode: "copy", title: t("Copiar banco existente"), description: t("Cópia lógica por URL para um novo container."), icon: Database },
                  { mode: "external", title: t("Banco externo / nuvem"), description: t("RDS, Cloud SQL, Atlas ou servidor externo (backup lógico)."), icon: Cloud },
                  { mode: "import", title: t("Vincular container"), description: t("Usa o container atual, sem duplicar dados."), icon: ServerCog },
                ] as const).map(({ mode, title, description, icon: Icon }) => (
                  <Button
                    key={mode}
                    type="button"
                    variant="secondary"
                    aria-pressed={creationMode === mode}
                    disabled={mode === "empty" ? !emptyAvailable : mode === "copy" ? !copyAvailable : false}
                    className={`h-full items-start justify-start gap-3 p-4 text-left whitespace-normal ${creationMode === mode ? "border-primary-500/60 bg-primary-500/10" : ""}`}
                    onClick={() => {
                      if (mode === creationMode) return;
                      if (mode === "import") loadAvailableContainers();
                      else changeCreationMode(mode);
                    }}
                  >
                    <Icon aria-hidden="true" className="mt-0.5 h-4 w-4 shrink-0 text-primary-400" />
                    <span className="min-w-0">
                      <span className="block font-semibold">{title}</span>
                      <span className="mt-1 block text-xs font-normal leading-relaxed text-slate-400">{description}</span>
                    </span>
                  </Button>
                ))}
              </div>

              {creationMode !== "import" && !modeAvailable && (
                capability?.reason === "multi_engine_disabled" ? (
                  <FormAlert variant="error" title={t("{{engine}} desativado nesta instalação", { engine: engineLabel })}>
                    {t("Operações com MySQL, MariaDB e MongoDB estão desligadas neste servidor. O administrador precisa definir MULTI_ENGINE_OPERATIONS_ENABLED=true no arquivo .env da instalação e reiniciar a plataforma.")}
                    <p className="mt-2">{t("Vincular um container existente continua disponível.")}</p>
                  </FormAlert>
                ) : capability?.imagePullAllowed === false && (capability.missingImages?.length ?? 0) > 0 ? (
                  <FormAlert variant="error" title={t("Imagens do {{engine}} ausentes neste servidor", { engine: engineLabel })}>
                    {t("Esta instalação não baixa imagens da internet (modo offline). Para usar o {{engine}}, carregue no Docker do servidor as imagens abaixo e recarregue esta página:", { engine: engineLabel })}
                    <ul className="mt-2 list-disc pl-5 font-mono text-xs">{capability.missingImages!.map(image => <li key={image}>{image}</li>)}</ul>
                    <p className="mt-2">{t("Vincular um container existente continua disponível.")}</p>
                  </FormAlert>
                ) : (
                  <FormAlert variant="error" title={t("Modo indisponível")}>
                    {t("O agente não confirmou suporte a este modo. Nenhum destino será criado. Vincular um container existente continua disponível.")}
                    {capability?.reason && <p className="mt-2">{t(capability.reason)}</p>}
                  </FormAlert>
                )
              )}
              {creationMode === "copy" && !copyAvailable && (
                <p className="text-xs text-slate-400">{t("Cópia lógica indisponível nesta engine: o agente não confirmou suporte. Criar vazio não transfere dados da origem.")}</p>
              )}
              {creationMode === "copy" && copyAvailable && (form.engine === "mysql" || form.engine === "mariadb") && (
                <p className="text-xs text-slate-400">{t("Cópia restrita a um database com tabelas base InnoDB. Views, rotinas, triggers e eventos não são suportados; ferramentas nativas da família/versão precisam estar instaladas pelo operador.")}</p>
              )}
              {creationMode === "copy" && copyAvailable && form.engine === "mongodb" && (
                <p className="text-xs text-slate-400">{t("Cópia lógica direta via mongodump e mongorestore em container efêmero. O banco de origem não é modificado.")}</p>
              )}

              {creationMode !== "import" && (
                <div className="space-y-1.5">
                  <label className="block text-xs font-semibold uppercase tracking-wider text-slate-400">
                    {t("Engine do banco de dados")} <span className="text-red-400">*</span>
                  </label>
                  <div className="grid grid-cols-2 gap-2 sm:grid-cols-6">
                    {[
                      { id: "postgresql", label: "PostgreSQL" },
                      { id: "mysql", label: "MySQL" },
                      { id: "mariadb", label: "MariaDB" },
                      { id: "mongodb", label: "MongoDB" },
                      ...(creationMode === "external" ? [] : [{ id: "cassandra", label: "Cassandra" }]),
                     ].map(({ id: engId, label }) => (
                      <Button
                        key={engId}
                        type="button"
                        variant="secondary"
                        aria-pressed={form.engine === engId}
                        className={`h-11 justify-center text-xs font-semibold ${
                          form.engine === engId
                            ? "border-primary-500/80 bg-primary-500/20 text-primary-200 ring-1 ring-primary-500/30"
                            : "text-slate-400 hover:text-slate-200"
                        }`}
                        onClick={() => {
                          setForm((current) => ({
                            ...current,
                            engine: engId,
                            postgresVersion: engId === "postgresql" ? String(latestPostgresMajor || "17") : provisioningCapabilities.data?.[engId]?.versions?.[0] || "",
                            dbUsername: "",
                            connectionString: "",
                          }));
                        }}
                      >
                        {label}
                      </Button>
                    ))}
                  </div>
                </div>
              )}

              {creationMode === "import" && (
                <>
                  <Select
                    label={t("Container Docker detectado")}
                    aria-label={t("Container Docker detectado")}
                    value={selectedContainerId}
                    onChange={(e) => applyImportedContainer(e.target.value)}
                    options={[
                      { value: "", label: t("Selecione um container") },
                      ...scannedDockerContainers.map((container) => ({
                        value: container.containerId,
                        label: `${container.containerName} (${container.containerImage})`,
                      })),
                    ]}
                    required
                  />
                  <div className="rounded-xl border border-primary-500/10 bg-primary-500/5 p-3 text-xs leading-relaxed text-primary-300">{t("Essa busca já oculta containers do próprio DunckOps. O nome precisa permanecer igual ao nome real do container para que backup e PITR funcionem corretamente.")}</div>
                </>
              )}

              <Input
                label={creationMode === "import" ? t("Nome do container") : t("Nome do novo banco")}
                aria-label={creationMode === "import" ? t("Nome do container") : t("Nome do novo banco")}
                placeholder={t("Ex: Produção Principal")}
                value={form.name}
                onChange={(e) => setForm({ ...form, name: e.target.value })}
                readOnly={creationMode === "import"}
                required
              />

              {creationMode === "empty" && form.engine !== "postgresql" && remoteServers.length > 0 && (
                <>
                  <Select
                    label={t("Onde criar o banco")}
                    aria-label={t("Onde criar o banco")}
                    value={form.serverId}
                    onChange={(e) => setForm({ ...form, serverId: e.target.value })}
                    options={[
                      { value: "", label: t("Neste servidor (agente local)") },
                      ...remoteServers.map((server) => ({ value: server.id, label: `${server.name} (${server.host})` })),
                    ]}
                  />
                  {form.serverId && <div className="rounded-xl border border-primary-500/10 bg-primary-500/5 p-3 text-xs leading-relaxed text-primary-300">{t("O banco é criado pelo agente desse servidor e escuta só no 127.0.0.1 de lá. Backup, PITR, verificação e restauração funcionam pelo agente; cliente SQL e métricas do painel ficam indisponíveis para este banco.")}</div>}
                </>
              )}

              {creationMode !== "empty" && (
                <div className="space-y-2">
                  <Input
                    label={creationMode === "copy" ? t("URL de conexão da origem") : creationMode === "external" ? t("URL de conexão externa") : t("String de conexão do container")}
                    aria-label={creationMode === "copy" ? t("URL de conexão da origem") : creationMode === "external" ? t("URL de conexão externa") : t("String de conexão do container")}
                    type="password"
                    autoComplete="off"
                    placeholder={
                      form.engine === "mongodb" ? "mongodb://user:pass@host:27017/dbname" :
                      form.engine === "mysql" ? "mysql://user:pass@host:3306/dbname" :
                      form.engine === "mariadb" ? "mysql://user:pass@host:3307/dbname" :
                      form.engine === "cassandra" ? "Contact Points=host;Port=9042;Username=role;Password=pass;Default Keyspace=keyspace;" :
                      "postgresql://user:pass@host:5432/dbname"
                    }
                    value={form.connectionString}
                    onChange={(e) => {
                      setForm({ ...form, connectionString: e.target.value });
                      if (externalTestStatus) setExternalTestStatus(null);
                    }}
                    tooltip={creationMode === "copy"
                      ? t("Credenciais da origem usadas para uma cópia lógica única. O banco de origem não será modificado.")
                      : creationMode === "external"
                      ? t("A credencial fica criptografada no cofre do painel e é usada somente para executar dumps lógicos agendados ou manuais.")
                      : t("Ajuste manualmente se o detector não conseguir preencher host, usuário ou senha do container existente.")}
                    required
                  />
                  {creationMode === "external" && (
                    <div className="flex flex-wrap items-center gap-3">
                      <Button
                        type="button"
                        variant="secondary"
                        size="sm"
                        isLoading={externalDiagnostic.isPending}
                        disabled={!form.connectionString.trim() || externalDiagnostic.isPending}
                        onClick={handleTestExternalConnection}
                      >
                        {t("Testar conexão")}
                      </Button>
                      {externalTestStatus && (
                        <span role="status" className={`text-xs ${externalTestStatus.ok ? "text-emerald-300" : "text-rose-300"}`}>
                          {externalTestStatus.message}
                        </span>
                      )}
                    </div>
                  )}
                </div>
              )}

              {creationMode === "copy" && (
                <div className="space-y-3 rounded-xl border border-white/10 bg-slate-950/50 p-3 text-sm text-slate-200">
                  <div>
                    <span className="block text-xs font-semibold uppercase tracking-wide text-slate-400">{t("Versão da Engine")}</span>
                    <p className="mt-1">{t("Detectada automaticamente na origem")}</p>
                    <p className="mt-1 text-xs text-slate-400">{form.engine === "postgresql"
                      ? t("Se a origem estiver em uma versão antiga sem suporte a PITR, você poderá confirmar a clonagem na versão estável mais atual.")
                      : t("O agente valida a versão e compatibilidade antes de criar o destino. Sem suporte confirmado, a cópia permanece bloqueada.")}</p>
                  </div>
                  {form.engine === "postgresql" && (
                    <Select
                      label={t("Versão de destino do PostgreSQL")}
                      aria-label={t("Versão de destino do PostgreSQL")}
                      value={copyTargetPostgresVersion}
                      onChange={(e) => setCopyTargetPostgresVersion(e.target.value)}
                      disabled={postgresRuntimeVersions.isLoading}
                      options={[
                        {
                          value: "",
                          label: t("Automática (mesma da origem ou atualizar se versão antiga sem PITR)"),
                        },
                        ...(postgresRuntimeVersions.data ?? []).map((version) => ({
                          value: String(version.major),
                          label: `PostgreSQL ${version.major}${version.isLatest ? t(" (Estável mais atual)") : ""}`,
                        })),
                      ]}
                    />
                  )}
                </div>
              )}

              {creationMode === "empty" && form.engine === "postgresql" && (
                <>
                  <Select
                    label={t("Versão do PostgreSQL")}
                    aria-label={t("Versão do PostgreSQL")}
                    value={form.postgresVersion}
                    onChange={(e) =>
                      setForm({ ...form, postgresVersion: e.target.value })
                    }
                    disabled={postgresRuntimeVersions.isLoading || postgresRuntimeVersions.isError || !postgresRuntimeVersions.data?.length}
                    tooltip={t("Versões estáveis consultadas no registry oficial. A imagem é construída localmente somente no primeiro uso.")}
                    options={(postgresRuntimeVersions.data ?? []).map((version) => ({
                      value: String(version.major),
                      label: `PostgreSQL ${version.major}${version.isLatest ? t(" (Mais recente)") : ""}${version.isAvailableLocally ? "" : t(" (Baixada no primeiro uso)")}`,
                    }))}
                    required
                  />
                  {postgresRuntimeVersions.isError && (
                    <p className="-mt-2 text-xs text-rose-300">{t("Não foi possível consultar as versões disponíveis. Verifique o Docker Agent.")}</p>
                  )}
                  {!postgresRuntimeVersions.isError && !postgresRuntimeVersions.data?.length && (
                    <p className="-mt-2 text-xs text-slate-400">
                      {postgresRuntimeVersions.isLoading
                        ? t("Consultando versões disponíveis...")
                        : t("Nenhuma versão disponível para criar um banco vazio.")}
                    </p>
                  )}
                </>
              )}

              {creationMode === "empty" && form.engine !== "postgresql" && emptyAvailable && (
                <Select
                  label={t("Versão da Engine")}
                  aria-label={t("Versão da Engine")}
                  value={form.postgresVersion}
                  onChange={(e) => setForm({ ...form, postgresVersion: e.target.value })}
                  options={(capability?.versions ?? []).map(version => ({ value: version, label: version }))}
                  disabled={!capability?.versions?.length}
                  required
                />
              )}

              {creationMode !== "import" && form.engine === "cassandra" && (
                <div className="space-y-1 rounded-lg border border-violet-500/30 bg-violet-500/10 p-3 text-xs text-violet-100">
                  <p>{t("Apache Cassandra 5.0, node único. O keyspace é derivado do nome (letras, números e sublinhado). A role informada não é superuser: recebe todas as permissões no próprio keyspace, e o guardrail que proíbe USING TIMESTAMP fica ativo para manter o corte de recuperação confiável.")}</p>
                  <p>{t("Com a autorização abaixo, a proteção inicial faz snapshot do keyspace (nodetool snapshot), verifica a restauração em node descartável e inicia a coleta de commitlog. Segmentos de commitlog só são arquivados ao fechar (8 MiB): esse fechamento define o RPO. Não trate como pronto para produção.")}</p>
                </div>
              )}

              {creationMode !== "import" && creationMode !== "external" && (
                <div className="grid gap-4 sm:grid-cols-2">
                  <Input
                    label={form.engine === "cassandra" ? t("Role do destino") : t("Usuário do destino")}
                    aria-label={form.engine === "cassandra" ? t("Role do destino") : t("Usuário do destino")}
                    placeholder={t("<usuário>")}
                    value={form.dbUsername}
                    onChange={(e) =>
                      setForm({ ...form, dbUsername: e.target.value })
                    }
                    required
                  />
                  <Input
                    label={t("Senha do destino")}
                    aria-label={t("Senha do destino")}
                    type="password"
                    placeholder={t("Senha do novo banco")}
                    value={form.dbPassword}
                    onChange={(e) =>
                      setForm({ ...form, dbPassword: e.target.value })
                    }
                    required
                  />
                </div>
              )}
              {creationMode === "external" ? (
                <div className="mt-1 space-y-1 rounded-xl border border-amber-500/20 bg-amber-500/5 p-3 text-xs leading-relaxed text-amber-100">
                  <span className="block font-semibold">{t("Backup lógico criptografado (sem PITR)")}</span>
                  <p>{t("O DunckOps agenda dumps lógicos nativos criptografados no storage escolhido, com verificação semanal em banco descartável e restauração em banco novo. Não há PITR (recuperação por instante): esse recurso permanece sob responsabilidade do provedor (RDS, Cloud SQL, Atlas ou servidor externo). Você pode ajustar a agenda na aba Política de Backup após o cadastro.")}</p>
                </div>
              ) : creationMode !== "import" ? (
                <div className="mt-1 space-y-1 rounded-xl border border-primary-500/10 bg-primary-500/5 p-3 text-[11px] leading-relaxed text-primary-300">
                  <span className="block text-xs font-semibold">
                    {creationMode === "copy" ? t("Origem → nova instância") : t("Novo banco vazio")}
                  </span>
                  {creationMode === "copy"
                    ? t("Cópia lógica única para um novo container na VPS. A origem não é modificada; não há sincronização contínua nem transferência de histórico.")
                    : t("Cria um novo container vazio na VPS, com suas credenciais configuradas e isolamento total.")}
                </div>
              ) : selectedContainer ? (
                <div className="mt-1 space-y-1 rounded-xl border border-emerald-500/10 bg-emerald-500/5 p-3 text-[11px] leading-relaxed text-emerald-200">
                  <span className="block text-xs font-semibold">{t("Container selecionado para vínculo, sem duplicata:")}</span>
                  <span>
                    {selectedContainer.containerName}
                    {selectedContainer.ports
                      ? ` - ${selectedContainer.ports}`
                      : ""}
                  </span>
                </div>
              ) : null}

              <Select
                label={t("Armazenamento (Destino de Backups)")}
                aria-label={t("Armazenamento de backups")}
                value={form.storageConfigId}
                onChange={(e) =>
                  setForm({ ...form, storageConfigId: e.target.value })
                }
                options={[
                  { value: "", label: t("Padrão do projeto (automático)") },
                  ...(storages
                    // The automatic default (bundled MinIO on older installs, local disk otherwise) is the "" option.
                    ?.filter((s: any) => !((s.provider === "minio" && s.name === "MinIO local") || (s.provider === "local" && s.name === "Disco local")))
                    .map((s: any) => ({ value: s.id, label: s.name })) || []),
                ]}
              />

              {creationMode !== "external" && form.engine === "postgresql" && (
                <label className="flex items-start gap-2 rounded-lg border border-slate-700 p-3 text-xs text-slate-300">
                  <input type="checkbox" className="mt-1 shrink-0" checked={encryptBackups}
                    onChange={(event) => setEncryptBackups(event.target.checked)} />
                  <span>{t("Criptografar backups e WAL antes do envio ao storage. A chave fica guardada neste painel: sem o painel ou uma cópia dele, esses backups não podem ser restaurados.")}</span>
                </label>
              )}

              {nativeProtectionRequired && (
                <label className="flex items-start gap-2 rounded-lg border border-amber-500/30 bg-amber-500/10 p-3 text-xs text-amber-100">
                  <input type="checkbox" className="mt-1 shrink-0" checked={nativeProtectionIoAccepted}
                    onChange={(event) => setNativeProtectionIoAccepted(event.target.checked)} required />
                  <span>{form.engine === "cassandra"
                    ? t("Autorizo o flush e o snapshot do keyspace, a verificação em node descartável, a coleta de commitlog e a renovação automática da cadeia após mudança de schema, truncamento ou reinício. Enquanto não houver tabelas, a proteção aguarda schema. Isso não comprova proteção pronta nem produção.")
                    : form.engine === "mongodb"
                    ? t("Autorizo o I/O da captura lógica inicial com oplog e da verificação em destino descartável. Isso não marca o banco como protegido nem comprova produção.")
                    : t("Autorizo locks breves e o I/O da captura física inicial, da verificação de restauração e da coleta contínua de binlog. Isso não marca o banco como protegido nem comprova produção.")}</span>
                </label>
              )}

              <div className="flex gap-2">
                <Button
                  type="submit"
                  disabled={createDb.isPending || scanContainers.isPending || preflightPostgresImport.isPending || !modeAvailable || !targetVersionAvailable || !nativeProtectionValid}
                  isLoading={createDb.isPending || preflightPostgresImport.isPending}
                >
                  {creationMode === "empty" ? t("Criar banco vazio")
                    : creationMode === "copy" ? t("Copiar banco")
                    : creationMode === "external" ? t("Cadastrar banco externo") : t("Vincular container")}
                </Button>
                <Button
                  type="button"
                  variant="secondary"
                  disabled={createDb.isPending || scanContainers.isPending}
                  onClick={() => { resetForm(); setShowForm(false); }}
                >
                  {t("Cancelar")}
                </Button>
              </div>
              {createDb.waitingForQuota && (
                <p role="status" className="text-sm text-amber-200">{t("Outra criação de banco está em andamento nesta empresa. Aguardando ela terminar para continuar automaticamente…")}</p>
              )}
              </fieldset>
            </form>
          </CardContent>
        </Card>
      )}

      {remoteCatalog.isError && <p role="alert">{t('Não foi possível carregar o catálogo dedicado. Não use o cadastro legado como alternativa.')}</p>}
      <RemotePostgresCatalog entries={(remoteCatalog.data ?? []).filter(entry => !deferredSearch || entry.name.toLowerCase().includes(deferredSearch.toLowerCase()))} />
      {isLoading ? (
        <div className="grid gap-4 md:grid-cols-2">
          {Array.from({ length: 4 }).map((_, index) => (
            <div
              key={index}
              className="h-32 animate-pulse rounded-2xl border border-white/10 bg-white/[0.04]"
            />
          ))}
        </div>
      ) : !databasesData?.items?.length ? (remoteCatalog.data?.length ? null :
        <EmptyState
          icon={
            hasSearch ? Search : isRestrictedViewer ? ShieldCheck : Database
          }
          title={
            hasSearch
              ? t("Nenhum banco encontrado")
              : isRestrictedViewer
                ? t("Sem bancos liberados para seu usuário")
                : t("Nenhum banco cadastrado")
          }
          description={
            hasSearch
              ? t("Ajuste o termo de busca ou limpe o filtro para ver todos os bancos disponíveis.")
              : isRestrictedViewer
                ? t("Seu acesso está restrito a bancos selecionados. Peça a um owner ou admin para liberar uma instância específica para você.")
                 : t("Crie um banco vazio, copie dados por URL, vincule um container ou cadastre um banco externo / nuvem.")
          }
          actionLabel={
            !hasSearch && !isRestrictedViewer ? t("Novo banco") : undefined
          }
          onAction={
            !hasSearch && !isRestrictedViewer
              ? () => setShowForm(true)
              : undefined
          }
        />
      ) : (
        <div className="space-y-4">
          <div className="grid gap-4 md:grid-cols-2">
            {databasesData.items.map((db) => {
              const engineBadge = getEngineBadge(db.engine);
              return (
                <Card
                  key={db.id}
                  role="link"
                  tabIndex={0}
                  aria-label={t("Acessar banco {{v0}}", { v0: db.name })}
                  onClick={() => navigate(`/databases/${db.id}`)}
                  onKeyDown={(event) => {
                    if (event.target !== event.currentTarget) return;
                    if (event.key === "Enter" || event.key === " ") {
                      event.preventDefault();
                      navigate(`/databases/${db.id}`);
                    }
                  }}
                  className="group h-full cursor-pointer transition hover:border-primary-500/50 hover:bg-primary-500/10 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-primary-500/60"
                >
                  <CardContent className="py-4">
                    <div className="flex items-start justify-between gap-3">
                      <div>
                        <div className="flex flex-wrap items-center gap-2">
                          <span className="font-semibold text-slate-100 group-hover:text-primary-200">
                            {db.name}
                          </span>
                          <span className={`inline-flex items-center rounded-full px-2 py-0.5 text-[10px] font-semibold uppercase tracking-wider border ${engineBadge.className}`}>
                            {engineBadge.label}
                          </span>
                          {(db.isClone ||
                            db.isDefaultBranch ||
                            db.branchRole === "backup" ||
                            db.branchRole === "delayedstandby") && (
                            <div className="flex items-center gap-1 rounded-full bg-primary-500/10 px-2 py-0.5 text-[10px] font-semibold uppercase tracking-wider text-primary-400 border border-primary-500/40">
                              <GitBranch className="h-3 w-3" />
                              {db.isDefaultBranch
                                ? t("Principal")
                                : db.branchRole === "delayedstandby"
                                  ? t("Espelho")
                                  : db.branchRole === "backup"
                                    ? "Backup"
                                    : "Branch"}
                            </div>
                          )}
                        </div>
                        <p className="mt-1 text-sm text-slate-500">
                          {engineBadge.label} {formatEngineVersion(db.version)} — {getDatabaseEndpoint(db).host}:{getDatabaseEndpoint(db).port}/
                          {db.databaseName}
                        </p>
                      </div>
                      <div className="flex items-center gap-2">
                        <StatusBadge status={db.status} />
                        <Button
                          variant="ghost"
                          className="px-2 text-red-300 hover:bg-red-500/10 hover:text-red-200"
                          onClick={async (event) => {
                            event.stopPropagation();

                            const isDocker = !!db.provider && (db.provider.toLowerCase() === "docker" || db.provider.toLowerCase() === "dockerclone");
                            const hasClones = !!databasesData?.items?.some((item: any) => item.clonedFromId === db.id);
                            const logTerm = getEngineLogTerm(db.engine);

                            const isExternalLogical = db.provider?.toLowerCase() === "external" && !db.serverId;
                            const storageLabel = isExternalLogical
                              ? t("Excluir também todos os backups lógicos deste banco no storage (irreversível)")
                              : t("Excluir também todo o conteúdo de backups e {{v0}} deste banco no storage (irreversível)", { v0: logTerm });
                            const checkboxLabel = hasClones
                              ? t("Remover também todas as branches (clones) vinculadas a este banco")
                              : isDocker
                                ? t("Remover também o container e volume local do Docker (descarta permanentemente os dados)")
                                : storageLabel;
                            const checkbox2Label = hasClones && isDocker
                              ? t("Remover também o container e volume local do Docker (descarta permanentemente os dados)")
                              : hasClones || isDocker
                                ? storageLabel
                                : undefined;
                            const checkbox3Label = hasClones && isDocker ? storageLabel : undefined;
                            const description = t("Esta ação é irreversível. O banco será removido do painel, mas os dados no servidor permanecem intactos por padrão.") +
                              (hasClones
                                ? t(" Este banco possui branches vinculadas. Se você não marcar a caixa abaixo, as branches serão desvinculadas e mantidas como bancos de dados autônomos. Para excluir o conteúdo do storage, as branches também devem ser removidas.")
                                : "");

                            const result = await confirm({
                              title: t("Excluir banco \"{{v0}}\"?", { v0: db.name }),
                              description,
                              confirmText: db.name,
                              confirmLabel: t("Excluir banco"),
                              variant: "danger",
                              checkboxLabel,
                              checkbox2Label,
                              checkbox3Label,
                              checkboxInitialValue: false,
                              checkbox2InitialValue: false,
                              checkbox3InitialValue: false,
                            });

                            if (result) {
                              const checkedValue1 = checkboxRef.current;
                              const checkedValue2 = checkbox2Ref.current;
                              const checkedValue3 = checkbox3Ref.current;

                              const deleteBranches = hasClones && !!checkedValue1;
                              const removeFromDocker = hasClones
                                ? isDocker && !!checkedValue2
                                : isDocker && !!checkedValue1;
                              const deleteStorageContent = hasClones
                                ? isDocker ? !!checkedValue3 : !!checkedValue2
                                : isDocker ? !!checkedValue2 : !!checkedValue1;

                              deleteDb.mutate(
                                {
                                  databaseId: db.id,
                                  removeFromDocker,
                                  deleteBranches,
                                  deleteStorageContent,
                                },
                                {
                                  onSuccess: () =>
                                    success(
                                      t("Banco removido"),
                                      t("\"{{v0}}\" foi removido do painel.", { v0: db.name }),
                                    ),
                                  onError: (error) =>
                                    toastError(
                                      t("Erro ao remover banco"),
                                      getApiErrorMessage(error),
                                    ),
                                },
                              );
                            }
                          }}
                          title={t("Excluir banco de dados")}
                        >
                          <Trash2 className="h-4 w-4" />
                        </Button>
                      </div>
                    </div>
                    {db.storageConfig && (
                      <p className="mt-2 text-xs text-slate-500">{t("Armazenamento:")} {db.storageConfig.name}
                      </p>
                    )}
                  </CardContent>
                </Card>
              );
            })}
          </div>

          <Pagination
            page={page}
            pageSize={pageSize}
            totalCount={databasesData.totalCount}
            onPageChange={setPage}
            onPageSizeChange={setPageSize}
          />
        </div>
      )}
    </div>
  );
}
