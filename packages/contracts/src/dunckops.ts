import type { ID, ISODateString } from './common';

export interface EngineCapabilities {
  preflight?: EnginePreflightResult | null;
  supportsLogicalBackup: boolean;
  supportsPhysicalBackup: boolean;
  supportsIncrementalBackup: boolean;
  supportsPitr: boolean;
  supportsCloneRestore: boolean;
  supportsSchemaBrowser: boolean;
  supportsSqlClient: boolean;
  requiresReplicaSet: boolean;
  requiresWalArchive: boolean;
  requiresBinlog: boolean;
  requiresCommitlogArchive: boolean;
  notes: string[];
}

export interface EnginePreflightCheck {
  code: string;
  severity: 'blocking' | 'warning' | 'info';
  passed: boolean;
  title: string;
  message: string;
  remediation: string;
}

export interface EnginePreflightResult {
  success: boolean;
  errorCode: string | null;
  message: string;
  supportsPitr: boolean;
  checks: EnginePreflightCheck[];
}

export interface DatabaseConnectionDiagnosticRequest {
  engine: 'postgresql' | 'mysql' | 'mariadb' | 'mongodb' | 'cassandra';
  host: string;
  port: number;
  databaseName: string;
  username: string;
  password: string;
  tlsMode: 'verify-full' | 'required' | 'disabled';
  authenticationSource?: string | null;
}

export interface DatabaseConnectionDiagnosticResponse {
  success: boolean;
  errorCode: string | null;
  message: string;
  engine: DatabaseConnectionDiagnosticRequest['engine'];
  capabilities: EngineCapabilities;
  preflight?: EnginePreflightResult | null;
}

export interface DatabaseInstance {
  id: ID;
  projectId: ID;
  serverId: ID | null;
  name: string;
  engine: string;
  version: string | null;
  copyCompleted?: boolean | null;
  sourceVersion?: string | null;
  targetVersion?: string | null;
  copyProof?: DatabaseCopyProof | null;
  host: string;
  port: number;
  // Host-side published endpoint of a managed container; loopback means reachable only on the server.
  publishedBindAddress?: string | null;
  publishedPort?: number | null;
  // Internet access through the agent's proxy: port on the server's public address; allowed sources (null = any).
  publicAccessEnabled?: boolean;
  publicPort?: number | null;
  publicAllowedSources?: string | null;
  databaseName: string;
  status: string;
  provider: string;
  storageConfigId: ID | null;
  isClone: boolean;
  isTemporary: boolean;
  clonedFromId: ID | null;
  lineageRootId: ID | null;
  isDefaultBranch: boolean;
  isProtectedBranch: boolean;
  branchRole: 'primary' | 'branch' | 'backup' | string;
  computeProfile: 'light' | 'standard' | 'production' | string;
  promotedFromId: ID | null;
  promotedAt: ISODateString | null;
  createdAt: ISODateString;
  updatedAt: ISODateString | null;
  project?: { id?: ID; name?: string } | null;
  storageConfig?: { id: ID; name: string; provider: string; status: string } | null;
  capabilities?: EngineCapabilities | null;
  connectionString?: string | null;
  backupEncryptionEnabled?: boolean;
  applyDelaySeconds?: number | null;
  replayPaused?: boolean;
  replayPausedAt?: ISODateString | null;
  protectionJobId?: ID | null;
  protectionPhase?: string | null;
  protectionNextAttemptAtUtc?: string | null;
  /** Database inside a DunckOps PostgreSQL: backups and PITR come from that server database. */
  clusterDatabaseId?: string | null;
  clusterDatabaseName?: string | null;
}

export type DelayedStandbyLiveStatus = 'replaying' | 'paused' | 'unavailable' | 'promoted' | string;
export interface ProvisioningConsent {
  nativeProtectionIoAccepted?: boolean;
}

export interface EngineProvisioningCapability {
  versions?: string[];
  emptyProvisioning: boolean;
  logicalCopy: boolean;
  reason?: string | null;
  operatorTlsPolicyRequired?: boolean;
  productionReady?: boolean;
  /** Engine images the agent could not find while image pulls are disabled (offline installs). */
  missingImages?: string[];
  imagePullAllowed?: boolean;
}

