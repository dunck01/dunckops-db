export interface SystemUpdateOperation {
  operationId: string;
  targetVersion: string;
  state: 'queued' | 'backup' | 'pulling' | 'restarting' | 'completed' | 'failed' | 'completion_unknown';
  code: string;
}

export interface UpdateStatusDto {
  updateAvailable: boolean;
  currentVersion: string;
  latestVersion: string;
  releaseNotes?: string;
  operation: SystemUpdateOperation | null;
  operationStatusAvailable: boolean;
}
