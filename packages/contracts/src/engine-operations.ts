export type OperationEngine = 'mysql' | 'mariadb' | 'mongodb' | 'cassandra';

export interface EnqueueEngineJobRequest {
  sourceId: string;
  engine: OperationEngine;
  operation: string;
  parameters: Record<string, unknown>;
  storageConfigId?: string | null;
  publishRemote: boolean;
  jobId?: string | null;
}

export interface EngineOperationCapability {
  engine: OperationEngine;
  label: string;
  implementedOperations: string[];
  experimental: true;
  enabled: boolean;
  ready: boolean;
  reason: string | null;
  physicalSnapshotsEnabled: boolean;
  pitrEnabled: boolean;
  delayedStandbyEnabled: boolean;
}

export interface EngineOperationCapabilitiesResponse {
  engines: EngineOperationCapability[];
}

export interface EngineOperationSourcesResponse {
  sources: { id: string; name: string; image: string; engine: string | null }[];
}

export interface OperationCredentials {
  username: string;
  password: string;
}

export interface MongoOperationSource extends OperationCredentials {
  sourceContainer: string;
  replicaSet: string;
}

export interface CassandraOperationSource extends OperationCredentials {
  sourceContainer: string;
  keyspace: string;
}

export type EngineOperationCommand =
  | { engine: 'mysql' | 'mariadb'; operation: 'verify-restore'; parameters: OperationCredentials & { snapshotId: string } }
  | { engine: 'mysql' | 'mariadb'; operation: 'restore'; parameters: OperationCredentials & { snapshotId: string; keepTarget: boolean } }
  | { engine: 'mysql' | 'mariadb'; operation: 'start-log-collection'; parameters: OperationCredentials & { snapshotId: string; sourceContainer: string } }
  | { engine: 'mysql' | 'mariadb'; operation: 'stop-log-collection'; parameters: { collectionId: string } }
  | { engine: 'mysql' | 'mariadb'; operation: 'restore-pitr'; parameters: OperationCredentials & { snapshotId: string; collectionId: string; targetTimeUtc: string; keepTarget: boolean } }
  | { engine: 'mysql' | 'mariadb'; operation: 'configure-standby'; parameters: OperationCredentials & {
      snapshotId: string; sourceContainer: string; replicationUser: string; replicationPassword: string;
      delaySeconds: number; allowSourceNetworkAttachment: true;
    } }
  | { engine: 'mysql' | 'mariadb'; operation: 'promote-standby'; parameters: OperationCredentials & {
      targetContainer: string; catchUp: boolean; allowDataLoss: boolean;
    } }
  | { engine: 'cassandra'; operation: 'snapshot'; parameters: CassandraOperationSource }
  | { engine: 'cassandra'; operation: 'start-log-collection'; parameters: CassandraOperationSource & { snapshotId: string } }
  | { engine: 'cassandra'; operation: 'stop-log-collection'; parameters: { collectionId: string } }
  | { engine: 'cassandra'; operation: 'collection-status'; parameters: { collectionId: string } }
  | { engine: 'cassandra'; operation: 'verify-restore'; parameters: { snapshotId: string } }
  | { engine: 'cassandra'; operation: 'restore-pitr'; parameters: { snapshotId: string; collectionId: string; targetTimeUtc: string } }
  | { engine: 'mongodb'; operation: 'snapshot'; parameters: MongoOperationSource }
  | { engine: 'mongodb'; operation: 'start-log-collection'; parameters: MongoOperationSource & { snapshotId: string } }
  | { engine: 'mongodb'; operation: 'stop-log-collection'; parameters: { collectionId: string } }
  | { engine: 'mongodb'; operation: 'verify-restore'; parameters: { snapshotId: string } }
  | { engine: 'mongodb'; operation: 'restore-pitr'; parameters: { snapshotId: string; collectionId: string } & (
      { targetTimeUtc: string; targetClusterTime?: never } |
      { targetClusterTime: { seconds: number; increment: number }; targetTimeUtc?: never }
    ) }
  | { engine: 'mongodb'; operation: 'configure-standby'; parameters: MongoOperationSource & {
      targetContainer: string; targetMemberHost: string; secondaryDelaySecs: number; allowReplicaSetReconfigure: true;
    } };

export interface PhysicalSnapshotRequest extends OperationCredentials {
  engine: 'mysql' | 'mariadb';
  sourceContainer: string;
  allowBriefLocks: true;
}

export interface PhysicalSnapshotResponse {
  snapshotId: string;
  engine: 'mysql' | 'mariadb';
  state: string;
  scope: string;
  relativePath: string;
  manifestSha256: string;
  manifest: OperationJson;
}

// UI command only; dispatched to /physical-snapshots, not /engine-operations.
export interface PhysicalSnapshotCommand {
  engine: 'mysql' | 'mariadb';
  operation: 'physical-snapshot';
  parameters: Omit<PhysicalSnapshotRequest, 'engine'>;
}

export type OperationJson = null | boolean | number | string | OperationJson[] | { [key: string]: OperationJson };

export interface EngineManagedSource {
  sourceId: string;
  originSourceId?: string;
  containerId: string;
  name: string;
  engine: OperationEngine;
  databaseName: string;
  storageConfigId: string | null;
  isRestoreTarget: boolean;
  isActive: boolean;
  state: string;
  hasCredentials: boolean;
}

export interface EngineOperationResponse {
  operationId: string;
  engine: OperationEngine;
  operation: string;
  state: string;
  details: OperationJson;
}

export interface EngineJobView {
  jobId: string;
  operationId: string;
  sourceId: string;
  engine: OperationEngine;
  operation: string;
  state: string;
  createdAt: string;
  finishedAt: string | null;
  targetSourceId: string | null;
  nativeDispatchedAtUtc: string | null;
  code?: string | null;
}
