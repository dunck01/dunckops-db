export interface SystemUpdateOperation {
  operationId: string;
  targetVersion: string;
  // blocked: a rollback needs the control database restored (second confirmation); aborted: a rollback stopped
  // before changing anything.
  state: 'queued' | 'backup' | 'pulling' | 'restarting' | 'completed' | 'failed' | 'completion_unknown' | 'blocked' | 'aborted';
  code: string;
  /** "update" or "rollback"; absent from agents that predate rollback. */
  kind?: 'update' | 'rollback' | null;
}

export interface UpdateStatusDto {
  updateAvailable: boolean;
  currentVersion: string;
  latestVersion: string;
  releaseNotes?: string;
  operation: SystemUpdateOperation | null;
  operationStatusAvailable: boolean;
  /** Previous release kept on the server, offered as a rollback target. */
  rollbackVersion?: string | null;
}