export interface DatabaseCopyProof {
  format: string;
  exportToolVersion: string;
  importToolVersion: string;
  dumpSha256: string;
  transferredBytes: number;
  encoding: string;
  collation: string;
  tableCount: number;
}

export type ProvisioningCapabilities = Partial<Record<string, EngineProvisioningCapability>>;
export type CreateDatabaseResult = DatabaseInstance | { restoreJobId: ID } | { jobId: ID };

export interface DelayedStandbyItem {
  databaseId: ID;
  name: string;
  applyDelaySeconds: number;
  replayPaused: boolean;
  replayPausedAt: ISODateString | null;
  inRecovery: boolean;
  lastReplayAt: ISODateString | null;
  replayLsn: string | null;
  lagSeconds: number | null;
  configuredDelay: string | null;
  status: DelayedStandbyLiveStatus;
  connectionString?: string | null;
}

export interface DelayedStandbyStatus {
  primaryDatabaseId: ID;
  items: DelayedStandbyItem[];
}

export interface DelayedStandbyActionResult {
  success: boolean;
  message: string;
}

export interface CreateDelayedStandbyResult {
  restoreJobId: ID;
  message: string;
}

export interface Backup {
  id: ID;
  databaseInstanceId: ID;
  storageConfigId: ID | null;
  backupName: string;
  type: string;
  walFileName: string | null;
  storagePath: string | null;
  sizeBytes: number | null;
  status: string;
  startedAt: ISODateString | null;
  completedAt: ISODateString | null;
  createdAt: ISODateString;
  integrityState: 'unknown' | 'valid' | 'stale' | 'failed';
  artifactCount: number | null;
  integrityVerifiedAt: ISODateString | null;
  integrityCheckedAt: ISODateString | null;
  integrityError: string | null;
  replicaVerifiedAt: ISODateString | null;
  replicationError: string | null;
  manifestSha256?: string | null;
}

export interface StorageConfig {
  id: ID;
  companyId: ID;
  projectId: ID;
  name: string;
  provider: 'r2' | 's3' | 'minio' | 'custom_s3' | 'azure' | 'sftp' | 'local';
  endpoint: string;
  bucket: string;
  region: string | null;
  prefix: string | null;
  accessKeyId: string;
  secretAccessKey: string;
  status: string;
  lastTestedAt: ISODateString | null;
  createdAt: ISODateString;
  updatedAt: ISODateString | null;
  replicationStorageConfigId: ID | null;
  hostKeyFingerprint?: string | null;
}

export interface Server {
  id: ID;
  name: string;
  host: string;
  sshPort: number;
  sshUser: string;
  status: 'healthy' | 'warning' | 'critical' | 'unknown' | 'unreachable';
  lastSeenAt: ISODateString | null;
  metadata?: string | null;
  walgVersion?: string | null;
  preparedAt?: ISODateString | null;
  pgDataPath?: string | null;
  preparationStatus?: string | null;
  bootstrapState?: 'reserved' | 'executing' | 'verifying' | 'outcome_unknown' | 'reconciliation_required' | 'completed' | null;
  bootstrapOperationId?: ID | null;
  agentState?: 'active' | 'pending' | null;
  createdAt: ISODateString;
  updatedAt?: ISODateString | null;
}

export interface DockerContainer {
  id: ID;
  name: string;
  image: string;
  ports: string;
  ipAddress: string | null;
}

export interface Alert {
  id: ID;
  type: string;
  severity: string;
  message: string;
  resourceType: string;
  resourceId: ID | string;
  acknowledgedAt: ISODateString | null;
  resolvedAt: ISODateString | null;
  resolutionReason: string | null;
  createdAt: ISODateString;
}

