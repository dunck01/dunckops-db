import fs from 'node:fs';
import path from 'node:path';

const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const BASE_URL = new URL(process.env.DUNCKOPS_BASE_URL || 'http://localhost:9000').origin;

export function isProjectDatabaseCreation(response, projectId) {
  if (!UUID.test(projectId)) return false;
  const url = new URL(response.url());
  return url.origin === BASE_URL &&
    url.pathname === `/api/v1/projects/${projectId}/databases` &&
    response.request().method() === 'POST';
}

// A persistent, exclusive run fence, not an HTTP idempotency guarantee. Never
// remove active.lock automatically: a coordinator must reconcile prior effects
// before authorizing another session, including one with a different run ID.
export function createMutationSession({ directory, runId, limits = { create: 1, backup: 1, restore: 2 } }) {
  if (!/^[a-zA-Z0-9_-]{8,80}$/.test(runId ?? '') || process.env.E2E_ALLOW_MUTATIONS !== runId)
    throw new Error('Explicit stable run ID and matching E2E_ALLOW_MUTATIONS are required.');
  const root = path.resolve(directory);
  if (fs.existsSync(root) && (fs.lstatSync(root).isSymbolicLink() || (fs.statSync(root).mode & 0o077)))
    throw new Error('The run directory must be private and must not be a symlink.');
  fs.mkdirSync(root, { recursive: true, mode: 0o700 });
  const fence = fs.openSync(path.join(root, 'active.lock'), 'wx', 0o600);
  fs.writeSync(fence, JSON.stringify({ runId, at: new Date().toISOString() }));
  fs.fsyncSync(fence);
  fs.closeSync(fence);
  const journal = fs.openSync(path.join(root, `${runId}.jsonl`), 'ax', 0o600);
  const dir = fs.openSync(root, 'r');
  fs.fsyncSync(dir);
  fs.closeSync(dir);
  const used = new Set();
  const counts = { create: 0, backup: 0, restore: 0 };
  let blocked = false;
  let inFlight = false;
  let closed = false;
  let awaitingCompletion = null;
  const record = event => {
    fs.writeSync(journal, `${JSON.stringify({ runId, at: new Date().toISOString(), ...event })}\n`);
    fs.fsyncSync(journal);
  };
  record({ state: 'opened' });

  return {
    async submit({ page, locator, operation, kind, expectedPath, timeout = 30_000 }) {
      if (closed || blocked || inFlight || awaitingCompletion || used.has(operation))
        throw new Error('Session closed, blocked, busy, or operation already attempted. Reconcile in read-only mode.');
      if (!/^[a-zA-Z0-9_-]{1,64}$/.test(operation ?? ''))
        throw new Error('Use a non-secret operation identifier.');
      const patterns = {
        create: /^\/api\/v1\/projects\/[0-9a-f-]{36}\/databases$/i,
        backup: /^\/api\/v1\/databases\/[0-9a-f-]{36}\/backups$/i,
        restore: /^\/api\/v1\/databases\/[0-9a-f-]{36}\/restore-jobs$/i,
      };
      if (!patterns[kind]?.test(expectedPath ?? '') || !Number.isInteger(limits[kind]) ||
          limits[kind] < 1 || limits[kind] > ({ create: 1, backup: 1, restore: 2 })[kind] ||
          counts[kind] >= limits[kind] || !Number.isFinite(timeout) || timeout <= 0)
        throw new Error('Operation route, limit or timeout is not authorized.');
      if (new URL(page.url()).origin !== BASE_URL)
        throw new Error('Only the HML UI is authorized.');
      used.add(operation);
      counts[kind]++;
      inFlight = true;
      // This record is durable BEFORE any click. A crash is an uncertain result.
      record({ operation, kind, expectedPath, state: 'dispatching' });
      const matches = response => {
        const url = new URL(response.url());
        return url.origin === BASE_URL && url.pathname === expectedPath && response.request().method() === 'POST';
      };
      try {
        const [response] = await Promise.all([
          page.waitForResponse(matches, { timeout }),
          locator.click({ timeout }),
        ]);
        if (!response.ok()) throw new Error('Non-success response; reconcile the actual effect.');
        const body = await response.json();
        // Only allowlisted UUID receipts are persisted, never payloads or secrets.
        const receipts = {};
        for (const [key, value] of Object.entries({
          jobId: body.restoreJobId ?? body.jobId ?? body.restoreJob?.id ?? body.job?.id,
          databaseId: body.database?.id ?? body.databaseId,
        })) {
          if (typeof value === 'string' && UUID.test(value)) receipts[key] = value;
        }
        if (!receipts.jobId) throw new Error('No unambiguous job receipt; reconcile before any further mutation.');
        record({ operation, kind, state: 'acknowledged', ...receipts });
        awaitingCompletion = { operation, jobId: receipts.jobId };
        return receipts;
      } catch {
        blocked = true;
        record({ operation, kind, state: 'uncertain' });
        throw new Error('Mutation outcome uncertain. All further mutations are blocked; inspect the UI without resubmitting.');
      } finally {
        inFlight = false;
      }
    },
    async observeCompletion(response) {
      if (closed || blocked || !awaitingCompletion) return false;
      const url = new URL(response.url());
      const { operation, jobId } = awaitingCompletion;
      if (url.origin !== BASE_URL || ![
        `/api/v1/jobs/${jobId}`, `/api/v1/restore-jobs/${jobId}`,
      ].includes(url.pathname) || response.request().method() !== 'GET' || !response.ok()) return false;
      const body = await response.json();
      const job = body.job ?? body.restoreJob;
      if (job?.id !== jobId) return false;
      const status = String(job.status).toLowerCase();
      if (!['completed', 'failed', 'deadletter', 'cancelled'].includes(status)) return false;
      record({ operation, jobId, state: 'terminal_observed', status });
      awaitingCompletion = null;
      if (status !== 'completed') blocked = true;
      return status === 'completed';
    },
    blockForReconciliation() {
      if (closed) throw new Error('Session already closed.');
      blocked = true;
      record({ state: 'reconciliation_required' });
    },
    close() {
      if (closed) return;
      if (inFlight) throw new Error('Cannot close while a mutation is in flight.');
      record({ state: blocked || awaitingCompletion ? 'reconciliation_required' : 'closed_terminal_observed', counts });
      fs.closeSync(journal);
      closed = true;
    },
  };
}
