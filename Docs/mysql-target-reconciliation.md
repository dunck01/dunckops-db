# MySQL and MariaDB target reconciliation

Authenticated active company administrators can reconcile an externally removed
target with `POST /api/v1/engine-sources/{sourceId}/mysql/reconcile-absent-target`
or `/mariadb/reconcile-absent-target`, using the normal CSRF token and no body.
The route engine must match the target engine. Success is `204`, including repeat
requests for an already released target.

This operation updates registration and artifact references only. It does not
remove containers, volumes, networks or files. Operators must remove the external
target's resources first. A stopped container is still present.

The server requires tenant/project/origin/host ownership, a finalized active target
with its full immutable container ID, no pending or uncertain executions, no
active actors on the target, and
authenticated proof of container absence from the registered Docker host.
Recorded durable recoveries must have completed and their target identities must
match; actor references shared with another target cannot be released.
Legacy synchronous targets rely on the verified identity persisted by finalization.

An unfinished `pending:<uuid>` reservation or `reconciliation_required` state
remains protected with `409 mysql.target_reconciliation_pending` (or the
`mariadb` equivalent). The new route does not turn uncertain operations into
successful recovery. Existing retained-resource deletion guards remain enabled.
Other conflicts use `target_host_unverified` and `target_still_present`, prefixed
by the route engine. Public conflict messages support Portuguese and English.