export interface MetricSnapshot {
  id: ID;
  connections: number;
  databaseSizeBytes: number;
  archivedWalCount: number;
  archivedWalBytes: number;
  failedWalCount: number;
  lastArchivedAt: ISODateString | null;
  collectedAt: ISODateString;
  cacheHitRatio?: number | null;
  deadlocks?: number | null;
  longRunningTxCount?: number | null;
  idleInTxCount?: number | null;
  tempFilesBytes?: number | null;
}

export type PitrHealthState = 'Healthy' | 'Degraded' | 'Unknown' | 'Compromised' | 'Disabled';

export interface EnginePitrEvidence {
  collectionSnapshotId: ID | null;
  collectionSnapshotCompletedAtUtc: ISODateString | null;
  snapshotId: ID | null;
  snapshotCompletedAtUtc: ISODateString | null;
  collectionId: ID | null;
  chainState: string;
  code: string | null;
  coverageEndUtc: ISODateString | null;
  sealedSegmentCount: number;
  protectionPhase: string | null;
  /** Earlier terminated binlog chains that are still restorable (exclusive cut). */
  previousWindows?: EnginePitrWindow[] | null;
}

export interface EnginePitrWindow {
  collectionId: ID;
  snapshotId: ID;
  startUtc: ISODateString;
  endUtc: ISODateString;
}

export interface PitrStatus {
  engineProtection?: EnginePitrEvidence | null;
  pitrEnabled: boolean;
  status: string;
  healthState: PitrHealthState;
  earliestRestorableTime: ISODateString | null;
  latestRestorableTime: ISODateString | null;
  hasPhysicalBackup: boolean;
  hasArchivedWal: boolean;
  hasIntegrityGaps: boolean;
  archiveModeEnabled: boolean;
  archiveCommandConfigured: boolean;
  confirmedWalCount: number;
  lastChecksumVerifiedAt: ISODateString | null;
  lastReplicaVerifiedAt: ISODateString | null;
  rpoTargetSeconds: number | null;
  rpoObservedSeconds: number | null;
  rpoCompliant: boolean | null;
  lastMetricCollectedAt: ISODateString | null;
  metricStale: boolean;
  failedWalDelta: number;
  gapCount: number;
  lastValidationStatus: string | null;
  lastValidatedAt: ISODateString | null;
  lastValidationRtoSeconds: number | null;
  healthReasons: string[];
  message: string;
}

export interface ReplicationHealth {
  configured: boolean;
  primaryStorageName: string | null;
  replicaStorageName: string | null;
  lastReplicaVerifiedAt: ISODateString | null;
  lagSeconds: number | null;
  pendingArtifactCount: number;
  failedArtifactCount: number;
  state: 'healthy' | 'warning' | 'critical' | 'not_configured';
  latestError: string | null;
}

export interface HostMetricSnapshot {
  id: ID;
  cpuUsage: number;
  memoryTotal: number;
  memoryUsed: number;
  memoryFree: number;
  diskTotal: number;
  diskUsed: number;
  diskFree: number;
  collectedAt: ISODateString;
}

export interface BackupPolicy {
  id: ID;
  companyId: ID;
  projectId: ID | null;
  databaseInstanceId: ID | null;
  schedule: string;
  retentionMode: 'count' | 'days' | 'hours' | 'gfs';
  retentionValue: number;
  pitrEnabled: boolean;
  walIntervalSeconds: number;
  autoHealOnValidationFailure: boolean;
  createdAt: ISODateString;
  updatedAt: ISODateString | null;
  gfsDaily?: number | null;
  gfsWeekly?: number | null;
  gfsMonthly?: number | null;
  gfsHourly?: number | null;
  gfsYearly?: number | null;
  maxBackupMiB?: number | null;
}

export interface DashboardDatabaseSummary {
  id: ID;
  name: string;
  engine?: string;
  risk: string;
  project?: { id?: ID; name?: string } | null;
  latestMetric?: { databaseSizeBytes?: string | number | null } | null;
  latestBackup?: { createdAt?: ISODateString | null; durationMs?: number | null } | null;
  rpoStats?: { rpoMinutes?: number | null; lastWalTime?: ISODateString | null; targetSeconds?: number | null } | null;
  pitrHealth?: { state?: PitrHealthState; confirmedWalCount?: number; lastChecksumVerifiedAt?: ISODateString | null } | null;
}

