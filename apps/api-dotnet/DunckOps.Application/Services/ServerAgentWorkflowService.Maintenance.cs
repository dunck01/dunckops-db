using DunckOps.Application.Commands.ControlPlane;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Services;

public sealed partial class ServerAgentWorkflowService
{
    private static bool IsMaintenance(string kind) => kind is "rotate_ssh" or "rotate_agent" or "update" or "rollback" or "uninstall";

    private async Task RequireNoManagedDependencies(Guid company, Guid server, Guid binding, CancellationToken ct)
    {
        // Historical databases are not work in flight. Check actual native dispatch/terminal evidence, then acquire the agent fence.
        if (await engineContext.EngineOperationExecutions.AsNoTracking().AnyAsync(x => x.CompanyId == company && (x.ServerId == server || x.ServerAgentBindingId == binding) &&
                (x.NativeDispatchedAtUtc != null && x.NativeCompletedAtUtc == null || x.State == "completion_unknown"), ct) ||
            await agents.RemotePostgresProvisions.AsNoTracking().AnyAsync(x => x.CompanyId == company && x.ServerId == server && x.DispatchedAtUtc != null && x.State != "ready", ct) ||
            await agents.RemotePostgresBackups.AsNoTracking().AnyAsync(x => x.CompanyId == company && x.ServerId == server && x.DispatchedAtUtc != null && x.CompletedAtUtc == null, ct) ||
            await agents.RemotePostgresRestores.AsNoTracking().AnyAsync(x => x.CompanyId == company && x.ServerId == server && x.DispatchedAtUtc != null && x.CompletedAtUtc == null, ct) ||
            await agents.RemotePostgresRecoveries.AsNoTracking().AnyAsync(x => x.CompanyId == company && x.ServerId == server && x.DispatchedAtUtc != null && x.CompletedAtUtc == null, ct) ||
            await agents.RemotePostgresStandbys.AsNoTracking().AnyAsync(x => x.CompanyId == company && x.ServerId == server && x.DispatchedAtUtc != null && x.CompletedAtUtc == null, ct) ||
            await agents.RemotePostgresProtections.AsNoTracking().AnyAsync(x => x.CompanyId == company && x.ServerId == server && x.State == "reconciliation_required", ct))
            throw Failure("Existem operações nativas em execução ou sem prova de término. Confira essas operações antes da manutenção; bancos e referências históricas não precisam ser excluídos.",
                "Native operations are running or have no terminal proof. Reconcile them before maintenance; databases and historical references do not need to be deleted.",
                "server.agent_maintenance_dependencies");
    }

    private async Task<Snapshot> MaintenanceSnapshot(ServerAgentWorkflow row, Plan p, CancellationToken ct, bool requireCurrentApproval = true)
    {
        var s = await LoadSnapshot(row.CompanyId, row.ServerId, ct);
        if (!await authorization.HasRoleAtLeastAsync(row.CompanyId, row.RequestedByUserId, "admin", ct)) throw Unavailable();
        if (s.BindingId != p.BindingId || s.AgentId != p.Snapshot.AgentId || s.AttemptId != p.AttemptId ||
            s.AttemptRevision != p.Snapshot.AttemptRevision || s.TransportRevision != p.Snapshot.TransportRevision ||
            s.SuspensionId != row.Id || s.BindingRevision != p.Snapshot.BindingRevision + 1 ||
            s.Host != p.Snapshot.Host || s.Port != p.Snapshot.Port || s.Fingerprint != p.Snapshot.Fingerprint ||
            s.SshSecretId != p.Snapshot.SshSecretId || s.CredentialId != p.Snapshot.CredentialId ||
            (row.Kind != "rotate_ssh" && s.SshCipherHash != p.Snapshot.SshCipherHash) ||
            (row.Kind != "rotate_agent" && s.AgentCipherHash != p.Snapshot.AgentCipherHash) ||
            row.Kind == "rotate_ssh" && s.SshCipherHash != p.Snapshot.SshCipherHash && s.SshCipherHash != p.CandidateCipherHash ||
            row.Kind == "rotate_agent" && s.AgentCipherHash != p.Snapshot.AgentCipherHash && s.AgentCipherHash != p.CandidateCipherHash ||
            requireCurrentApproval && (row.Kind is "update" or "rollback") && p.Release != transport.ApprovedRelease) throw Unavailable();
        if (!await agents.ServerAgentWorkflows.AsNoTracking().AnyAsync(x => x.Id == row.Id && x.Revision == row.Revision &&
            (x.State == "running" || x.State == "uncertain"), ct)) throw Unavailable();
        await RequireNoManagedDependencies(row.CompanyId, row.ServerId, p.BindingId, ct);
        return s;
    }

