import { cassandraErrorMessage } from "../lib/cassandraErrors";
import { t, locale } from '../lib/i18n';

function protectionPhaseMessage(phase: string, engine?: string) {
  switch (phase) {
    case "protection_waiting_for_schema":
      return "Aguardando tabelas no keyspace. A proteção ainda não está pronta; a tentativa será repetida automaticamente.";
    case "protection_chain_rebuilding":
      return engine === "cassandra"
        ? "A cadeia Cassandra foi encerrada. Uma nova sequência de snapshot, verificação e coleta está pendente; não há PITR pronto neste intervalo."
        : engine === "mongodb"
        ? "A cadeia de oplog foi encerrada. Uma nova sequência de snapshot, verificação e coleta está pendente; não há PITR pronto neste intervalo."
        : "A cadeia de binlog foi encerrada. Uma nova sequência de snapshot, verificação e coleta está pendente; não há PITR pronto neste intervalo.";
    case "protection_restore_failed":
      return "A restauração falhou e o destino foi preservado como evidência. Nenhuma proteção foi iniciada; o banco não está protegido.";
    case "protection_scheduled":
    case "protection_running":
      return "Proteção em andamento. O banco existe, mas ainda não está protegido.";
    case "protection_not_consented":
      return "Banco criado sem autorização da proteção inicial. Nenhuma captura foi despachada.";
    case "protection_profile_unsupported":
      return "A versão ou o perfil não admite proteção automática nesta publicação.";
    case "protection_configuration_blocked":
      return "A proteção inicial está bloqueada pela configuração ou pelas imagens. Nenhuma captura foi despachada.";
    case "protection_base_verified":
      return "Restauração de ensaio verificada. A coleta contínua não está autorizada ou não foi iniciada.";
    case "protection_collection_started":
      return "Restauração de ensaio verificada e coleta contínua iniciada. O início não comprova cobertura.";
    case "protection_keyspace_unsupported":
      return "A captura inicial foi recusada: o keyspace usa um recurso fora deste perfil (counter, view materializada, trigger, UDF ou UDA) ou a origem não atende aos requisitos. Nenhum snapshot foi criado e a proteção não será repetida automaticamente.";
    case "protection_reconciliation_required":
      return "A proteção anterior não pôde ser confirmada. Inspecione o job; após a reconciliação confirmar a ausência de artefatos, você poderá executar a proteção novamente.";
    case "protection_waiting_for_source":
      return "O container do banco está parado. A proteção é retomada automaticamente (novo snapshot, verificação e coleta) quando ele voltar a rodar; até lá não há PITR para o período.";
    case "protection_incomplete":
      return "A coleta contínua parou e não pôde ser renovada automaticamente. O banco não está protegido; execute a proteção novamente.";
    case "protection_schedule_failed":
    case "protection_admission_failed":
      return "A proteção não foi concluída. O banco foi preservado e não deve ser tratado como protegido.";
    default:
      return "A proteção inicial não está verificada. Não trate este banco como protegido.";
  }
}
import { EnginePreflightChecklist } from "../components/EnginePreflightChecklist";
import { useEffect, useState, Suspense, lazy } from "react";
import { createPortal } from "react-dom";
import { useParams, Link, useNavigate, useLocation } from "react-router-dom";
import {
  useDatabase,
  useRerunCassandraProtection,
  useDatabases,
  useTestDatabaseConnection,
  useDeleteDatabase,
  useCreateManagedDatabase,
  useUpdateDatabaseStorage,
  usePromoteDatabaseBranch,
  useUpdateDatabaseComputeProfile,
  useRevealDatabaseConnectionString,
} from "../hooks/useDatabases";
import {
  useBackups,
  useCreateBackup,
  usePitrStatus,
  useDeletePendingBackup,
} from "../hooks/useBackups";
import {
  useBackupPolicy,
  useBackupPreview,
  useDatabaseMetrics,
  usePitrTimeline,
  useValidateRestore,
  useSaveBackupPolicy,
} from "../hooks/useOperational";
import { useStorageConfigs } from "../hooks/useStorage";
import {
  Card,
  CardContent,
  CardHeader,
  CardTitle,
} from "../components/ui/Card";
import { Button } from "../components/ui/Button";
import { Input } from "../components/ui/Input";
import { StatusBadge } from "../components/ui/StatusBadge";
import { NativeVerificationPanel } from "../components/NativeVerificationPanel";
import { LogicalBackupsPanel } from "../components/LogicalBackupsPanel";
import { useLogicalBackups } from "../hooks/useLogicalBackups";
import { formatBytes, formatDate, getDatabaseEndpoint, getEngineLogTerm, normalizeLocalConnectionHost, formatEngineVersion, getEngineDisplayName } from "../lib/utils";
import { useMe } from "../hooks/useAuth";
import { useDatabaseAccess } from "../hooks/useUsers";
import type { DatabasePermission } from "../hooks/useUsers";
import {
  ArrowLeft,
  RefreshCw,
  Play,
  History,
  Database,
  Trash2,
  ShieldCheck,
  Plus,
  Copy,
  Check,
  SlidersHorizontal,
  HardDrive,
  Pencil,
  GitBranch,
  Timer,
} from "lucide-react";
import type { LucideIcon } from "lucide-react";
import { useConfirmDialog } from "../components/ui/ConfirmDialog";
import { DatabasePublicAccessPanel } from "../components/DatabasePublicAccessPanel";
import type { PitrTimelineData } from "../hooks/useOperational";
import { useToast } from "../contexts/ToastContext";
import { getApiErrorMessage } from "../lib/apiError";

const MetricChart = lazy(() =>
  import("../components/MetricChart").then((m) => ({ default: m.MetricChart })),
);

const ComplianceTab = lazy(() =>
  import("../components/ComplianceTab").then((m) => ({ default: m.ComplianceTab })),
);

import { QueryPerformanceTab } from "../components/QueryPerformanceTab";
import { WalHealthTab } from "../components/WalHealthTab";
import { DelayedStandbyPanel } from "../components/DelayedStandbyPanel";

// Masked template shown before the authorized reveal; same URI shape the "Copiar URL" button copies.
function maskedUri(scheme: string, host: string, port: number | string | undefined, database: string) {
  const user = "••••••••", password = "••••••••";
  return `${scheme}://${user}:${password}@${host}:${port}/${database}`;
}