export interface DashboardSummary {
  databaseCount: number;
  criticalDatabaseCount: number;
  warningDatabaseCount: number;
  pendingAlertCount: number;
}

export interface DashboardJobMetric {
  type: 'backup' | 'restore' | 'validation' | string;
  completedCount: number;
  failedCount: number;
  runningCount: number;
  averageDurationSeconds: number;
  lastDurationSeconds: number | null;
}

export interface DashboardFailureChartPoint {
  type: string;
  count: number;
}

export interface DashboardChartPoint {
  time: string;
  value: number;
}

export interface DashboardData {
  summary: DashboardSummary;
  databases: DashboardDatabaseSummary[];
  criticalAlerts: Alert[];
  jobMetrics: DashboardJobMetric[];
  failureBreakdown: DashboardFailureChartPoint[];
  storageHistory: DashboardChartPoint[];
  connectionHistory: DashboardChartPoint[];
  backupHistory: DashboardChartPoint[];
}

export interface OperationalOnboardingSummary {
  hasProjects: boolean;
  hasStorage: boolean;
  hasDatabases: boolean;
  hasPolicies: boolean;
  hasCompletedBackup: boolean;
  hasValidationRestore: boolean;
  projectCount: number;
  storageCount: number;
  databaseCount: number;
  policyCount: number;
}

export interface LocalDependencyStatus {
  status: 'healthy' | 'unhealthy' | 'disabled' | string;
  message: string;
}

export interface LocalEnvironmentStatus {
  enabled: boolean;
  ready: boolean;
  dockerAgent: LocalDependencyStatus;
  backupRuntime: LocalDependencyStatus;
  minio: LocalDependencyStatus;
  postgresDemo: LocalDependencyStatus;
}

export interface UseLocalDemoEnvironmentResult {
  projectId: ID;
  storageConfigId: ID;
  databaseInstanceId: ID;
  createdProject: boolean;
  createdStorage: boolean;
  createdDatabase: boolean;
  environment: LocalEnvironmentStatus;
}

export interface PitrTimelineEvent {
  id: ID;
  label: string;
  at: ISODateString;
  type?: string;
}

export interface PitrTimelineData {
  window?: { startsAt: ISODateString; endsAt: ISODateString } | null;
  events: PitrTimelineEvent[];
  gaps?: unknown[];
}

export interface JobListItem {
  type: 'backup' | 'restore' | 'validation_restore' | 'httpwebhook' | 'customscript' | string;
  job: {
    id: ID;
    status: string;
    createdAt: ISODateString;
    startedAt?: ISODateString | null;
    completedAt?: ISODateString | null;
    durationMs?: number | null;
    errorMessage?: string | null;
    attempts?: number;
    databaseInstance?: { id: ID; name: string; projectId?: ID | null };
    sourceDatabase?: { id: ID; name: string; projectId?: ID | null };
    targetDatabase?: { id: ID; name: string; host?: string; port?: number; databaseName?: string; connectionString?: string | null } | null;
    backupName?: string;
    restorePoint?: ISODateString;
    executionMode: 'managed_runtime' | 'local' | 'ssh';
    payloadJson?: string | null;
    resultJson?: string | null;
    queueName?: string | null;
    isControllable?: boolean;
    logEvents?: Array<{ id: ID; logLevel: string; message: string; metadataJson?: string | null; createdAt: ISODateString }> | null;
  };
}

export interface RestoreJob {
  id: ID;
  sourceDatabaseId: ID;
  targetDatabaseId: ID | null;
  restorePoint: ISODateString;
  status: string;
  requestedBy: ID | null;
  errorMessage?: string | null;
  createdAt: ISODateString;
  startedAt: ISODateString | null;
  completedAt: ISODateString | null;
  sourceDatabase?: { id: ID; name: string };
  targetDatabase?: { id: ID; name: string; host?: string; port?: number; databaseName?: string; connectionString?: string | null };
}