    private async Task Maintain(ManageServerAgentWorkflowCommand r, ServerAgentWorkflow row, Plan p, ServerSshAccess administrative,
        bool observeOnly, CancellationToken ct, bool continuation = false)
    {
        if (!observeOnly && !continuation)
        {
            if (p.Snapshot != await LoadSnapshot(r.CompanyId, r.ServerId, ct)) throw Unavailable();
            await RequireNoManagedDependencies(r.CompanyId, r.ServerId, p.BindingId, ct);
            row.Checkpoint("quiesce"); await agents.SaveChangesAsync(ct);
            var gate = await Gate(row, p.Snapshot, "acquire", p.Snapshot.BindingRevision!.Value, ct);
            if (gate == "refused") { row.CloseObserved("agent_busy"); await agents.SaveChangesAsync(ct); return; }
            if (gate == "unsupported") await RequireLegacyEmptyServer(row, p, ct);
            else if (gate == "gate") row.RequireMaintenanceGate();
            else { await Pause(row, "gate_unconfirmed"); return; }
            var active = await agents.ServerAgentBindings.SingleAsync(x => x.Id == p.BindingId && x.CompanyId == r.CompanyId, ct);
            active.SuspendDispatch(row.Id); row.Checkpoint("maintenance");
            await agents.SaveChangesAsync(ct);
        }
        var s = await MaintenanceSnapshot(row, p, ct, !observeOnly);
        if (row.MaintenanceGateRequired && !observeOnly && await Gate(row, s, "inspect", s.BindingRevision!.Value, ct) != "gate") throw Unavailable();
        var attempt = await agents.ServerAgentPreparationAttempts.AsNoTracking().SingleAsync(x => x.Id == p.AttemptId && x.CompanyId == r.CompanyId, ct);
        var execution = attempt.LaunchExecutionId ?? attempt.Id;
        if (row.Kind is "update" or "rollback")
        {
            // Update never downloads implicitly. Use the approved-image distribution step before stopping the old agent.
            var release = p.Release! with { AllowRegistryDownload = p.DownloadImage && p.Release!.AllowRegistryDownload };
            var image = await transport.PrepareImageAsync(administrative, p.BindingId, s.AgentId!.Value, row.Id, release, observeOnly, ct);
            if (image == "image_rejected" || !observeOnly && image == "image_unavailable")
            {
                s = await MaintenanceSnapshot(row, p, ct, !observeOnly);
                if (!await VerifyIdentity(r.CompanyId, r.ServerId, s, await ServiceAccess(r.CompanyId, s, ct), ct)) return;
                await MaintenanceSnapshot(row, p, ct, !observeOnly);
                if (row.MaintenanceGateRequired && await Gate(row, s, "release", p.Snapshot.BindingRevision!.Value + 2, ct) != "released") return;
                var unchanged = await agents.ServerAgentBindings.SingleAsync(x => x.Id == p.BindingId && x.CompanyId == r.CompanyId, ct);
                unchanged.ResumeVerifiedDispatch(); row.CloseObserved("image_unavailable"); await agents.SaveChangesAsync(ct); return;
            }
            if (image != "image_ready") { if (!observeOnly) await Pause(row, "image_unconfirmed"); return; }
        }
        var input = row.Kind == "rotate_agent" ? encryption.Decrypt(row.CandidateEncryptedValue!) : null;
        if (row.Kind == "rotate_ssh")
        {
            if (Hash(row.CandidateEncryptedValue) != p.CandidateCipherHash) throw Unavailable();
            var oldPublic = orchestrator.GetServiceUserPublicKey(encryption.Decrypt(row.PreviousEncryptedValue!));
            var newPublic = orchestrator.GetServiceUserPublicKey(encryption.Decrypt(row.CandidateEncryptedValue!));
            input = oldPublic + "\n" + newPublic;
        }
        var action = row.Kind == "rotate_ssh" ? "ssh_add" : row.Kind;
        // ssh_retire is observed separately because the old key is intentionally no longer present.
        var retired = row.Kind == "rotate_ssh" && row.Step == "ssh_retire";
        var proof = retired ? "maintenance_verified" : await transport.MaintainAsync(administrative, p.BindingId, s.AgentId!.Value,
            execution, row.Id, action, input, p.Release, observeOnly, ct, row.MaintenanceGateRequired, p.PreviousUpdateId);
        if (proof == "incompatible_version" && (row.Kind is "update" or "rollback"))
        {
            s = await MaintenanceSnapshot(row, p, ct, !observeOnly);
            if (!await VerifyIdentity(r.CompanyId, r.ServerId, s, await ServiceAccess(r.CompanyId, s, ct), ct)) return;
            await MaintenanceSnapshot(row, p, ct, !observeOnly);
            if (row.MaintenanceGateRequired && await Gate(row, s, "release", p.Snapshot.BindingRevision!.Value + 2, ct) != "released") return;
            var unchanged = await agents.ServerAgentBindings.SingleAsync(x => x.Id == p.BindingId && x.CompanyId == r.CompanyId, ct);
            unchanged.ResumeVerifiedDispatch(); row.CloseObserved("incompatible_version"); await agents.SaveChangesAsync(ct); return;
        }
        if (proof != "maintenance_verified") { if (!observeOnly) await Pause(row, "maintenance_unconfirmed"); return; }
        s = await MaintenanceSnapshot(row, p, ct, !observeOnly);
        if (row.Kind == "uninstall")
        {
            var binding = await agents.ServerAgentBindings.SingleAsync(x => x.Id == p.BindingId && x.CompanyId == r.CompanyId, ct);
            binding.RevokeDispatch(); row.Complete(); await agents.SaveChangesAsync(ct); return;
        }
        var service = await ServiceAccess(r.CompanyId, s, ct);
        var agentCredential = await agents.ServerAgentCredentials.SingleAsync(x => x.Id == s.CredentialId && x.CompanyId == r.CompanyId && x.IsActive, ct);
        var candidateServiceKey = row.Kind == "rotate_ssh" ? encryption.Decrypt(row.CandidateEncryptedValue!) : service.PrivateKey!;
        var candidateAgentKey = row.Kind == "rotate_agent" ? encryption.Decrypt(row.CandidateEncryptedValue!) : encryption.Decrypt(agentCredential.EncryptedValue);
        var verified = false;
        for (var identityProof = 0; identityProof < 4 && !verified; identityProof++)
        {
            if (identityProof > 0) await Task.Delay(TimeSpan.FromSeconds(5), ct);
            verified = await identity.VerifyAsync(s.Host, s.Port, s.User, candidateServiceKey, s.Fingerprint, candidateAgentKey,
                s.AgentId!.Value, r.CompanyId, r.ServerId, p.BindingId, execution, ct);
        }
        if (!verified) { if (!observeOnly) await Pause(row, "identity_unverified"); return; }
        await MaintenanceSnapshot(row, p, ct, !observeOnly);
        if (row.Kind == "rotate_ssh")
        {
            var secret = await context.Secrets.SingleAsync(x => x.Id == s.SshSecretId && x.CompanyId == r.CompanyId && x.IsActive, ct);
            if (secret.EncryptedValue != row.CandidateEncryptedValue)
            {
                if (Hash(secret.EncryptedValue) != p.Snapshot.SshCipherHash) throw Unavailable();
                secret.UpdateValue(row.CandidateEncryptedValue!);
                // Catalog switch and checkpoint are atomic; old encrypted key is retained for precise retirement/reconciliation.
                if (observeOnly) row.AwaitKeyRetirement();
                else row.Checkpoint("ssh_retire");
                await agents.SaveChangesAsync(ct);
                // Observing never sends a new retirement. Its explicit continuation has a separate durable admission.
                if (observeOnly) return;
            }
            if (observeOnly && !retired) return;
            var retire = await transport.MaintainAsync(administrative, p.BindingId, s.AgentId!.Value, execution, row.Id,
                "ssh_retire", input, null, observeOnly, ct, row.MaintenanceGateRequired);
            if (retire != "maintenance_verified") { if (!observeOnly) await Pause(row, "key_retirement_unconfirmed"); return; }
        }
        else if (row.Kind == "rotate_agent" && agentCredential.EncryptedValue != row.CandidateEncryptedValue)
        {
            if (Hash(row.CandidateEncryptedValue) != p.CandidateCipherHash || Hash(agentCredential.EncryptedValue) != p.Snapshot.AgentCipherHash) throw Unavailable();
            agentCredential.RotateEncryptedValue(row.CandidateEncryptedValue!);
        }
        await MaintenanceSnapshot(row, p, ct, !observeOnly);
        if (!row.MaintenanceGateRequired && (row.Kind is "update" or "rollback"))
        {
            var initialized = await Gate(row, s, "initialize", p.Snapshot.BindingRevision!.Value + 2, ct);
            if (initialized is not ("advanced" or "unsupported")) { if (!observeOnly) await Pause(row, "gate_release_unconfirmed"); return; }
        }
        if (row.MaintenanceGateRequired && await transport.MaintenanceGateAsync(
            service with { PrivateKey = candidateServiceKey }, candidateAgentKey, r.CompanyId, r.ServerId, p.BindingId, s.AgentId!.Value,
            execution, row.Id, p.Snapshot.BindingRevision!.Value + 2, "release", ct) != "released")
        { if (!observeOnly) await Pause(row, "gate_release_unconfirmed"); return; }
        var bound = await agents.ServerAgentBindings.SingleAsync(x => x.Id == p.BindingId && x.CompanyId == r.CompanyId, ct);
        bound.ResumeVerifiedDispatch(); row.Complete(); await agents.SaveChangesAsync(ct);
    }

