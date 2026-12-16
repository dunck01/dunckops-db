export interface RemotePostgresProvision {
  id: string;
  projectId: string;
  name: string;
  state: 'reserved' | 'dispatching' | 'ready' | 'reconciliation_required';
  major: string;
  containerId: string | null;
  port: number | null;
  cataloguedAtUtc: string | null;
  inspection?: RemotePostgresInspection | null;
}

export interface RemotePostgresInspection {
  database: string;
  user: string;
  version: string;
  schemas: { name: string; tableCount: number }[];
  truncated: boolean;
}

export interface RemotePostgresCatalogEntry {
  id: string;
  projectId: string;
  serverId: string;
  bindingId: string;
  agentInstanceId: string;
  bindingRevision: number;
  name: string;
  major: string;
  state: RemotePostgresProvision['state'];
  containerId: string;
  port: number;
  cataloguedAtUtc: string;
}

export interface RemotePostgresBackup {
  id: string;
  provisionId: string;
  state: 'queued' | 'dispatching' | 'running' | 'completed' | 'failed' | 'reconciliation_required' | 'verification_required';
  createdAt: string;
  dispatchedAtUtc: string | null;
  completedAtUtc: string | null;
  checkedAtUtc: string | null;
  runtimeContainerId: string | null;
  volumeName: string | null;
  manifestSha256: string | null;
  sizeBytes: number | null;
  fileCount: number | null;
  fixtureRowCount: number | null;
  fixtureChecksumMd5: string | null;
  fixtureCapturedAtUtc: string | null;
}

export interface RemotePostgresBackups {
  enabled: boolean;
  workerSeenAtUtc: string | null;
  workerAvailable: boolean;
  items: RemotePostgresBackup[];
}

export interface RemotePostgresRestore {
  id: string;
  sourceProvisionId: string;
  backupId: string;
  targetName: string;
  state: 'queued' | 'dispatching' | 'running' | 'completed' | 'failed' | 'reconciliation_required' | 'verification_required';
  createdAt: string;
  dispatchedAtUtc: string | null;
  completedAtUtc: string | null;
  checkedAtUtc: string | null;
  targetContainerId: string | null;
  targetPort: number | null;
  targetVolumeName: string | null;
  verifiedManifestSha256: string | null;
  restoredBytes: number | null;
  restoredFileCount: number | null;
  comparisonProof: string | null;
}

export interface RemotePostgresRestores {
  enabled: boolean;
  items: RemotePostgresRestore[];
}

export interface RemotePostgresSeedResult {
  rowCount: number;
  checksumMd5: string;
}

export interface RemotePostgresArchive {
  id: string; backupId: string | null; kind: 'wal' | 'base_backup'; nativeName: string;
  state: 'queued' | 'uploading' | 'verified' | 'reconciliation_required' | 'verification_required';
  objectKey: string; bindingSha256: string; plainSha256: string | null; cipherSha256: string | null;
  plainBytes: number | null; cipherBytes: number | null; verifiedAtUtc: string | null;
}
export interface RemotePostgresProtection {
  id: string; storageConfigId: string;
  state: 'queued' | 'dispatching' | 'collecting' | 'stop_requested' | 'stopped' | 'failed' | 'reconciliation_required' | 'verification_required';
  createdAt: string; dispatchedAtUtc: string | null; checkedAtUtc: string | null;
  runtimeContainerId: string | null; volumeName: string | null; systemIdentifier: string | null;
  timeline: number | null; walSegmentBytes: number | null; archives: RemotePostgresArchive[];
}
export interface RemotePostgresProtections {
  enabled: boolean; workerAvailable: boolean;
  storages: { id: string; name: string }[]; items: RemotePostgresProtection[];
}
export interface RemotePostgresCoverage {
  status: string; startLsn: string | null; endLsn: string | null; coveredUntilLsn: string | null;
  verifiedSegments: number; gapCount: number;
}
export interface RemotePostgresRecovery {
  id: string; protectionId: string; backupId: string; archiveId: string; targetName: string;
  recoveryTargetLsn: string | null; state: string; createdAt: string; dispatchedAtUtc: string | null;
  completedAtUtc: string | null; targetContainerId: string | null; targetPort: number | null;
  targetVolumeName: string | null; replayLsn: string | null;
}
export interface RemotePostgresStandby {
  id: string; protectionId: string; backupId: string; targetName: string; state: string; createdAt: string;
  targetContainerId: string | null; targetPort: number | null; replayLsn: string | null;
}
export interface RemotePostgresRecoveryStatus {
  enabled: boolean; workerAvailable: boolean;
  coverage: RemotePostgresCoverage;
  fenceProtectionId: string | null;
  bases: { id: string; backupId: string; startLsn: string | null; endLsn: string | null }[];
  recoveries: RemotePostgresRecovery[];
  standbys: RemotePostgresStandby[];
  retention: { enabled: boolean; keepVerifiedBases: number; removeExpiredLocalVolumes: boolean;
    actions: { id: string; archiveId: string; state: string; resultCode: string | null }[] };
}
