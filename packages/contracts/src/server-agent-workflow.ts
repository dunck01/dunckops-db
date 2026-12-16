export type ServerAgentWorkflowKind = 'configure' | 'suspend' | 'resume' | 'revoke' | 'rotate_ssh' | 'rotate_agent' | 'update' | 'rollback' | 'uninstall';
export interface ApprovedAgentRelease {
  image: string; version: string; allowRegistryDownload: boolean; protocolVersion: number;
  approvalKind: 'signed' | 'manual'; architecture: string | null; expiresAtUtc: string | null;
  archiveSha256: string | null; archiveBytes: number | null; expandedBytes: number | null;
}
export interface ServerAgentWorkflowOverview {
  workflow: {
    id: string;
    kind: ServerAgentWorkflowKind;
    state: 'planned' | 'running' | 'uncertain' | 'completed' | 'paused' | 'cancelled';
    step: string;
    code: string;
    planHash: string;
    expiresAtUtc: string;
    createdAt: string;
    updatedAt: string | null;
    canExecute: boolean;
    effects: string[];
    release: ApprovedAgentRelease | null;
  } | null;
  observation: { code: string; layer: string; observedAtUtc: string; validUntilUtc: string; fresh: boolean } | null;
  approvedRelease: ApprovedAgentRelease | null;
  dispatchSuspended: boolean;
  revoked: boolean;
}