    private async Task<string> Gate(ServerAgentWorkflow row, Snapshot s, string action, long revision, CancellationToken ct)
    {
        var access = await ServiceAccess(row.CompanyId, s, ct);
        var credential = await agents.ServerAgentCredentials.AsNoTracking().SingleAsync(x => x.Id == s.CredentialId && x.CompanyId == row.CompanyId, ct);
        var attempt = await agents.ServerAgentPreparationAttempts.AsNoTracking().SingleAsync(x => x.Id == s.AttemptId && x.CompanyId == row.CompanyId, ct);
        return await transport.MaintenanceGateAsync(access, encryption.Decrypt(credential.EncryptedValue), row.CompanyId, row.ServerId,
            s.BindingId!.Value, s.AgentId!.Value, attempt.LaunchExecutionId ?? attempt.Id, row.Id, revision, action, ct);
    }
    private async Task RequireLegacyEmptyServer(ServerAgentWorkflow row, Plan p, CancellationToken ct)
    {
        if (await context.DatabaseInstances.AsNoTracking().AnyAsync(x => x.CompanyId == row.CompanyId && x.ServerId == row.ServerId, ct) ||
            await engineContext.EngineHosts.AsNoTracking().AnyAsync(x => x.CompanyId == row.CompanyId && x.ServerId == row.ServerId, ct) ||
            await agents.RemotePostgresProvisions.AsNoTracking().AnyAsync(x => x.CompanyId == row.CompanyId && x.ServerId == row.ServerId, ct))
            throw Failure("Este agente legado não oferece cercamento de manutenção. Atualize seu protocolo em uma janela administrativa com parada nativa comprovada.",
                "This legacy agent does not support maintenance fencing. Upgrade its protocol during an administrative window with verified native quiescence.", "server.agent_maintenance_protocol_required");
    }