export function DatabaseDetail() {
  const navigate = useNavigate();
  const location = useLocation();
  const { id } = useParams<{ id: string }>();
  const { data: me } = useMe();
  const { data: databaseAccess } = useDatabaseAccess(me?.user?.id);
  const hasFullAccess = me?.member?.role === "owner" || me?.member?.role === "admin";
  const databasePermissions = databaseAccess?.items.find((grant) => grant.databaseInstanceId === id)?.permissions ?? [];
  const canDatabase = (permission: DatabasePermission) =>
    hasFullAccess || databasePermissions.includes(permission);
  type DetailTab = "overview" | "backups" | "compliance" | "performance" | "wal_health" | "standby";
  // The open tab lives in the URL hash so a language switch (full reload) keeps it.
  const [activeTab, setActiveTab] = useState<DetailTab>(() => {
    const hash = window.location.hash.slice(1);
    return (["backups", "compliance", "performance", "wal_health", "standby"] as string[]).includes(hash) ? hash as DetailTab : "overview";
  });
  useEffect(() => {
    const url = window.location.pathname + window.location.search + (activeTab === "overview" ? "" : `#${activeTab}`);
    window.history.replaceState(window.history.state, "", url);
  }, [activeTab]);
  const { data } = useDatabase(id);
  const { data: databasesData } = useDatabases(data?.database?.projectId, 1, 100);
  const { data: backups } = useBackups(id, 1, 10, (query) => {
    const items = query.state.data?.items || [];
    const hasPending = items.some(
      (b: any) =>
        b.status.toLowerCase() === "pending" ||
        b.status.toLowerCase() === "running" ||
        b.status.toLowerCase() === "processing"
    );
    return hasPending ? 3000 : false;
  });
  const { data: pitr } = usePitrStatus(id);
  const { data: metrics } = useDatabaseMetrics(id);
  const { data: timeline } = usePitrTimeline(id);
  const { data: policy } = useBackupPolicy(id);
  const rerunProtection = useRerunCassandraProtection();
  const testConnection = useTestDatabaseConnection();
  const createBackup = useCreateBackup();
  const deleteDb = useDeleteDatabase();
  const deletePendingBackup = useDeletePendingBackup();
  const backupPreview = useBackupPreview();
  const validateRestore = useValidateRestore();
  const createManaged = useCreateManagedDatabase();
  const { confirm, dialog, checkboxRef, checkbox2Ref, checkbox3Ref } = useConfirmDialog();
  const { success, error: toastError } = useToast();
  const savePolicy = useSaveBackupPolicy();
  const promoteBranch = usePromoteDatabaseBranch();
  const updateComputeProfile = useUpdateDatabaseComputeProfile();
  const revealConnectionString = useRevealDatabaseConnectionString();
  const [connectionCopyLimitation, setConnectionCopyLimitation] = useState<string | null>(null);
  const [connectionCopied, setConnectionCopied] = useState<"main" | "internal" | null>(null);

  // Estados locais para a política de backup e PITR
  const [isEditingPolicy, setIsEditingPolicy] = useState(false);
  const [policyPitrEnabled, setPolicyPitrEnabled] = useState(true);
  const [policyAutoHeal, setPolicyAutoHeal] = useState(true);
  const [policySchedule, setPolicySchedule] = useState("0 2 * * *");
  const [policySchedulePreset, setPolicySchedulePreset] = useState("0 2 * * *");
  const [policyWalInterval, setPolicyWalInterval] = useState(300);
  const [policyWalIntervalPreset, setPolicyWalIntervalPreset] = useState("300");
  const [policyRetentionMode, setPolicyRetentionMode] = useState<"days" | "count" | "hours" | "gfs">("days");
  const [policyGfsWeekly, setPolicyGfsWeekly] = useState(4);
  const [policyGfsMonthly, setPolicyGfsMonthly] = useState(0);
  const [policyGfsHourly, setPolicyGfsHourly] = useState(0);
  const [maxBackupMiB, setMaxBackupMiB] = useState('');
  const [policyGfsYearly, setPolicyGfsYearly] = useState(0);
  const [policyRetentionValue, setPolicyRetentionValue] = useState(7);
  const [isPolicyDirty, setIsPolicyDirty] = useState(false);
  const [backupPreviewDetail, setBackupPreviewDetail] = useState<{
    command: string;
    recovery?: string | null;
    executionMode?: string | null;
    sourceContainer?: string | null;
    pgDataPath?: string | null;
    storageProvider?: string | null;
    storageBucket?: string | null;
    storagePrefix?: string | null;
  } | null>(null);
  const [validationJobId, setValidationJobId] = useState<string | null>(null);
  const [showProvisionForm, setShowProvisionForm] = useState(false);
  const [provisionForm, setProvisionForm] = useState({
    name: "",
    user: "",
    password: "",
  });
  const [provisionResult, setProvisionResult] = useState<{
    name: string;
    user?: string;
    results: { db: string; user: string };
  } | null>(null);

  const db = data?.database;
  const { data: storageConfigs } = useStorageConfigs(db?.projectId);
  const updateStorage = useUpdateDatabaseStorage();

  const [showStorageModal, setShowStorageModal] = useState(false);
  const [selectedStorageId, setSelectedStorageId] = useState<string | "">("");

  useEffect(() => {
    if (db) {
      setSelectedStorageId(db.storageConfigId || "");
    }
  }, [db]);
  const capabilities = db?.capabilities;
  // Database registered as external / cloud-managed (RDS, Cloud SQL, Atlas): only scheduled logical dumps, never PITR or WAL/binlog health.
  // Managed databases inside a DunckOps PostgreSQL are External too and keep WAL-G, so the server decides (logical-backups "supported").
  const logicalProbe = useLogicalBackups(id ?? "", db?.provider?.toLowerCase() === "external");
  const logicalOnly = logicalProbe.data?.supported === true;
  // Database inside a DunckOps PostgreSQL: physical backup and PITR are cluster-wide and come from that server database.
  const clusterHostId = db?.clusterDatabaseId ?? null;
  const supportsBackup = !logicalOnly && !clusterHostId && (capabilities
    ? capabilities.supportsLogicalBackup || capabilities.supportsPhysicalBackup
    : true);
  const supportsPitr = !logicalOnly && !clusterHostId && (capabilities?.supportsPitr ?? false);
  const showsEngineProtection = !logicalOnly && ["cassandra", "mysql", "mariadb", "mongodb"].includes(db?.engine ?? "");
  const engineLog = db?.engine === "cassandra" ? "commitlog" : db?.engine === "mongodb" ? "oplog" : "binlog";
  const canShowBackups = logicalOnly || supportsBackup || supportsPitr || showsEngineProtection;
  const chainLabel = pitr?.engineProtection?.chainState === "collecting"
    ? (engineLog === "commitlog" ? t("Coletando commitlog") : engineLog === "oplog" ? t("Coletando oplog") : t("Coletando binlog"))
    : pitr?.engineProtection?.chainState === "rebuilding" ? t("Reconstruindo cadeia")
    : pitr?.engineProtection?.chainState === "stopped" ? t("Coleta encerrada")
    : pitr?.engineProtection?.chainState === "failed" ? t("Cadeia falhou") : t("Cobertura ainda não confirmada");
  // A collector that failed while the job still reports a started collection is reconciled by the server (every 5 min):
  // re-running now is refused (409). Show the automatic renewal instead of the button.
  const chainAwaitingReconcile = db?.protectionPhase === "protection_collection_started" && pitr?.engineProtection?.chainState === "failed";
  const restartableProtection = showsEngineProtection && hasFullAccess && !!pitr?.engineProtection &&
    ["protection_keyspace_unsupported", "protection_incomplete", "protection_admission_failed", "protection_configuration_blocked",
      "protection_not_consented", "protection_profile_unsupported", "protection_base_verified", "protection_collection_started",
      // The API refuses (409) while any uncertain evidence is still unresolved.
      "protection_reconciliation_required"].includes(db?.protectionPhase ?? "") &&
    !["collecting", "rebuilding"].includes(pitr?.engineProtection?.chainState ?? "") && !chainAwaitingReconcile;
  const supportsRestore = !logicalOnly && !clusterHostId && (capabilities
    ? capabilities.supportsCloneRestore || capabilities.supportsPitr
    : true);
  const supportsDataExplorer = capabilities
    ? capabilities.supportsSqlClient || capabilities.supportsSchemaBrowser
    : true;
  const canViewBackups = canDatabase("backup:view");
  const canTriggerBackup = canDatabase("backup:trigger");
  const canViewPitr = canDatabase("pitr:view");
  const canRestore = canDatabase("pitr:restore");
  const canManageStandby = canDatabase("standby:manage");
  const canPromoteStandby = canDatabase("standby:promote");
  const canReadData = canDatabase("data:read");
  const canTestConnection = canDatabase("test_connection");
  const canViewOperationalData = canViewBackups || canTriggerBackup || canViewPitr || canRestore;
  const canViewProtectionTab = showsEngineProtection ? canViewPitr : canViewOperationalData;
  const jobReturnPath = `${location.pathname}${location.search}`;
  const backupExecutionMode = db?.provider && (db.provider.toLowerCase() === "docker" || db.provider.toLowerCase() === "dockerclone")
    ? "Docker Agent local"
    : t("runtime local de backup");
  const canViewConnectionString = hasFullAccess;
  // A database the user registered as external keeps the host it was registered with (no page-host rewrite for short names).
  const internalEndpoint = db ? (logicalOnly ? { host: db.host || "-", port: db.port, serverOnly: false } : getDatabaseEndpoint(db)) : null;
  // Internet access (agent proxy) is offered on managed Docker databases; when it is open, the address that works from
  // outside the server is the main one everywhere on this page, and the server-only address becomes secondary.
  const offersPublicAccess = !!db && (db.provider === "docker" || db.provider === "dockerclone") && !logicalOnly && !clusterHostId
    && db.engine !== "cassandra";
  const pageHost = typeof window === "undefined" ? "" : window.location.hostname;
  const publicEndpoint = offersPublicAccess && db?.publicAccessEnabled && db.publicPort && pageHost
    ? { host: pageHost.includes(":") ? `[${pageHost}]` : pageHost, port: db.publicPort, serverOnly: false }
    : null;
  const endpoint = publicEndpoint ?? internalEndpoint;
  const maskedConnectionPreview = canViewConnectionString && db
    // Same native format the "Copiar URL" button copies (URI for PostgreSQL, MySQL/MariaDB and MongoDB).
    ? (db.engine === "mysql" || db.engine === "mariadb"
            ? maskedUri("mysql", endpoint!.host, endpoint!.port, db.databaseName)
            : db.engine === "mongodb"
              ? `mongodb://••••••••:••••••••@${endpoint!.host}:${endpoint!.port}/${db.databaseName}`
              : db.engine === "cassandra"
                ? `Contact Points=${endpoint!.host};Port=${endpoint!.port};Username=••••••••;Password=••••••••;Default Keyspace=${db.databaseName};`
              : maskedUri("postgresql", endpoint!.host, endpoint!.port, db.databaseName))
    : null;
  const isDelayedStandby = db?.branchRole === "delayedstandby";
  const supportsDelayedStandby = !!db &&
    db.engine === "postgresql" &&
    (db.provider === "docker" || db.provider === "dockerclone") &&
    (supportsPitr || supportsRestore || isDelayedStandby) &&
    (canManageStandby || canPromoteStandby || hasFullAccess);
  const branchRoleLabel = db?.isDefaultBranch
    ? t("Principal")
    : isDelayedStandby
      ? t("Espelho")
      : db?.branchRole === "backup"
        ? "Backup"
        : db?.isClone
          ? "Branch"
          : t("Banco");
  const computeProfileLabel = db?.computeProfile === "production"
    ? t("Produção")
    : db?.computeProfile === "standard"
      ? "Standard"
      : t("Leve");

  const handleCopyAuthorizedConnectionUrl = (variant: "main" | "internal" = "main") => {
    if (!id) return;
    setConnectionCopyLimitation(null);
    const viaInternet = variant === "main" && !!publicEndpoint;
    revealConnectionString.mutate(viaInternet ? { databaseId: id, publicHost: pageHost } : id, {
      onSuccess: async (res) => {
        if (!res.usable || !res.connectionString) {
          const reason =
            res.reason ||
            t("Não foi possível obter uma URL de conexão utilizável com segurança para este banco.");
          setConnectionCopyLimitation(reason);
          toastError(t("URL indisponível"), reason);
          return;
        }
        const endpoint = db ? getDatabaseEndpoint(db) : null;
        const normalizedUrl = viaInternet || endpoint?.serverOnly
          ? res.connectionString
          : normalizeLocalConnectionHost(res.connectionString);
        const copiedOk = await copyTextToClipboard(normalizedUrl);
        if (!copiedOk) {
          toastError(
            t("Erro ao copiar"),
            t("Não foi possível copiar a URL para a área de transferência deste navegador."),
          );
          return;
        }
        setConnectionCopied(variant);
        setTimeout(() => setConnectionCopied(null), 2000);
        success(viaInternet
          ? t("URL de conexão pela internet copiada.")
          : t("URL de conexão copiada com segurança para a área de transferência."));
      },
      onError: (err: unknown) => {
        const message = getApiErrorMessage(
          err,
          t("Não foi possível acessar a credencial protegida deste banco."),
        );
        setConnectionCopyLimitation(message);
        toastError(t("Erro ao copiar URL"), message);
      },
    });
  };

  useEffect(() => {
    if (activeTab === "backups" && (!canViewProtectionTab || !canShowBackups)) {
      setActiveTab("overview");
    }
  }, [activeTab, canViewProtectionTab, canShowBackups]);

  // Carrega e preenche as configurações da política de backup
  useEffect(() => {
    if (policy) {
      setPolicyPitrEnabled(policy.pitrEnabled);
      setPolicyAutoHeal(policy.autoHealOnValidationFailure);
      setPolicySchedule(policy.schedule);
      
      const schedulePresets = ["0 2 * * *", "0 */12 * * *", "0 2 * * 0"];
      if (schedulePresets.includes(policy.schedule)) {
        setPolicySchedulePreset(policy.schedule);
      } else {
        setPolicySchedulePreset("custom");
      }

      setPolicyWalInterval(policy.walIntervalSeconds);
      const walPresets = ["300", "600", "900", "1800"];
      if (walPresets.includes(policy.walIntervalSeconds.toString())) {
        setPolicyWalIntervalPreset(policy.walIntervalSeconds.toString());
      } else {
        setPolicyWalIntervalPreset("custom");
      }

      setPolicyRetentionMode(policy.retentionMode as "days" | "count" | "hours" | "gfs");
      setPolicyRetentionValue(policy.retentionMode === "gfs" ? policy.gfsDaily ?? policy.retentionValue : policy.retentionValue);
      setPolicyGfsWeekly(policy.gfsWeekly ?? 4);
      setPolicyGfsMonthly(policy.gfsMonthly ?? 0);
      setPolicyGfsHourly(policy.gfsHourly ?? 0);
      setMaxBackupMiB(policy.maxBackupMiB?.toString() ?? '');
      setPolicyGfsYearly(policy.gfsYearly ?? 0);
      setIsPolicyDirty(false);
    }
  }, [policy]);

  const handleSavePolicy = (e: React.FormEvent) => {
    e.preventDefault();
    if (!id || !db) return;

    const payload = {
      id: policy?.id,
      projectId: db.projectId,
      databaseInstanceId: id,
      schedule: policySchedulePreset === "custom" ? policySchedule : policySchedulePreset,
      maxBackupMiB: maxBackupMiB ? Number(maxBackupMiB) : null,
      retentionMode: policyRetentionMode,
      retentionValue: policyRetentionValue,
      pitrEnabled: policyPitrEnabled,
      walIntervalSeconds: policyWalIntervalPreset === "custom" ? policyWalInterval : Number(policyWalIntervalPreset),
      autoHealOnValidationFailure: policyAutoHeal,
      ...(policyRetentionMode === "gfs" ? { gfsDaily: policyRetentionValue, gfsWeekly: policyGfsWeekly, gfsMonthly: policyGfsMonthly, gfsHourly: policyGfsHourly, gfsYearly: policyGfsYearly } : {})
    };

    savePolicy.mutate(payload, {
      onSuccess: () => {
        success(t("Configurações de backup salvas com sucesso!"));
        setIsPolicyDirty(false);
        setIsEditingPolicy(false);
      },
      onError: (err: any) => {
        toastError(t("Falha ao salvar configurações"), getApiErrorMessage(err));
      }
    });
  };

  const chartData = [...(metrics?.history ?? [])].sort((a, b) => Date.parse(a.collectedAt) - Date.parse(b.collectedAt)).map((item) => ({
    time: new Date(item.collectedAt).toLocaleTimeString(locale, {
      hour: "2-digit",
      minute: "2-digit",
    }),
    connections: item.connections,
    sizeMb: Math.round(Number(item.databaseSizeBytes) / 1024 / 1024),
    archivedStorageMb: Math.round(
      Number(item.archivedWalBytes ?? 0) / 1024 / 1024,
    ),
    archivedWalCount: item.archivedWalCount,
    failedWalCount: item.failedWalCount,
    cacheHitRatio: item.cacheHitRatio ?? 0,
    deadlocks: item.deadlocks ?? 0,
    longRunningTxCount: item.longRunningTxCount ?? 0,
    idleInTxCount: item.idleInTxCount ?? 0,
    tempFilesMb: Math.round(Number(item.tempFilesBytes ?? 0) / 1024 / 1024),
  }));

  const requestBackupPreview = () => {
    if (!id) return;
    backupPreview.mutate(id, {
      onSuccess: (preview) => setBackupPreviewDetail(preview),
      onError: (err: unknown) => toastError(t("Erro ao gerar preview"), getApiErrorMessage(err)),
    });
  };

  const runValidation = () => {
    if (!id) return;
    if (!window.confirm(t("Validar restore agora? Um clone temporário será criado e removido após a validação."))) return;
    validateRestore.mutate(
      { databaseId: id },
      {
        onSuccess: (job) => {
          setValidationJobId(job.id);
          navigate(`/jobs/${job.id}`, { state: { from: `/databases/${id}` } });
        },
        onError: (err: unknown) => toastError(t("Erro ao validar restore"), getApiErrorMessage(err)),
      },
    );
  };

  const handleTestConnection = () => {
    if (!id) return;
    testConnection.mutate(id, {
      onSuccess: (data: any) => {
        if (data.success) {
          success(
            t("Conexão ativa!"),
            t("O sistema conseguiu se conectar ao banco de dados com sucesso."),
          );
        } else {
          toastError(
            t("Falha na conexão"),
            data.error || t("Não foi possível estabelecer conexão."),
          );
        }
      },
      onError: (err: unknown) => {
        toastError(
          t("Erro de Rede"),
          getApiErrorMessage(
            err,
            t("Erro interno ao tentar se conectar ao banco."),
          ),
        );
      },
    });
  };

  const handlePromoteBranch = async () => {
    if (!db) return;

    const ok = await confirm({
      title: t("Promover \"{{v0}}\" para principal?", { v0: db.name }),
      description:
        t("O banco principal atual será preservado como backup protegido e a branch promovida receberá perfil de produção."),
      confirmLabel: t("Promover branch"),
      variant: "warning",
    });

    if (!ok) return;

    promoteBranch.mutate(db.id, {
      onSuccess: (result: any) => success(t("Branch promovida"), result.message || t("Banco promovido para principal.")),
      onError: (err: unknown) => toastError(t("Erro ao promover branch"), getApiErrorMessage(err)),
    });
  };

  const handleUpdateComputeProfile = async (computeProfile: string) => {
    if (!db || db.computeProfile === computeProfile) return;

    const profileLabel = computeProfile === "production"
      ? t("Produção")
      : computeProfile === "standard"
        ? "Standard"
        : t("Leve");

    const ok = await confirm({
      title: t("Alterar perfil para \"{{v0}}\"?", { v0: profileLabel }),
      description:
        t("A branch \"{{v0}}\" será reiniciada para aplicar o novo perfil de compute.", { v0: db.name }),
      confirmLabel: t("Alterar perfil"),
      variant: "warning",
    });

    if (!ok) {
      return;
    }

    updateComputeProfile.mutate(
      { databaseId: db.id, computeProfile },
      {
        onSuccess: (result: any) => success(t("Perfil atualizado"), result.message || t("Perfil de compute aplicado.")),
        onError: (err: unknown) => toastError(t("Erro ao atualizar perfil"), getApiErrorMessage(err)),
      },
    );
  };

  const generatePassword = () => {
    const chars =
      "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789!@#$%^&*()_+";
    const password = Array.from(
      { length: 16 },
      () => chars[Math.floor(Math.random() * chars.length)],
    ).join("");
    setProvisionForm({ ...provisionForm, password });
  };

  const handleProvision = (e: React.FormEvent) => {
    e.preventDefault();
    if (!id) return;
    createManaged.mutate(
      { masterId: id, data: provisionForm },
      {
        onSuccess: (result) => {
          setProvisionResult(result);
          setShowProvisionForm(false);
          setProvisionForm({ name: "", user: "", password: "" });
        },
        onError: (err: unknown) => toastError(t("Erro ao provisionar banco"), getApiErrorMessage(err)),
      },
    );
  };

  const handleDeleteDatabase = async () => {
    if (!db) return;
    const isDocker = !!db.provider && (db.provider.toLowerCase() === "docker" || db.provider.toLowerCase() === "dockerclone");
    const hasClones = !!databasesData?.items?.some((item: any) => item.clonedFromId === db.id);
    const logTerm = getEngineLogTerm(db.engine);

    const storageLabel = logicalOnly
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
    const description = t("Esta ação remove o banco da DunckOps Platform e pode interromper políticas, backups e restores vinculados.") +
      (hasClones
        ? t(" Este banco possui branches vinculadas. Se você não marcar a caixa abaixo, as branches serão desvinculadas e mantidas como bancos de dados autônomos. Para excluir o conteúdo do storage, as branches também devem ser removidas.")
        : "");

    const ok = await confirm({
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
    if (ok) {
      const checkedValue1 = checkboxRef.current;
      const checkedValue2 = checkbox2Ref.current;
      const checkedValue3 = checkbox3Ref.current;

      deleteDb.mutate(
        {
          databaseId: db.id,
          removeFromDocker: hasClones
            ? isDocker && checkedValue2
            : isDocker && checkedValue1,
          deleteBranches: hasClones && checkedValue1,
          deleteStorageContent: hasClones
            ? isDocker ? checkedValue3 : checkedValue2
            : isDocker ? checkedValue2 : checkedValue1,
        },
        { 
          onSuccess: () => navigate(`/projects/${db.projectId}/databases`),
          onError: (err: unknown) => toastError(t("Erro ao excluir banco"), getApiErrorMessage(err)),
        },
      );
    }
  };

  const handleDeletePendingBackup = async (backup: {
    id: string;
    backupName: string;
  }) => {
    const ok = await confirm({
      title: t("Excluir backup pendente \"{{v0}}\"?", { v0: backup.backupName }),
      description:
        t("A remoção cancela o registro pendente e não poderá ser desfeita."),
      confirmText: backup.backupName,
      confirmLabel: t("Excluir backup"),
      variant: "danger",
    });
    if (ok) {
      deletePendingBackup.mutate(
        { backupId: backup.id },
        { onError: (err: unknown) => toastError(t("Erro ao excluir backup"), getApiErrorMessage(err)) }
      );
    }
  };

  return (
    <div className="mx-auto max-w-7xl space-y-6">
      {dialog}
      {restartableProtection && (
        <Button isLoading={rerunProtection.isPending} onClick={async () => {
          const consent = await confirm({
            title: t("Executar proteção novamente"),
            description: engineLog === "commitlog"
              ? t("Com a autorização abaixo, a proteção inicial faz snapshot do keyspace (nodetool snapshot), verifica a restauração em node descartável e inicia a coleta de commitlog. Segmentos de commitlog só são arquivados ao fechar (8 MiB): esse fechamento define o RPO. Não trate como pronto para produção.")
              : engineLog === "oplog"
              ? t("Com a autorização abaixo, a proteção inicial faz um snapshot (mongodump com oplog), verifica a restauração em instância isolada e inicia a coleta de oplog. Não trate como pronto para produção.")
              : t("Com a autorização abaixo, a proteção inicial faz um snapshot físico com locks breves, verifica a restauração em instância isolada e inicia a coleta de binlog. Não trate como pronto para produção."),
            checkboxLabel: engineLog === "commitlog"
              ? t("Autorizo o flush e o snapshot do keyspace, a verificação em node descartável, a coleta de commitlog e a renovação automática da cadeia após mudança de schema, truncamento ou reinício. Enquanto não houver tabelas, a proteção aguarda schema. Isso não comprova proteção pronta nem produção.")
              : engineLog === "oplog"
              ? t("Autorizo o snapshot, a verificação em instância isolada e a coleta de oplog. Isso não comprova proteção pronta nem produção.")
              : t("Autorizo o snapshot físico com locks breves, a verificação em instância isolada, a coleta de binlog e a renovação automática da cadeia após DDL, reinício ou binlog expurgado. Isso não comprova proteção pronta nem produção."),
            confirmLabel: t("Executar proteção novamente"), variant: "warning",
          });
          if (consent && id) rerunProtection.mutate(id, {
            onError: (err: unknown) => toastError(t("Não foi possível reiniciar a proteção"), getApiErrorMessage(err)),
          });
        }}>{t("Executar proteção novamente")}</Button>
      )}
      {chainAwaitingReconcile && (
        <p role="status" className="rounded-lg border border-amber-500/30 bg-amber-500/10 px-4 py-3 text-sm text-amber-100">
          {t("A coleta foi interrompida ({{v0}}). O DunckOps reconcilia a cadeia em até 5 minutos e inicia uma nova proteção automaticamente quando a causa permite.", { v0: pitr?.engineProtection?.code ?? t("Cadeia falhou") })}
        </p>
      )}
      {db?.protectionPhase && (
        <p role="status" className="rounded-lg border border-amber-500/30 bg-amber-500/10 px-4 py-3 text-sm text-amber-100">
          {t(protectionPhaseMessage(db.protectionPhase, db.engine))} {db.engine === "cassandra" && <span>{t("Para anunciar cobertura PITR são necessários pelo menos dois segmentos fechados de commitlog. Bancos com poucas escritas podem aguardar bastante tempo até haver cobertura.")}</span>} {t("Não trate como pronto para produção. Criação ou captura não significa banco protegido.")} {db.protectionNextAttemptAtUtc && (
            <span>{t("Próxima tentativa a partir de {{v0}}.", { v0: formatDate(db.protectionNextAttemptAtUtc) })}</span>
          )}
        </p>
      )}
      <div className="flex flex-col gap-4 lg:flex-row lg:items-center lg:justify-between">
        <div className="flex flex-wrap items-center gap-4">
          <Link to={`/projects/${db?.projectId}/databases`}>
            <Button variant="ghost" className="px-2">
              <ArrowLeft className="h-4 w-4" />
            </Button>
          </Link>
          <div>
            <p className="text-xs font-semibold uppercase tracking-[0.24em] text-primary-400">{t("Database instance")}</p>
            <h2 className="mt-1 text-3xl font-bold text-gradient-tech">
              {db?.name}
            </h2>
            <p className="mt-1 text-sm text-slate-500">
              {getEngineDisplayName(db?.engine)} {formatEngineVersion(db?.version)} · {db?.provider === "remoteagent" ? t("servidor remoto") : db?.provider}
            </p>
          </div>
          <StatusBadge
            status={
              showsEngineProtection && db?.protectionPhase && db.protectionPhase !== "protection_collection_started"
                ? (db.protectionPhase === "protection_scheduled" || db.protectionPhase === "protection_running" || db.protectionPhase === "protection_chain_rebuilding"
                    ? "protection_pending"
                    : "unprotected")
                : showsEngineProtection && pitr?.engineProtection?.chainState === "failed"
                  ? "unprotected"
                  : (db?.status || "unknown")
            }
          />
          {db && (
            <div className="flex flex-wrap gap-2">
              <span className="inline-flex items-center gap-1 rounded-full border border-primary-500/40 bg-primary-500/10 px-2 py-0.5 text-[10px] font-semibold uppercase tracking-wider text-primary-300">
                <GitBranch className="h-3 w-3" />
                {branchRoleLabel}
              </span>
              {policy?.pitrEnabled && !logicalOnly && !clusterHostId && (
                <span title={pitr?.message} className="inline-flex items-center gap-1 text-xs">
                  {t("Status PITR")}: <StatusBadge status={pitr?.healthState || "unknown"} />
                </span>
              )}
            </div>
          )}
        </div>
        <div className="flex gap-2">
          {hasFullAccess && !isDelayedStandby && db?.engine === "postgresql" && (
          <Button
            variant="secondary"
            onClick={() => setShowProvisionForm(!showProvisionForm)}
          >
            <Plus className="mr-2 h-4 w-4" />{t("Provisionar Novo Banco")}</Button>
          )}
          {supportsRestore && canRestore && !isDelayedStandby && (
            <Link to={`/databases/${id}/restore`}>
              <Button variant="primary">
                <History className="mr-2 h-4 w-4" />{t("Restore Wizard")}</Button>
            </Link>
          )}
        </div>
      </div>

      <div className="flex overflow-x-auto border-b border-white/10 [scrollbar-width:thin]">
        <button
          onClick={() => setActiveTab("overview")}
          className={`shrink-0 whitespace-nowrap px-4 sm:px-6 py-3 text-sm font-medium transition-colors border-b-2 ${activeTab === "overview" ? "border-primary-500 text-primary-400" : "border-transparent text-slate-500 hover:text-slate-300"}`}
        >{t("Visão Geral")}</button>
        {supportsDelayedStandby && (
          <button
            onClick={() => setActiveTab("standby")}
            className={`shrink-0 whitespace-nowrap px-4 sm:px-6 py-3 text-sm font-medium transition-colors border-b-2 ${activeTab === "standby" ? "border-primary-500 text-primary-400" : "border-transparent text-slate-500 hover:text-slate-300"}`}
          >{t("Espelho")}</button>
        )}
        {canShowBackups && canViewProtectionTab && (
          <button
            onClick={() => setActiveTab("backups")}
            className={`shrink-0 whitespace-nowrap px-4 sm:px-6 py-3 text-sm font-medium transition-colors border-b-2 ${activeTab === "backups" ? "border-primary-500 text-primary-400" : "border-transparent text-slate-500 hover:text-slate-300"}`}
          >{logicalOnly ? t("Backups") : t("Backups & PITR")}</button>
        )}
        {supportsPitr && canViewPitr && (
          <button
            onClick={() => setActiveTab("compliance")}
            className={`shrink-0 whitespace-nowrap px-4 sm:px-6 py-3 text-sm font-medium transition-colors border-b-2 ${activeTab === "compliance" ? "border-primary-500 text-primary-400" : "border-transparent text-slate-500 hover:text-slate-300"}`}
          >{t("Resiliência & Conformidade")}</button>
        )}
        {data?.database?.engine === "postgresql" && canReadData && (
          <button
            onClick={() => setActiveTab("performance")}
            className={`shrink-0 whitespace-nowrap px-4 sm:px-6 py-3 text-sm font-medium transition-colors border-b-2 ${activeTab === "performance" ? "border-primary-500 text-primary-400" : "border-transparent text-slate-500 hover:text-slate-300"}`}
          >{t("Desempenho de Queries")}</button>
        )}
        {(supportsBackup || supportsPitr) && canViewBackups && (
          <button
            onClick={() => setActiveTab("wal_health")}
            className={`shrink-0 whitespace-nowrap px-4 sm:px-6 py-3 text-sm font-medium transition-colors border-b-2 ${activeTab === "wal_health" ? "border-primary-500 text-primary-400" : "border-transparent text-slate-500 hover:text-slate-300"}`}
          >{t("Saúde de {{v0}}", { v0: getEngineLogTerm(data?.database?.engine) })}</button>
        )}
        {supportsDataExplorer && canReadData && (
          <Link
            to={`/databases/${id}/tables`}
            className="border-b-2 border-transparent px-6 py-3 text-sm font-medium text-slate-500 transition-colors hover:text-slate-300"
          >{data?.database?.engine === "mongodb" ? t("Coleções") : t("Tabelas")}</Link>
        )}
      </div>

      {activeTab === "overview" && (
        <div className="space-y-6 animate-fade-in">
          {clusterHostId && (
            <div role="note" className="rounded-xl border border-primary-500/30 bg-primary-500/10 p-4 text-sm text-slate-200">
              {t("Este banco fica dentro do PostgreSQL \"{{v0}}\". Backup físico e PITR valem para o servidor inteiro e vêm dos backups dele.", { v0: db?.clusterDatabaseName ?? "" })}{" "}
              <Link className="font-semibold text-primary-300 underline" to={`/databases/${clusterHostId}`}>{t("Ver proteção de {{v0}}", { v0: db?.clusterDatabaseName ?? "" })}</Link>
            </div>
          )}
          {db && !logicalOnly && !clusterHostId && <EnginePreflightChecklist result={testConnection.data?.databaseInstance?.id === db.id ? testConnection.data.preflight : capabilities?.preflight} engine={db.engine} />}
          {isDelayedStandby && (
            <Card className="border-amber-400/40 bg-amber-500/10">
              <CardContent className="flex gap-3 py-4 text-sm text-amber-100">
                <Timer className="mt-0.5 h-5 w-5 shrink-0 text-amber-300" />
                <div>
                  <p className="font-semibold">{t("Este banco é um espelho com atraso, em modo de recuperação.")}</p>
                  <p className="mt-1 text-amber-100/80">{t("Ele não deve receber escrita. Em um incidente na produção, congele o replay na aba Espelho e só então promova o ponto seguro.")}</p>
                  <button
                    type="button"
                    className="mt-2 text-sm font-semibold text-amber-50 underline underline-offset-4"
                    onClick={() => setActiveTab("standby")}
                  >{t("Abrir ações de emergência")}</button>
                </div>
              </CardContent>
            </Card>
          )}
          {showProvisionForm && (
            <Card className="border-primary-500/40 bg-primary-500/10">
              <CardHeader>
                <CardTitle>{t("Criar Novo Banco de Dados nesta Instância")}</CardTitle>
              </CardHeader>
              <CardContent>
                <form onSubmit={handleProvision} className="space-y-4">
                  <div className="grid gap-4 md:grid-cols-3">
                    <Input
                      label={t("Nome do Banco")}
                      value={provisionForm.name}
                      onChange={(e) =>
                        setProvisionForm({
                          ...provisionForm,
                          name: e.target.value,
                        })
                      }
                      required
                    />
                    <Input
                      label={t("Usuário (Owner)")}
                      value={provisionForm.user}
                      onChange={(e) =>
                        setProvisionForm({
                          ...provisionForm,
                          user: e.target.value,
                        })
                      }
                    />
                    <div className="relative">
                      <Input
                        label={t("Senha")}
                        type="text"
                        value={provisionForm.password}
                        onChange={(e) =>
                          setProvisionForm({
                            ...provisionForm,
                            password: e.target.value,
                          })
                        }
                      />
                      <button
                        type="button"
                        onClick={generatePassword}
                        className="absolute right-2 top-[34px] text-primary-400 hover:text-primary-300"
                        title={t("Gerar Senha")}
                      >
                        <RefreshCw className="h-4 w-4" />
                      </button>
                    </div>
                  </div>
                  <div className="flex gap-2">
                    <Button type="submit" isLoading={createManaged.isPending}>{t("Criar Banco")}</Button>
                    <Button
                      variant="secondary"
                      type="button"
                      onClick={() => setShowProvisionForm(false)}
                    >{t("Cancelar")}</Button>
                  </div>
                </form>
              </CardContent>
            </Card>
          )}
          {provisionResult && (
            <div
              className={`rounded-xl border px-4 py-3 text-sm flex justify-between items-center ${provisionResult.results.db === "exists" ? "border-amber-400/30 bg-amber-500/10 text-amber-200" : "border-primary-400/30 bg-primary-500/10 text-primary-200"}`}
            >
              <div>
                {provisionResult.results.db === "created" ? (
                  <p>{t("Banco")} <strong>{provisionResult.name}</strong> {t("criado com sucesso")}{provisionResult.user
                      ? ` (Owner: ${provisionResult.user})`
                      : ""}
                    .
                  </p>
                ) : (
                  <p>{t("O banco")} <strong>{provisionResult.name}</strong> {t("já existe nesta instância.")}</p>
                )}
                {provisionResult.user &&
                  provisionResult.results.user === "exists" && (
                    <p className="text-xs opacity-80 mt-1">{t("O usuário")} {provisionResult.user} {t("já existia e não foi modificado.")}</p>
                  )}
              </div>
              <Button variant="ghost" onClick={() => setProvisionResult(null)}>{t("Fechar")}</Button>
            </div>
          )}
          {backupPreviewDetail && createPortal(
            <div className="fixed inset-0 z-[100] flex items-center justify-center bg-black/85 p-4">
              <Card className="w-full max-w-2xl border-primary-500/40 shadow-2xl shadow-primary-500/10 bg-slate-900">
                <CardHeader>
                  <CardTitle className="flex items-center gap-2">
                    <Play className="h-5 w-5 text-primary-400" />{t("Confirmar Backup Manual")}</CardTitle>
                </CardHeader>
                <CardContent className="space-y-4">
                  <p className="text-sm text-slate-400">
                    {db?.provider && (db.provider.toLowerCase() === "docker" || db.provider.toLowerCase() === "dockerclone")
                      ? t("O seguinte comando será executado no container através do Docker Agent local para realizar o backup:")
                      : t("O seguinte comando será executado localmente via runtime de backup:")}
                  </p>
                  <p className="text-xs text-slate-500">{t("Modo atual:")} {backupExecutionMode}
                  </p>
                  {(db?.provider && (db.provider.toLowerCase() === "docker" || db.provider.toLowerCase() === "dockerclone") || backupPreviewDetail.sourceContainer) && (
                    <div className="rounded-xl border border-white/10 bg-white/[0.03] p-3 text-xs text-slate-300">
                      <div className="grid gap-2 md:grid-cols-2">
                        <p>
                          <span className="text-slate-500">{t("Container Docker alvo:")}</span>{" "}
                          {backupPreviewDetail.sourceContainer ||
                            t("não definido")}
                        </p>
                        <p>
                          <span className="text-slate-500">{t("Diretório de dados:")}</span>{" "}
                          {backupPreviewDetail.pgDataPath ||
                            t("não definido")}
                        </p>
                        <p>
                          <span className="text-slate-500">{t("Storage:")}</span>{" "}
                          {backupPreviewDetail.storageProvider ||
                            t("não definido")}
                        </p>
                        <p>
                          <span className="text-slate-500">Bucket:</span>{" "}
                          {backupPreviewDetail.storageBucket || t("não definido")}
                        </p>
                        {backupPreviewDetail.storagePrefix && (
                          <p className="md:col-span-2">
                            <span className="text-slate-500">{t("Prefixo:")}</span>{" "}
                            {backupPreviewDetail.storagePrefix}
                          </p>
                        )}
                      </div>
                    </div>
                  )}
                  <pre className="overflow-auto rounded-xl border border-white/10 bg-black/50 p-4 text-xs font-mono text-primary-400">
                    {backupPreviewDetail.command}
                  </pre>
                  <div className="flex gap-2 pt-2">
                    <Button
                      className="flex-1"
                      onClick={() =>
                        id &&
                        createBackup.mutate(id, {
                          onSuccess: (data) => {
                            setBackupPreviewDetail(null);
                            if (data?.jobId) {
                              navigate(`/jobs/${data.jobId}`, { state: { from: `/databases/${id}` } });
                            }
                          },
                          onError: (err: unknown) => toastError(t("Erro ao iniciar backup"), getApiErrorMessage(err)),
                        })
                      }
                      isLoading={createBackup.isPending}
                    >{t("Executar Agora")}</Button>
                    <Button
                      variant="secondary"
                      onClick={() => setBackupPreviewDetail(null)}
                    >{t("Cancelar")}</Button>
                  </div>
                </CardContent>
              </Card>
            </div>,
            document.body
          )}
          {showStorageModal && createPortal(
            <div className="fixed inset-0 z-[100] flex items-center justify-center bg-black/85 p-4">
              <Card className="w-full max-w-md border-primary-500/40 shadow-2xl shadow-primary-500/10 bg-slate-900">
                <CardHeader>
                  <CardTitle className="flex items-center gap-2">
                    <HardDrive className="h-5 w-5 text-primary-400" />{t("Alterar Storage do Banco de Dados")}</CardTitle>
                </CardHeader>
                <CardContent className="space-y-4">
                  <p className="text-sm text-slate-400">{t("Selecione o storage que este banco de dados utilizará para armazenar seus backups e {{v0}} (PITR).", { v0: getEngineLogTerm(db?.engine) })}</p>
                  <div className="space-y-2">
                    <label className="block text-xs font-medium text-slate-400">{t("Storage Disponível")}</label>
                    <select
                      value={selectedStorageId}
                      onChange={(e) => setSelectedStorageId(e.target.value)}
                      className="w-full rounded-lg border border-white/10 bg-slate-950 px-3 py-2 text-sm text-slate-200 focus:border-primary-500 focus:outline-none focus:ring-1 focus:ring-primary-500"
                    >
                      <option value="">{t("Nenhum/Padrão (Sem Storage de Backup)")}</option>
                      {storageConfigs?.map((s) => (
                        <option key={s.id} value={s.id}>
                          {s.name} ({s.provider.toUpperCase()} - {s.bucket})
                        </option>
                      ))}
                    </select>
                  </div>
                  {db?.capabilities?.supportsPitr && (
                    <div className="rounded-xl border border-amber-400/20 bg-amber-500/5 p-3 text-xs text-amber-200">
                      <strong>{t("Aviso:")}</strong> {t("A troca de storage reiniciará as configurações de arquivamento contínuo com as credenciais do novo storage. Certifique-se de que o novo storage está online e configurado adequadamente.")}</div>
                  )}
                  <div className="flex gap-2 pt-2">
                    <Button
                      className="flex-1"
                      onClick={() => {
                        if (!id) return;
                        updateStorage.mutate(
                          {
                            databaseId: id,
                            storageConfigId: selectedStorageId || null,
                          },
                          {
                            onSuccess: () => {
                              success(t("Storage do banco de dados alterado com sucesso!"));
                              setShowStorageModal(false);
                            },
                            onError: (err) => {
                              toastError(getApiErrorMessage(err, t("Erro ao alterar o storage do banco de dados.")));
                            },
                          }
                        );
                      }}
                      isLoading={updateStorage.isPending}
                    >{t("Confirmar Alteração")}</Button>
                    <Button
                      variant="secondary"
                      onClick={() => setShowStorageModal(false)}
                      disabled={updateStorage.isPending}
                    >{t("Cancelar")}</Button>
                  </div>
                </CardContent>
              </Card>
            </div>,
            document.body
          )}
          <div className="grid gap-4 md:grid-cols-5 font-sans">
            <InfoCard
              icon={Database}
              label={publicEndpoint ? t("Host (internet)") : endpoint?.serverOnly ? t("Host (somente na VPS)") : "Host"}
              value={endpoint ? `${endpoint.host}:${endpoint.port}` : "-"}
              copyValue={endpoint ? `${endpoint.host}:${endpoint.port}` : undefined}
            />
            <InfoCard
              icon={Database}
              label={db?.engine === "mongodb" ? t("Database") : db?.engine === "cassandra" ? t("Keyspace") : t("Banco de Dados")}
              value={db?.databaseName || "-"}
              copyValue={db?.databaseName || undefined}
            />
            {!logicalOnly && !clusterHostId && <InfoCard
              icon={History}
              label={t("Status PITR")}
              value={
                <span title={pitr?.message}>
                  <StatusBadge status={pitr?.healthState || "unknown"} />
                </span>
              }
            />}
            <InfoCard
              icon={ShieldCheck}
              label={t("Política")}
              value={
                policy
                  ? `${policy.retentionMode}=${policy.retentionValue}`
                  : t("Sem política")
              }
            />
            <InfoCard
              icon={HardDrive}
              label={t("Storage Vinculado")}
              value={db?.storageConfig?.name || t("Nenhum/Padrão")}
              action={
                <button
                  onClick={() => {
                    setSelectedStorageId(db?.storageConfigId || "");
                    setShowStorageModal(true);
                  }}
                  className="rounded p-1 hover:bg-white/10 text-primary-400 hover:text-primary-300 transition-colors"
                  title={t("Alterar Storage")}
                >
                  <Pencil className="h-4 w-4" />
                </button>
              }
            />
          </div>
          {db && (
            <Card className="border-white/10 bg-slate-950/40">
              <CardContent className="flex flex-col gap-4 py-4 md:flex-row md:items-center md:justify-between">
                <div>
                  <p className="text-xs font-semibold uppercase tracking-[0.2em] text-slate-500">{t("Branch e compute")}</p>
                  <p className="mt-1 text-sm text-slate-300">{t("Papel:")} <span className="font-semibold text-slate-100">{branchRoleLabel}</span> {t("· Perfil:")} <span className="font-semibold text-slate-100">{computeProfileLabel}</span>
                  </p>
                  <p className="mt-1 text-xs text-slate-500">{t("Branches nascem leves para economizar RAM e podem ser promovidas para produção.")}</p>
                </div>
                <div className="flex flex-wrap gap-2">
                  {(["light", "standard", "production"] as const).map((profile) => (
                    <Button
                      key={profile}
                      variant={db.computeProfile === profile ? "primary" : "secondary"}
                      isLoading={updateComputeProfile.isPending}
                      onClick={() => handleUpdateComputeProfile(profile)}
                    >
                      {profile === "production" ? t("Produção") : profile === "standard" ? "Standard" : t("Leve")}
                    </Button>
                  ))}
                  {db.isClone && !db.isDefaultBranch && !isDelayedStandby && (
                    <Button variant="primary" isLoading={promoteBranch.isPending} onClick={handlePromoteBranch}>{t("Promover para principal")}</Button>
                  )}
                </div>
              </CardContent>
            </Card>
          )}
          {maskedConnectionPreview && (
            <Card className="border-primary-500/40 bg-primary-500/10">
              <CardHeader>
                <CardTitle>{db?.isClone ? t("Conexão do Branch") : t("Conexão do Banco de Dados")}</CardTitle>
              </CardHeader>
              <CardContent className="space-y-2">
                <p className="text-sm text-slate-400">
                  {t("Credenciais protegidas no cofre. Use o botão abaixo para copiar a URL autenticada para o")}{" "}
                  {isDelayedStandby ? t("espelho (somente leitura)") : db?.isClone ? t("banco restaurado") : t("banco de dados")}.
                </p>
                <div className="flex flex-col gap-2 sm:flex-row sm:items-center rounded-lg border border-white/10 bg-slate-950/70 px-3 py-2">
                  <code className="min-w-0 flex-1 break-all text-xs text-slate-100">
                    {maskedConnectionPreview}
                  </code>
                  <Button
                    type="button"
                    variant="secondary"
                    onClick={() => handleCopyAuthorizedConnectionUrl("main")}
                    isLoading={revealConnectionString.isPending}
                    data-testid="copy-connection-url-btn"
                  >
                    {connectionCopied === "main" ? (
                      <>
                        <Check className="mr-1.5 h-3.5 w-3.5 text-primary-400" />
                        {t("URL Copiada")}
                      </>
                    ) : (
                      <>
                        <Copy className="mr-1.5 h-3.5 w-3.5" />
                        {t("Copiar URL")}
                      </>
                    )}
                  </Button>
                </div>
                {publicEndpoint && internalEndpoint && (
                  <p className="flex flex-wrap items-center gap-x-2 text-xs text-slate-500">
                    <span>
                      {t("Endereço interno (só dentro do servidor ou por túnel SSH):")}{" "}
                      <code className="text-slate-400">{`${internalEndpoint.host}:${internalEndpoint.port}`}</code>
                    </span>
                    <button
                      type="button"
                      className="text-primary-400 hover:text-primary-300 disabled:opacity-50"
                      onClick={() => handleCopyAuthorizedConnectionUrl("internal")}
                      disabled={revealConnectionString.isPending}
                    >
                      {connectionCopied === "internal" ? t("URL Copiada") : t("Copiar URL interna")}
                    </button>
                  </p>
                )}
                {!publicEndpoint && offersPublicAccess && internalEndpoint?.serverOnly && (
                  <p className="text-xs text-amber-300">
                    {t("Este endereço só funciona dentro do servidor. Para usar em aplicações fora dele, abra o acesso pela internet logo abaixo.")}
                  </p>
                )}
                {connectionCopyLimitation && (
                  <p className="text-xs text-amber-300">
                    {connectionCopyLimitation}
                  </p>
                )}
              </CardContent>
            </Card>
          )}
          {db && offersPublicAccess && (hasFullAccess || db.publicAccessEnabled) && (
            <DatabasePublicAccessPanel key={`${db.publicPort ?? ""}|${db.publicAllowedSources ?? ""}`} db={db} canManage={hasFullAccess} />
          )}
          <div className="flex flex-wrap gap-3">
            {canTestConnection && <Button
              variant="secondary"
              isLoading={testConnection.isPending}
              onClick={handleTestConnection}
            >
              <RefreshCw className="mr-2 h-4 w-4" />{t("Testar Conexão")}</Button>}
            {supportsBackup && canTriggerBackup && !isDelayedStandby && !showsEngineProtection && (
              <Button
                variant="secondary"
                isLoading={backupPreview.isPending}
                onClick={requestBackupPreview}
              >
                <Play className="mr-2 h-4 w-4" />{t("Fazer Backup Agora")}</Button>
            )}
            {supportsRestore && canRestore && !isDelayedStandby && !showsEngineProtection && (
              <Button
                variant="secondary"
                isLoading={validateRestore.isPending}
                onClick={runValidation}
              >
                <ShieldCheck className="mr-2 h-4 w-4" />{t("Validar Restore")}</Button>
            )}
            {hasFullAccess && <Button
              variant="danger"
              isLoading={deleteDb.isPending}
              onClick={handleDeleteDatabase}
            >
              <Trash2 className="mr-2 h-4 w-4" />{t("Excluir Banco")}</Button>}
          </div>
          {validationJobId && (
            <div className="rounded-xl border border-primary-400/30 bg-primary-500/10 px-4 py-3 text-sm font-medium text-primary-200">{t("Restore de validação criado. Abra o wizard de restore para acompanhar novas validações em tempo real.")}</div>
          )}

          {supportsBackup && canViewBackups && !isDelayedStandby && !showsEngineProtection && (
            <Card className="border-white/10 bg-white/[0.02] shadow-xl">
              <CardHeader className="flex flex-row items-center gap-3 border-b border-white/5 pb-4">
                <div className="rounded-xl border border-primary-500/40 bg-primary-500/10 p-2">
                  <SlidersHorizontal className="h-5 w-5 text-primary-400 animate-pulse" />
                </div>
                <div className="flex-1 flex items-center justify-between">
                  <div>
                    <CardTitle className="text-lg">{t("Configuração de Backup & PITR do Banco")}</CardTitle>
                    <p className="text-xs text-slate-500 mt-0.5">{t("Defina de quanto em quanto tempo realizar backups e envie alterações (PITR) para recuperação no tempo.")}</p>
                  </div>
                  {hasFullAccess && !isEditingPolicy && (
                    <Button variant="secondary" size="sm" onClick={() => setIsEditingPolicy(true)}>{t("Editar Configurações")}</Button>
                  )}
                </div>
              </CardHeader>
              <CardContent className="pt-6 font-sans">
                {!isEditingPolicy ? (
                  <div className="grid gap-6 md:grid-cols-3">
                    <div className="space-y-1">
                      <p className="text-xs text-slate-400">{t("Agendamento Completo")}</p>
                      <p className="text-sm font-semibold text-slate-200">{policy?.schedule || t("Não definido")}</p>
                    </div>
                    <div className="space-y-1">
                      <p className="text-xs text-slate-400">{t("Point-in-Time Recovery (PITR)")}</p>
                      <p className="text-sm font-semibold text-slate-200">
                        {policy?.pitrEnabled ? t("Habilitado") : t("Desabilitado")}
                        {policy?.pitrEnabled && <span className="text-slate-500 font-normal"> {t("· RPO máx:")} {policy.walIntervalSeconds}s</span>}
                      </p>
                    </div>
                    <div className="space-y-1">
                      <p className="text-xs text-slate-400">{t("Regra de Retenção")}</p>
                      <p className="text-sm font-semibold text-slate-200">
                        {policy?.retentionMode === "gfs" ? t("GFS: {{v3}} horários, {{v0}} diários, {{v1}} semanais, {{v2}} mensais, {{v4}} anuais", { v0: policy.gfsDaily ?? policy.retentionValue, v1: policy.gfsWeekly ?? 0, v2: policy.gfsMonthly ?? 0, v3: policy.gfsHourly ?? 0, v4: policy.gfsYearly ?? 0 }) : policy?.retentionMode === "days" ? t("Manter por {{v0}} dias", { v0: policy.retentionValue }) : policy?.retentionMode === "hours" ? t("Manter por {{v0}} horas", { v0: policy.retentionValue }) : t("Manter últimos {{v0}} backups", { v0: policy?.retentionValue })}
                      </p>
                    </div>
                  </div>
                ) : (
                <form onSubmit={handleSavePolicy} className="space-y-6 animate-fade-in">
                  <div className="grid gap-6 md:grid-cols-2">
                    
                    {/* Backup Completo */}
                    <div className="space-y-3 rounded-xl border border-white/5 bg-white/[0.01] p-4 hover:border-white/10 transition-colors">
                      <div>
                        <h4 className="text-sm font-semibold text-slate-200">{t("Agendamento do Backup Completo")}</h4>
                        <p className="text-xs text-slate-400 mt-1">{t("Define a frequência com que tiramos fotos completas do seu banco de dados para segurança em lote.")}</p>
                      </div>
                      
                      <div className="space-y-2">
                        <label className="block text-xs font-medium text-slate-400">{t("Intervalo recomendado")}</label>
                        <select
                          value={policySchedulePreset}
                          onChange={(e) => {
                            const val = e.target.value;
                            setPolicySchedulePreset(val);
                            if (val !== "custom") {
                              setPolicySchedule(val);
                            }
                            setIsPolicyDirty(true);
                          }}
                          className="w-full rounded-lg border border-white/10 bg-slate-900 px-3 py-2 text-sm text-slate-200 focus:border-primary-500 focus:outline-none focus:ring-1 focus:ring-primary-500"
                        >
                          <option value="0 2 * * *">{t("Diário (às 02:00 da manhã - Recomendado)")}</option>
                          <option value="0 */12 * * *">{t("A cada 12 horas (Alta movimentação)")}</option>
                          <option value="0 2 * * 0">{t("Semanal (Todo domingo às 02:00)")}</option>
                          <option value="custom">{t("Agendamento Avançado (Expressão Cron)")}</option>
                        </select>
                      </div>

                      {policySchedulePreset === "custom" && (
                        <div className="space-y-2">
                          <label className="block text-xs font-medium text-slate-400">{t("Expressão Cron (5 campos)")}</label>
                          <Input
                            type="text"
                            value={policySchedule}
                            onChange={(e) => {
                              setPolicySchedule(e.target.value);
                              setIsPolicyDirty(true);
                            }}
                            placeholder={t("ex: 0 0 * * * (todo dia à meia-noite)")}
                            required
                          />
                          <p className="text-[10px] text-slate-500">{t("Formato padrão de agendamento cron (Ex: minuto hora dia mês dia-da-semana).")}</p>
                        </div>
                      )}
                    </div>

                    {/* Point-in-Time Recovery (PITR) */}
                    <div className="space-y-3 rounded-xl border border-white/5 bg-white/[0.01] p-4 hover:border-white/10 transition-colors">
                      <div className="flex items-start justify-between gap-4">
                        <div>
                          <h4 className="text-sm font-semibold text-slate-200">{t("Point-in-Time Recovery (PITR)")}</h4>
                          <p className="text-xs text-slate-400 mt-1">{t("Habilita o envio constante de logs de alteração ao Storage para possibilitar recuperar o banco para um segundo exato.")}</p>
                        </div>
                        <input
                          type="checkbox"
                          checked={policyPitrEnabled}
                          onChange={(e) => {
                            setPolicyPitrEnabled(e.target.checked);
                            setIsPolicyDirty(true);
                          }}
                          disabled={!supportsPitr}
                          className="mt-1 h-4.5 w-4.5 cursor-pointer rounded border-white/10 bg-slate-900 text-primary-500 focus:ring-primary-500/50"
                        />
                      </div>

                      {policyPitrEnabled && supportsPitr && (
                        <div className="space-y-3 pt-2 border-t border-white/5 animate-fadeIn">
                          <div className="space-y-2">
                            <label className="block text-xs font-medium text-slate-400">{t("Intervalo máximo de sincronização (RPO)")}</label>
                            <select
                              value={policyWalIntervalPreset}
                              onChange={(e) => {
                                const val = e.target.value;
                                setPolicyWalIntervalPreset(val);
                                if (val !== "custom") {
                                  setPolicyWalInterval(Number(val));
                                }
                                setIsPolicyDirty(true);
                              }}
                              className="w-full rounded-lg border border-white/10 bg-slate-900 px-3 py-2 text-sm text-slate-200 focus:border-primary-500 focus:outline-none focus:ring-1 focus:ring-primary-500"
                            >
                              <option value="300">{t("De 5 em 5 minutos (Super Seguro - Recomendado)")}</option>
                              <option value="600">{t("De 10 em 10 minutos (Seguro / Menos requisições)")}</option>
                              <option value="900">{t("De 15 em 15 minutos")}</option>
                              <option value="1800">{t("De 30 em 30 minutos (Menor consumo de S3)")}</option>
                              <option value="custom">{t("Definir segundos customizados")}</option>
                            </select>
                            <p className="text-[10px] text-slate-500 leading-relaxed">{t("*Se o banco ficar inativo (sem escritas) durante este tempo, o sistema **não enviará** arquivos vazios para poupar seu armazenamento.")}</p>
                          </div>

                          {policyWalIntervalPreset === "custom" && (
                            <div className="space-y-2">
                              <label className="block text-xs font-medium text-slate-400">{t("Tempo em segundos (60s a 86400s)")}</label>
                              <Input
                                type="number"
                                min={30}
                                max={86400}
                                value={policyWalInterval}
                                onChange={(e) => {
                                  setPolicyWalInterval(Number(e.target.value));
                                  setIsPolicyDirty(true);
                                }}
                                required
                              />
                            </div>
                          )}

                          {/* Auto-Healing Toggle */}
                          <div className="flex items-start justify-between gap-4 pt-3 border-t border-white/5">
                            <div className="flex-1">
                              <label className="block text-xs font-semibold text-slate-200">{t("Auto-Healing (Autorrecuperação)")}</label>
                              <p className="text-[10px] text-slate-400 mt-0.5 leading-normal">{t("Disparar automaticamente um novo backup completo de emergência para corrigir a cadeia de PITR caso a validação de restore falhe.")}</p>
                            </div>
                            <input
                              type="checkbox"
                              checked={policyAutoHeal}
                              onChange={(e) => {
                                setPolicyAutoHeal(e.target.checked);
                                setIsPolicyDirty(true);
                              }}
                              className="mt-0.5 h-4.5 w-4.5 cursor-pointer rounded border-white/10 bg-slate-900 text-primary-500 focus:ring-primary-500/50"
                            />
                          </div>
                        </div>
                      )}
                      
                      {!supportsPitr && (
                        <p className="text-xs text-amber-300/90 bg-amber-500/10 border border-amber-500/20 rounded-lg p-2.5 mt-2">{t("Esta engine de banco de dados não suporta Point-in-Time Recovery no momento.")}</p>
                      )}
                    </div>

                    {/* Política de Retenção */}
                    <div className="space-y-3 rounded-xl border border-white/5 bg-white/[0.01] p-4 hover:border-white/10 transition-colors md:col-span-2">
                      <div>
                        <h4 className="text-sm font-semibold text-slate-200">{t("Regra de Limpeza de Armazenamento")}</h4>
                        <p className="text-xs text-slate-400 mt-1">{t("Define quando descartar backups antigos para não estourar o limite de espaço do seu storage.")}</p>
                      </div>

                      <div className="grid gap-4 md:grid-cols-2 pt-2">
                        <div className="space-y-2">
                          <label className="block text-xs font-medium text-slate-400">{t("Modo de limpeza")}</label>
                          <select
                            value={policyRetentionMode}
                            onChange={(e) => {
                              setPolicyRetentionMode(e.target.value as "days" | "count" | "hours" | "gfs");
                              setIsPolicyDirty(true);
                            }}
                            className="w-full rounded-lg border border-white/10 bg-slate-900 px-3 py-2 text-sm text-slate-200 focus:border-primary-500 focus:outline-none focus:ring-1 focus:ring-primary-500"
                          >
                            <option value="days">{t("Por dias")}</option>
                            <option value="hours">{t("Por horas")}</option>
                            <option value="count">{t("Por quantidade de backups")}</option>
                            <option value="gfs">{t("Retenção GFS")}</option>
                          </select>
                        </div>

                        <div className="space-y-2">
                          <label htmlFor="policy-retention-value" className="block text-xs font-medium text-slate-400">
                            {policyRetentionMode === "gfs" ? t("Diários: últimos dias com PITR contínuo") : policyRetentionMode === "days" ? t("Manter por quantos dias?") : policyRetentionMode === "hours" ? t("Manter por quantas horas?") : t("Manter quantos backups?")}
                          </label>
                          <Input
                            id="policy-retention-value"
                            type="number"
                            min={1}
                            max={undefined}
                            value={policyRetentionValue}
                            onChange={(e) => {
                              setPolicyRetentionValue(Number(e.target.value));
                              setIsPolicyDirty(true);
                            }}
                            required
                          />
                          <Input type="number" min={1} label={t("Limite por backup (MiB)")} value={maxBackupMiB}
                            onChange={e => { setMaxBackupMiB(e.target.value); setIsPolicyDirty(true); }} />
                          <p className="mt-1 text-xs text-slate-400">{t("Vazio não limita. Acima deste tamanho, a expiração fica suspensa e o alerta indica o backup e como retomar.")}</p>
                          {policyRetentionMode !== "gfs" && <p className="mt-1 text-xs text-slate-400">{t("Backups mais antigos que o valor definido serão deletados automaticamente.")}</p>}
                          {policyRetentionMode === "gfs" && (
                            <div className="grid grid-cols-2 gap-3 pt-2">
                              <Input type="number" min={0} max={52} label={t("Semanais")} value={policyGfsWeekly} showOptionalLabel={false}
                                onChange={(e) => { setPolicyGfsWeekly(Number(e.target.value)); setIsPolicyDirty(true); }} />
                              <Input type="number" min={0} max={36} label={t("Mensais")} value={policyGfsMonthly} showOptionalLabel={false}
                                onChange={(e) => { setPolicyGfsMonthly(Number(e.target.value)); setIsPolicyDirty(true); }} />
                              <Input type="number" min={0} max={168} label={t("Horários")} value={policyGfsHourly} showOptionalLabel={false}
                                onChange={(e) => { setPolicyGfsHourly(Number(e.target.value)); setIsPolicyDirty(true); }} />
                              <Input type="number" min={0} max={10} label={t("Anuais")} value={policyGfsYearly} showOptionalLabel={false}
                                onChange={(e) => { setPolicyGfsYearly(Number(e.target.value)); setIsPolicyDirty(true); }} />
                              <p className="col-span-2 text-xs text-slate-400">{t("Os diários mantêm o PITR contínuo. Horários, semanais, mensais e anuais guardam o backup mais recente de cada período, só até o ponto do backup.")}</p>
                            </div>
                          )}
                        </div>
                      </div>
                    </div>
                  </div>

                  <div className="flex justify-end gap-3 border-t border-white/5 pt-4">
                    <Button
                      variant="ghost"
                      type="button"
                      onClick={() => {
                        setIsEditingPolicy(false);
                        setIsPolicyDirty(false);
                      }}
                    >{t("Cancelar")}</Button>
                    <Button
                      type="submit"
                      disabled={!isPolicyDirty}
                      isLoading={savePolicy.isPending}
                      className="bg-primary-500 hover:bg-primary-600 text-white font-medium shadow-lg hover:shadow-primary-500/25 transition-all"
                    >{t("Salvar Configurações")}</Button>
                  </div>
                </form>
                )}
              </CardContent>
            </Card>
          )}

          <Suspense
            fallback={
              <div className="grid gap-6 lg:grid-cols-3">
                <div className="h-56 animate-pulse rounded-2xl border border-white/10 bg-white/[0.04]" />
                <div className="h-56 animate-pulse rounded-2xl border border-white/10 bg-white/[0.04]" />
                <div className="h-56 animate-pulse rounded-2xl border border-white/10 bg-white/[0.04]" />
              </div>
            }
          >
            <div className="grid gap-6 lg:grid-cols-3">
              <MetricChart
                title={t("Conexões")}
                description={t("Sessões conectadas à instância. Crescimento contínuo pode indicar pool de conexões saturado ou conexões não encerradas.")}
                data={chartData}
                dataKey="connections"
                color="#60a5fa"
              />
              <MetricChart
                title={t("Tamanho (MB)")}
                description={t("Tamanho atual do banco de dados. Acompanhe a tendência para planejar capacidade e retenção.")}
                data={chartData}
                dataKey="sizeMb"
                color="#2C00FA"
              />
              <MetricChart
                title={t("Storage Arquivado (MB)")}
                description={t("Volume de backups e logs arquivados já enviado ao storage. Ajuda a acompanhar consumo e crescimento da retenção.")}
                data={chartData}
                dataKey="archivedStorageMb"
                color="#5d46ff"
              />
              <>
                  <MetricChart
                    title={t("Cache Hit Ratio (%)")}
                    description={t("Percentual de leituras atendidas pela memória do banco de dados. Quanto mais alto, menor a necessidade de leitura em disco.")}
                    data={chartData}
                    dataKey="cacheHitRatio"
                    color="#10b981"
                  />
                  <MetricChart
                    title={t("Deadlocks (Total)")}
                    description={t("Conflitos circulares entre transações. O banco cancela uma delas; valores crescentes merecem análise de locks e da ordem das consultas.")}
                    data={chartData}
                    dataKey="deadlocks"
                    color="#ef4444"
                  />
                  <MetricChart
                    title={t("Transações Longas (>1m)")}
                    description={t("Transações abertas por mais de um minuto. Podem reter locks, aumentar o volume de {{v0}} e degradar o desempenho.", { v0: getEngineLogTerm(db?.engine) })}
                    data={chartData}
                    dataKey="longRunningTxCount"
                    color="#f59e0b"
                  />
                  <MetricChart
                    title={t("Idle in Transaction")}
                    description={t("Transações abertas sem executar consulta. Elas ainda podem reter locks e snapshots, portanto não devem permanecer assim por muito tempo.")}
                    data={chartData}
                    dataKey="idleInTxCount"
                    color="#f43f5e"
                  />
                  <MetricChart
                    title={t("Temp Files (MB)")}
                    description={t("Dados temporários gravados em disco para sort e hash. Crescimento pode indicar consultas pesadas ou memória de trabalho insuficiente.")}
                    data={chartData}
                    dataKey="tempFilesMb"
                    color="#64748b"
                  />
              </>
            </div>
          </Suspense>
        </div>
      )}

      {activeTab === "backups" && canShowBackups && (
        <div className="space-y-6">
          {showsEngineProtection && canViewPitr && (
            <Card>
              <CardHeader><CardTitle>{engineLog === "commitlog" ? t("Snapshots e commitlog") : engineLog === "oplog" ? t("Snapshots e oplog") : t("Snapshots e binlog")}</CardTitle></CardHeader>
              <CardContent className="space-y-3">
                <p>{chainLabel}</p>
                <p>{pitr?.message ?? t("Cobertura ainda não confirmada")}</p>
                {pitr?.engineProtection?.snapshotId && <p>{t("Snapshot verificado")}: {pitr.engineProtection.snapshotId} · {formatDate(pitr.engineProtection.snapshotCompletedAtUtc!)}</p>}
                {pitr?.engineProtection?.collectionId && <p>{t("Coleta")}: {pitr.engineProtection.collectionId}</p>}
                {pitr?.engineProtection?.collectionSnapshotId && <p>{t("Snapshot base da coleta")}: {pitr.engineProtection.collectionSnapshotId}</p>}
                {db?.engine === "cassandra" && pitr?.engineProtection?.code && <p>{cassandraErrorMessage(pitr.engineProtection.code)} <code>{pitr.engineProtection.code}</code></p>}
                {pitr?.earliestRestorableTime && pitr.latestRestorableTime && <p>
                  {engineLog === "commitlog"
                    ? t("Janela selada: após {{start}} e até {{end}} (inclusive).", { start: formatDate(pitr.earliestRestorableTime), end: formatDate(pitr.latestRestorableTime) })
                    : t("Janela de PITR: após {{start}} e até {{end}}; corte exclusivo.", { start: formatDate(pitr.earliestRestorableTime), end: formatDate(pitr.latestRestorableTime) })}
                </p>}
                {pitr?.engineProtection?.previousWindows?.map(w => <p key={w.collectionId}>
                  {t("Cadeia anterior: após {{v0}} e até {{v1}}; corte exclusivo", { v0: formatDate(w.startUtc), v1: formatDate(w.endUtc) })}
                </p>)}
                {timeline?.events?.map(event => <p key={event.id}>{event.label} · {formatDate(event.at)}</p>)}
              </CardContent>
            </Card>
          )}
          {showsEngineProtection && canViewPitr && id && <NativeVerificationPanel databaseId={id} canManage={hasFullAccess} />}
          {logicalOnly && id && <LogicalBackupsPanel databaseId={id} canManage={hasFullAccess} />}
          {supportsPitr && !showsEngineProtection && canViewPitr && (
            <Card>
              <CardHeader>
                <CardTitle>{t("Timeline PITR")}</CardTitle>
              </CardHeader>
              <CardContent>
                {!timeline?.events?.length ? (
                  <p className="text-slate-500">{t("Sem backups full para compor timeline.")}</p>
                ) : (
                  <PitTimeline timeline={timeline} databaseId={id!} />
                )}
              </CardContent>
            </Card>
          )}
          {supportsBackup && !showsEngineProtection && canViewBackups && (
            <Card>
              <CardHeader>
                <CardTitle>Backups</CardTitle>
              </CardHeader>
              <CardContent>
                {!backups?.items?.length ? (
                  <p className="text-slate-500">{t("Nenhum backup ainda.")}</p>
                ) : (
                  <div className="space-y-2">
                    {backups.items.map((backup) => (
                      <div
                        key={backup.id}
                        className="flex items-center justify-between gap-4 rounded-xl border border-white/10 bg-white/[0.03] px-4 py-3"
                      >
                        <div>
                          <p className="font-medium text-slate-100">
                            {backup.backupName}
                          </p>
                          <p className="mt-1 text-xs text-slate-500">
                            {backup.type} · {formatDate(backup.createdAt)} ·{" "}
                            {formatBytes(backup.sizeBytes)}
                          </p>
                          {backup.type === "full" && (
                            <p className={`mt-1 text-xs ${
                              backup.integrityState === "valid" ? "text-emerald-300" :
                              backup.integrityState === "failed" ? "text-red-300" : "text-amber-300"
                            }`}>
                              {backup.integrityState === "valid"
                                ? t('Integridade confirmada ({{count}} artefatos)', { count: backup.artifactCount ?? 0 })
                                : backup.integrityState === "failed"
                                  ? t('Integridade falhou: {{diagnostic}}', { diagnostic: backup.integrityError ?? t("evidência inválida") })
                                  : backup.integrityState === "stale"
                                    ? t("Verificação de integridade vencida")
                                    : t("Aguardando verificação de integridade")}
                              {backup.replicaVerifiedAt ? t(" · Réplica confirmada em {{v0}}", { v0: formatDate(backup.replicaVerifiedAt) }) : t(" · Réplica sem confirmação atual")}
                            </p>
                          )}
                        </div>
                        <div className="flex items-center gap-2">
                          <Link
                            to={`/jobs/${backup.id}`}
                            state={{ from: jobReturnPath }}
                            className="text-xs font-medium text-primary-300 hover:text-primary-200"
                          >{t("Detalhes")}</Link>
                          <StatusBadge status={backup.status} />
                          {hasFullAccess && backup.status.toLowerCase() === "pending" && (
                            <Button
                              variant="ghost"
                              className="px-2 text-red-300 hover:bg-red-500/10 hover:text-red-200"
                              isLoading={deletePendingBackup.isPending}
                              onClick={() => handleDeletePendingBackup(backup)}
                              title={t("Excluir backup pendente")}
                            >
                              <Trash2 className="h-4 w-4" />
                            </Button>
                          )}
                        </div>
                      </div>
                    ))}
                  </div>
                )}
              </CardContent>
            </Card>
          )}
        </div>
      )}

      {activeTab === "compliance" && supportsPitr && canViewPitr && (
        <Suspense fallback={
          <div className="flex flex-col items-center justify-center py-20 space-y-4">
            <RefreshCw className="h-8 w-8 animate-spin text-primary-400" />
            <p className="text-sm text-slate-400">{t("Carregando auditoria de resiliência...")}</p>
          </div>
        }>
          <ComplianceTab databaseId={id!} engine={db?.engine} />
        </Suspense>
      )}

      {activeTab === "performance" && canReadData && (
        <QueryPerformanceTab databaseId={id!} />
      )}

      {activeTab === "wal_health" && !logicalOnly && canViewBackups && (
        <WalHealthTab databaseId={id!} engine={db?.engine} />
      )}

      {activeTab === "standby" && supportsDelayedStandby && id && db && (
        <div className="animate-fade-in">
          <DelayedStandbyPanel
            databaseId={id}
            databaseName={db.name}
            isStandby={isDelayedStandby}
            canManage={canManageStandby}
            canPromote={canPromoteStandby}
          />
        </div>
      )}
    </div>
  );
}

function CopyButton({ text, onCopied }: { text: string; onCopied?: () => void }) {
  const [copied, setCopied] = useState(false);

  const handleCopy = async (e: React.MouseEvent) => {
    e.stopPropagation();
    const copiedToClipboard = await copyTextToClipboard(text);
    if (!copiedToClipboard) return;

    onCopied?.();
    setCopied(true);
    setTimeout(() => setCopied(false), 2000);
  };

  return (
    <button
      onClick={handleCopy}
      type="button"
      className="text-slate-500 hover:text-primary-400 transition-colors ml-1.5 p-0.5 rounded hover:bg-white/5 inline-flex items-center"
      title={t("Copiar para área de transferência")}
    >
      {copied ? (
        <Check className="h-3 w-3 text-primary-400" />
      ) : (
        <Copy className="h-3 w-3" />
      )}
    </button>
  );
}

async function copyTextToClipboard(text: string) {
  try {
    if (navigator.clipboard?.writeText) {
      await navigator.clipboard.writeText(text);
      return true;
    }
  } catch {
    // Continue with the legacy fallback below for HTTP/insecure contexts.
  }

  try {
    const textArea = document.createElement("textarea");
    textArea.value = text;
    textArea.setAttribute("readonly", "");
    textArea.style.position = "fixed";
    textArea.style.left = "-9999px";
    document.body.appendChild(textArea);
    textArea.select();

    try {
      return document.execCommand("copy");
    } finally {
      document.body.removeChild(textArea);
    }
  } catch {
    return false;
  }
}

function InfoCard({
  icon: Icon,
  label,
  value,
  copyValue,
  action,
}: {
  icon: LucideIcon;
  label: string;
  value: React.ReactNode;
  copyValue?: string;
  action?: React.ReactNode;
}) {
  return (
    <Card>
      <CardContent className="py-5 font-sans">
        <div className="flex items-center gap-3">
          <div className="rounded-xl border border-primary-500/40 bg-primary-500/10 p-2">
            <Icon className="h-5 w-5 text-primary-400" />
          </div>
          <div className="flex-1 min-w-0">
            <p className="text-sm text-slate-400">{label}</p>
            <div className="font-semibold text-slate-100 flex items-center justify-between gap-1">
              <div className="flex items-center gap-1 min-w-0">
                <span className="truncate">{value}</span>
                {copyValue && <CopyButton text={copyValue} />}
              </div>
              {action}
            </div>
          </div>
        </div>
      </CardContent>
    </Card>
  );
}

function PitTimeline({
  timeline,
  databaseId,
}: {
  timeline: PitrTimelineData;
  databaseId: string;
}) {
  return (
    <div className="space-y-4">
      {timeline.window && (
        <div className="rounded-full border border-primary-400/30 bg-primary-500/10 px-4 py-2 text-sm text-primary-200 font-sans">{t("Intervalo estimado (não comprova recuperação):")} {formatDate(timeline.window.startsAt)} {t("até")}{" "}
          {formatDate(timeline.window.endsAt)}
        </div>
      )}
      <div className="relative flex gap-3 overflow-x-auto pb-2">
        {timeline.events.map((event) => (
          <Link
            key={event.id}
            to={`/databases/${databaseId}/restore?point=${encodeURIComponent(event.at)}`}
            className="min-w-48 rounded-xl border border-white/10 bg-white/[0.04] p-3 shadow-sm hover:border-primary-500/50 hover:bg-white/[0.07] transition-all cursor-pointer block font-sans"
            title={t("Clique para restaurar a partir deste backup")}
          >
            <p className="text-xs font-bold uppercase tracking-wider text-primary-400 flex items-center gap-1.5">
              <History className="h-3.5 w-3.5 text-primary-400" />
              {event.label}
            </p>
            <p className="text-2xs text-slate-400 mt-1">
              {formatDate(event.at)}
            </p>
            <span className="text-[10px] text-primary-300 hover:text-primary-200 font-medium block mt-3">
              {t('Restaurar aqui →')}
            </span>
          </Link>
        ))}
      </div>
      {!!timeline.gaps?.length && (
        <div className="rounded-xl border border-amber-400/30 bg-amber-500/10 p-3 text-sm text-amber-200 font-sans">
          {timeline.gaps.length} {t("gap(s) maiores que 24h detectados.")}</div>
      )}
    </div>
  );
}