    private async Task ObserveQuiescence(ManageServerAgentWorkflowCommand r, ServerAgentWorkflow row, Plan p, Snapshot s, CancellationToken ct)
    {
        if (s != p.Snapshot) return;
        var gate = await Gate(row, s, "inspect", s.BindingRevision!.Value, ct);
        if (gate == "refused") { row.CloseObserved("agent_busy"); await agents.SaveChangesAsync(ct); return; }
        if (gate != "gate") return;
        var binding = await agents.ServerAgentBindings.SingleAsync(x => x.Id == p.BindingId && x.CompanyId == r.CompanyId, ct);
        binding.SuspendDispatch(row.Id); row.RequireMaintenanceGate(); row.AwaitMaintenanceContinuation(); await agents.SaveChangesAsync(ct);
    }

    private async Task ContinueMaintenance(ManageServerAgentWorkflowCommand r, ServerAgentWorkflow row, CancellationToken ct)
    {
        var p = System.Text.Json.JsonSerializer.Deserialize<Plan>(row.PlanJson)!;
        var s = await MaintenanceSnapshot(row, p, ct);
        var access = await AdministrativeAccess(r, s, ct);
        row.StartMaintenanceContinuation(); await agents.SaveChangesAsync(ct);
        try { await Maintain(r, row, p, access, false, ct, continuation: true); }
        catch { agents.DiscardPendingWorkflowChanges(); throw Unavailable(); }
    }

    private async Task ContinueKeyRetirement(ManageServerAgentWorkflowCommand r, ServerAgentWorkflow row, CancellationToken ct)
    {
        if (row.Kind != "rotate_ssh" || row.State != "uncertain" || row.Step != "ssh_retire_pending" || row.PlanHash != r.PlanHash) throw Unavailable();
        var p = System.Text.Json.JsonSerializer.Deserialize<Plan>(row.PlanJson)!;
        var s = await MaintenanceSnapshot(row, p, ct);
        if (s.SshCipherHash != p.CandidateCipherHash) throw Unavailable();
        var access = await AdministrativeAccess(r, s, ct);
        row.StartKeyRetirement(); await agents.SaveChangesAsync(ct);
        try { await Maintain(r, row, p, access, false, ct, continuation: true); }
        catch
        {
            agents.DiscardPendingWorkflowChanges();
            throw Unavailable();
        }
    }
}
