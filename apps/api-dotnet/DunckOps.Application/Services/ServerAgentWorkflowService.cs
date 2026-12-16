using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DunckOps.Application.Commands.ControlPlane;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Services;

public sealed record ServerAgentWorkflowDto(Guid Id, string Kind, string State, string Step, string Code,
    string PlanHash, DateTime ExpiresAtUtc, DateTime CreatedAt, DateTime? UpdatedAt, bool CanExecute, string[] Effects, ApprovedAgentRelease? Release);
public sealed record ServerConnectionObservationDto(string Code, string Layer, DateTime ObservedAtUtc, DateTime ValidUntilUtc, bool Fresh);
public sealed record ServerAgentWorkflowOverview(ServerAgentWorkflowDto? Workflow, ServerConnectionObservationDto? Observation,
    ApprovedAgentRelease? ApprovedRelease, bool DispatchSuspended, bool Revoked);

// Coordinates existing CQRS commands; no remote effect is retried and no administrative credential is persisted.
public sealed partial class ServerAgentWorkflowService(IApplicationDbContext context, IServerBootstrapDbContext bootstrap,
    IServerAgentDbContext agents, IAuthorizationService authorization, IEncryptionService encryption,
    IServerAgentOperationsTransport transport, IAgentAdministrativeAccessProbe accessProbe, IServerAgentIdentityProbe identity,
    IMediator mediator, IControlPlaneOrchestrator orchestrator, IEngineDbContext engineContext)
{
    public void DiscardPendingChanges() => agents.DiscardPendingWorkflowChanges();
    private sealed record Snapshot(string Host, int Port, string User, string Fingerprint, Guid SshSecretId, string SshCipherHash,
        Guid? BindingId, long? BindingRevision, long? TransportRevision, string? BindingState, Guid? AgentId,
        Guid? CredentialId, string? AgentCipherHash, Guid? AttemptId, long? AttemptRevision, string? AttemptState, Guid? SuspensionId);
    private sealed record Plan(Snapshot Snapshot, Guid BindingId, Guid AttemptId, bool InstallDocker, bool DownloadImage, ApprovedAgentRelease? Release,
        string? CandidateCipherHash = null, Guid? PreviousUpdateId = null);

    public async Task<ServerAgentWorkflowOverview> OverviewAsync(Guid company, Guid user, Guid serverId, CancellationToken ct)
    {
        await Authorize(company, user, serverId, ct);
        var snapshot = await LoadSnapshot(company, serverId, ct);
        var row = await agents.ServerAgentWorkflows.AsNoTracking().Where(x => x.CompanyId == company && x.ServerId == serverId)
            .OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);
        var observation = await agents.ServerConnectionObservations.AsNoTracking().Where(x => x.CompanyId == company && x.ServerId == serverId)
            .OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);
        ServerAgentWorkflowDto? dto = null;
        if (row != null)
        {
            var plan = JsonSerializer.Deserialize<Plan>(row.PlanJson)!;
            dto = new(row.Id, row.Kind, row.State, row.Step, row.Code, row.PlanHash, row.ExpiresAtUtc, row.CreatedAt, row.UpdatedAt,
                row.State == "planned" && row.ExpiresAtUtc > DateTime.UtcNow && row.RequestedByUserId == user && plan.Snapshot == snapshot &&
                 (row.Kind is not ("configure" or "update" or "rollback") || plan.Release == transport.ApprovedRelease), Effects(row.Kind, plan), plan.Release);
        }
        return new(dto, observation == null ? null : new(observation.Code, observation.Layer, observation.CreatedAt, observation.ValidUntilUtc,
            observation.ValidUntilUtc > DateTime.UtcNow && observation.SnapshotHash == Hash(snapshot)), transport.ApprovedRelease,
            snapshot.SuspensionId != null, snapshot.BindingState == "revoked");
    }

    public async Task<ServerAgentWorkflowOverview> ManageAsync(ManageServerAgentWorkflowCommand r, CancellationToken ct)
    {
        await Authorize(r.CompanyId, r.UserId, r.ServerId, ct);
        if (r.Action == "diagnose") await Diagnose(r, ct);
        else if (r.Action == "plan") await CreatePlan(r, ct);
        else
        {
            var row = await agents.ServerAgentWorkflows.SingleOrDefaultAsync(x => x.Id == r.WorkflowId && x.CompanyId == r.CompanyId &&
                x.ServerId == r.ServerId && x.IsActive, ct) ?? throw Unavailable();
            if (row.RequestedByUserId != r.UserId) throw new ForbiddenException();
            if (r.Action is "observe" or "continue" && row.PlanHash != r.PlanHash) throw Unavailable();
            if (r.Action == "cancel") { if (row.State != "planned") throw Unavailable(); row.CancelUnstarted(); await agents.SaveChangesAsync(ct); }
            else if (r.Action == "execute") await Execute(r, row, ct);
            else if (r.Action == "observe") await Observe(r, row, ct);
            else if (r.Action == "continue")
            {
                if (row.Step == "maintenance_pending") await ContinueMaintenance(r, row, ct);
                else await ContinueKeyRetirement(r, row, ct);
            }
            else throw Unavailable();
        }
        return await OverviewAsync(r.CompanyId, r.UserId, r.ServerId, ct);
    }

    private async Task CreatePlan(ManageServerAgentWorkflowCommand r, CancellationToken ct)
    {
        if (await agents.ServerAgentWorkflows.AsNoTracking().AnyAsync(x => x.CompanyId == r.CompanyId && x.ServerId == r.ServerId && x.HoldsSlot, ct))
            throw Failure("Existe um plano pendente. Confira ou cancele o plano não iniciado antes de criar outro.",
                "A plan is already pending. Observe it or cancel the unstarted plan before creating another.", "server.agent_workflow_pending");
        var s = await LoadSnapshot(r.CompanyId, r.ServerId, ct);
        if (r.InstallDocker && r.Kind != "configure" || r.DownloadImage && r.Kind is not ("configure" or "update" or "rollback")) throw Unavailable();
        if (r.Kind == "configure")
        {
            if (s.BindingState is not (null or "pending") || s.AttemptState is not (null or "reserved" or "ledger_ready" or "credential_staged" or "agent_launched")) throw Unavailable();
            if (s.AttemptId != null && !await agents.ServerAgentPreparationAttempts.AsNoTracking().AnyAsync(x => x.Id == s.AttemptId &&
                x.CompanyId == r.CompanyId && x.RequestedByUserId == r.UserId, ct)) throw new ForbiddenException();
            if (transport.ApprovedRelease == null) throw Failure("Configure uma imagem imutável e versão aprovadas antes de preparar o plano.",
                "Configure an approved immutable image and version before preparing a plan.", "server.agent_release_not_configured");
            if (r.DownloadImage && transport.ApprovedRelease is not { AllowRegistryDownload: true } ||
                r.DownloadImage && !transport.ApprovedRelease!.Image.StartsWith("ghcr.io/", StringComparison.Ordinal))
                throw Failure("O download aprovado não está habilitado. Importe a imagem offline ou revise a aprovação administrativa.",
                    "Approved download is disabled. Import the offline image or review administrative approval.", "server.agent_image_download_disabled");
        }
        else if (r.Kind is "suspend" or "revoke")
        {
            if (s.BindingState != "active" && !(r.Kind == "revoke" && s.SuspensionId != null)) throw Unavailable();
        }
        else if (r.Kind == "resume") { if (s.SuspensionId == null || s.BindingState != "reconciliation_required") throw Unavailable(); }
        else if (IsMaintenance(r.Kind))
        {
            if (s.BindingState != "active" || s.AttemptState != "verified") throw Unavailable();
            await RequireNoManagedDependencies(r.CompanyId, r.ServerId, s.BindingId!.Value, ct);
            if (r.Kind is "update" or "rollback" && transport.ApprovedRelease == null) throw Unavailable();
        }
        else throw Unavailable();
        string? candidate = null; string? previous = null;
        if (r.Kind == "rotate_ssh")
        {
            candidate = encryption.Encrypt(orchestrator.GenerateServiceUserKeyPair().PrivateKey);
            previous = (await context.Secrets.AsNoTracking().SingleAsync(x => x.Id == s.SshSecretId && x.CompanyId == r.CompanyId, ct)).EncryptedValue;
        }
        else if (r.Kind == "rotate_agent")
        {
            candidate = encryption.Encrypt(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
            previous = (await agents.ServerAgentCredentials.AsNoTracking().SingleAsync(x => x.Id == s.CredentialId && x.CompanyId == r.CompanyId, ct)).EncryptedValue;
        }
        if (r.DownloadImage && (transport.ApprovedRelease is not { AllowRegistryDownload: true } || !transport.ApprovedRelease.Image.StartsWith("ghcr.io/", StringComparison.Ordinal)))
            throw Unavailable();
        Guid? previousUpdate = null;
        if (r.Kind == "rollback") previousUpdate = await agents.ServerAgentWorkflows.AsNoTracking().Where(x => x.CompanyId == r.CompanyId && x.ServerId == r.ServerId &&
            x.Kind == "update" && x.State == "completed").OrderByDescending(x => x.CreatedAt).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct) ?? throw Unavailable();
        var plan = new Plan(s, s.BindingId ?? Guid.NewGuid(), s.AttemptId ?? Guid.NewGuid(), r.InstallDocker, r.DownloadImage,
            r.Kind is "configure" or "update" or "rollback" ? transport.ApprovedRelease : null, candidate == null ? null : Hash(candidate), previousUpdate);
        var json = JsonSerializer.Serialize(plan);
        var workflow = ServerAgentWorkflow.Plan(r.CompanyId, r.ServerId, r.UserId, r.Kind, json,
            Hash(new { Plan = plan, r.Kind, r.UserId, Nonce = Guid.NewGuid() }));
        if (candidate != null) workflow.AttachEncryptedCandidate(candidate, previous!);
        agents.ServerAgentWorkflows.Add(workflow);
        try { await agents.SaveChangesAsync(ct); }
        catch (DbUpdateException e) when (agents.IsUniqueViolation(e)) { throw Unavailable(); }
    }

    private async Task Diagnose(ManageServerAgentWorkflowCommand r, CancellationToken ct)
    {
        var s = await LoadSnapshot(r.CompanyId, r.ServerId, ct);
        // A small cooldown bounds polling and repeated UI clicks; observations never grant dispatch permission.
        if (await agents.ServerConnectionObservations.AsNoTracking().AnyAsync(x => x.CompanyId == r.CompanyId && x.ServerId == r.ServerId &&
            x.SnapshotHash == Hash(s) && x.CreatedAt > DateTime.UtcNow.AddSeconds(-10), ct)) return;
        var access = await ServiceAccess(r.CompanyId, s, ct);
        var probe = await transport.DiagnoseAsync(access, ct);
        if (probe.Code == "docker_ready" && s.BindingState == "active")
        {
            var verified = await VerifyIdentity(r.CompanyId, r.ServerId, s, access, ct);
            probe = new(verified ? "connected" : "identity_unverified", "agent");
        }
        if (s != await LoadSnapshot(r.CompanyId, r.ServerId, ct)) return;
        agents.ServerConnectionObservations.Add(ServerConnectionObservation.Record(r.CompanyId, r.ServerId, Hash(s), probe.Code, probe.Layer));
        await agents.SaveChangesAsync(ct);
    }

    private async Task Execute(ManageServerAgentWorkflowCommand r, ServerAgentWorkflow row, CancellationToken ct)
    {
        // Returning an existing operation never repeats effects, including after a lost HTTP response.
        if (row.State != "planned") return;
        var p = JsonSerializer.Deserialize<Plan>(row.PlanJson)!;
        if (row.PlanHash != r.PlanHash || row.ExpiresAtUtc <= DateTime.UtcNow || p.Snapshot != await LoadSnapshot(r.CompanyId, r.ServerId, ct) ||
            row.Kind is "configure" or "update" or "rollback" && p.Release != transport.ApprovedRelease) throw Unavailable();
        ServerSshAccess? administrative = null;
        if (row.Kind == "configure" && p.Snapshot.AttemptState != "agent_launched" || IsMaintenance(row.Kind))
            administrative = await AdministrativeAccess(r, p.Snapshot, ct);
        // Root privilege/authentication failure above cannot consume the durable operation.
        row.Start();
        try { await agents.SaveChangesAsync(ct); }
        catch { agents.DetachWorkflow(row); throw; }
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lifetime.CancelAfter(TimeSpan.FromMinutes(12));
        try
        {
            if (IsMaintenance(row.Kind)) await Maintain(r, row, p, administrative!, false, lifetime.Token);
            else if (row.Kind != "configure") await ControlDispatch(r, row, p, lifetime.Token);
            else await Configure(r, row, p, administrative, lifetime.Token);
        }
        catch
        {
            agents.DiscardPendingWorkflowChanges();
            try
            {
                using var persistDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var current = await agents.ServerAgentWorkflows.SingleAsync(x => x.Id == row.Id && x.CompanyId == r.CompanyId, persistDeadline.Token);
                if (current.State == "running" && current.Revision == row.Revision)
                { current.Pause("result_unknown"); await agents.SaveChangesAsync(persistDeadline.Token); }
            }
            catch { agents.DiscardPendingWorkflowChanges(); /* The durable running intent remains conservative. */ }
            // Never log private exceptions or serialize the request containing root access.
            throw Failure("A execução foi interrompida. Confira a operação existente antes de continuar; nenhuma repetição foi enviada.",
                "Execution was interrupted. Observe the existing operation before continuing; no retry was sent.", "server.agent_workflow_uncertain");
        }
        finally { administrative = null; }
    }

    private async Task Configure(ManageServerAgentWorkflowCommand r, ServerAgentWorkflow row, Plan p, ServerSshAccess? access, CancellationToken ct)
    {
        if (p.Snapshot.BindingId == null)
            await mediator.Send(new ReserveServerAgentCommand(r.CompanyId, r.UserId, r.ServerId, p.BindingId), ct);
        if (p.Snapshot.AttemptId == null)
            await mediator.Send(new ReserveServerAgentPreparationCommand(r.CompanyId, r.UserId, r.ServerId, p.BindingId, p.AttemptId), ct);
        async Task<string> State() => (await agents.ServerAgentPreparationAttempts.AsNoTracking().SingleAsync(x => x.Id == p.AttemptId &&
            x.CompanyId == r.CompanyId && x.ServerId == r.ServerId && x.BindingId == p.BindingId, ct)).State;
        var key = access?.User == "root" ? access.PrivateKey : null;
        var password = access?.User == "root" ? access.Password : null;
        var saved = access?.User == "db-pitr-agent";
        if (await State() == "reserved")
        {
            await Checkpoint(row, "inspect", ct);
            var docker = await mediator.Send(new InspectServerAgentPreparationCommand(r.CompanyId, r.UserId, r.ServerId, p.BindingId, p.AttemptId), ct);
            if (docker == AgentDockerPreflightStatus.DockerMissing && p.InstallDocker)
            {
                if (key == null && !saved) { await Pause(row, "runtime_requires_key"); return; }
                await Checkpoint(row, "runtime", ct);
                var installed = await mediator.Send(new InstallServerRuntimeCommand(r.CompanyId, r.UserId, r.ServerId, p.BindingId, p.AttemptId, key, password, saved), ct);
                if (installed.State != "reserved") { await Pause(row, "runtime_unconfirmed"); return; }
                docker = await mediator.Send(new InspectServerAgentPreparationCommand(r.CompanyId, r.UserId, r.ServerId, p.BindingId, p.AttemptId), ct);
            }
            if (docker != AgentDockerPreflightStatus.DockerReady) { row.CloseObserved("docker_not_ready"); await agents.SaveChangesAsync(ct); return; }
            await Checkpoint(row, "ledger", ct);
            var ledger = await mediator.Send(new InitializeServerAgentLedgerCommand(r.CompanyId, r.UserId, r.ServerId, p.BindingId, p.AttemptId, key, password, saved), ct);
            if (ledger.State != "ledger_ready") { await Pause(row, "ledger_unconfirmed"); return; }
        }
        if (await State() is "ledger_ready" or "credential_staged")
        {
            await Checkpoint(row, "image", ct);
            var release = p.Release! with { AllowRegistryDownload = p.DownloadImage && p.Release!.AllowRegistryDownload };
            var result = await transport.PrepareImageAsync(access!, p.BindingId, (await LoadSnapshot(r.CompanyId, r.ServerId, ct)).AgentId!.Value, row.Id, release, false, ct);
            if (result is "image_unavailable" or "image_rejected")
            { row.CloseObserved("image_unavailable"); await agents.SaveChangesAsync(ct); return; }
            if (result != "image_ready") { await Pause(row, "image_unconfirmed"); return; }
        }
        if (await State() == "ledger_ready")
        {
            await Checkpoint(row, "credential", ct);
            var stage = await mediator.Send(new StageServerAgentCredentialCommand(r.CompanyId, r.UserId, r.ServerId, p.BindingId, p.AttemptId, key, password, saved), ct);
            if (stage.State != "credential_staged") { await Pause(row, "credential_unconfirmed"); return; }
        }
        if (await State() == "credential_staged")
        {
            await Checkpoint(row, "launch", ct);
            var launch = await mediator.Send(new LaunchServerAgentCommand(r.CompanyId, r.UserId, r.ServerId, p.BindingId, p.AttemptId, key, password, saved, p.Release), ct);
            if (launch.State != "agent_launched") { await Pause(row, "launch_unconfirmed"); return; }
        }
        if (await State() == "agent_launched")
        {
            await Checkpoint(row, "identity", ct);
            var current = await LoadSnapshot(r.CompanyId, r.ServerId, ct);
            if (!await transport.VerifyRunningReleaseAsync(await ServiceAccess(r.CompanyId, current, ct), p.BindingId, p.Release!, ct))
            { await Pause(row, "release_unverified"); return; }
            var activation = await mediator.Send(new ActivateServerAgentBindingCommand(r.CompanyId, r.UserId, r.ServerId, p.BindingId, p.AttemptId), ct);
            if (!activation.Activated) { await Pause(row, "identity_unverified"); return; }
        }
        if (await State() != "verified") { await Pause(row, "result_unknown"); return; }
        row.Complete(); await agents.SaveChangesAsync(CancellationToken.None);
    }

    private async Task ControlDispatch(ManageServerAgentWorkflowCommand r, ServerAgentWorkflow row, Plan p, CancellationToken ct)
    {
        if (p.Snapshot != await LoadSnapshot(r.CompanyId, r.ServerId, ct)) throw Unavailable();
        var binding = await agents.ServerAgentBindings.SingleAsync(x => x.Id == p.BindingId && x.CompanyId == r.CompanyId && x.ServerId == r.ServerId, ct);
        if (row.Kind == "suspend") binding.SuspendDispatch(row.Id);
        else if (row.Kind == "revoke") binding.RevokeDispatch();
        else
        {
            var access = await ServiceAccess(r.CompanyId, p.Snapshot, ct);
            if (!await VerifyIdentity(r.CompanyId, r.ServerId, p.Snapshot, access, ct) || p.Snapshot != await LoadSnapshot(r.CompanyId, r.ServerId, ct))
                throw Unavailable();
            row.Checkpoint("resume_dispatch"); await agents.SaveChangesAsync(ct);
            // HTTP 404 proves this legacy agent has no epoch store, so the advance cannot have persisted a marker.
            if (await Gate(row, p.Snapshot, "advance", p.Snapshot.BindingRevision!.Value + 1, ct) is not ("advanced" or "unsupported")) throw Unavailable();
            binding.ResumeVerifiedDispatch();
        }
        row.Complete();
        await agents.SaveChangesAsync(ct); // Binding revision and completed coordinator are committed together.
    }

    private async Task Observe(ManageServerAgentWorkflowCommand r, ServerAgentWorkflow row, CancellationToken ct)
    {
        if (row.State is not ("running" or "uncertain")) return;
        // Never release a running coordinator while its request may still dispatch later steps.
        // A live coordinator checks its durable state before every next checkpoint.
        var p = JsonSerializer.Deserialize<Plan>(row.PlanJson)!;
        var s = await LoadSnapshot(r.CompanyId, r.ServerId, ct);
        if (row.Step == "preflight" && s == p.Snapshot)
        {
            // Fencing the local revision excludes a delayed coordinator's first mutating checkpoint/transaction.
            row.CloseObserved("observation_recorded"); await agents.SaveChangesAsync(ct); return;
        }
        if (row.Kind == "configure" && row.Step == "preflight" &&
            (s == p.Snapshot || s.BindingId == p.BindingId && s.AttemptId == p.AttemptId && s.AttemptState == "reserved"))
        {
            row.CloseObserved("observation_recorded"); await agents.SaveChangesAsync(ct); return;
        }
        if (IsMaintenance(row.Kind))
        {
            if (row.Step == "quiesce") { await ObserveQuiescence(r, row, p, s, ct); return; }
            // Reconciliation observes the exact same operation. It does not resend maintenance steps.
            await Maintain(r, row, p, await AdministrativeAccess(r, s, ct), true, ct); return;
        }
        if (row.Kind != "configure")
        {
            if (row.Kind == "resume" && row.Step == "resume_dispatch" && s == p.Snapshot &&
                await Gate(row, s, "inspect_epoch", p.Snapshot.BindingRevision!.Value + 1, ct) is "advanced" or "unsupported")
            {
                if (!await VerifyIdentity(r.CompanyId, r.ServerId, s, await ServiceAccess(r.CompanyId, s, ct), ct) || s != await LoadSnapshot(r.CompanyId, r.ServerId, ct)) return;
                var resumed = await agents.ServerAgentBindings.SingleAsync(x => x.Id == p.BindingId && x.CompanyId == r.CompanyId, ct);
                resumed.ResumeVerifiedDispatch(); row.Complete(); await agents.SaveChangesAsync(ct); return;
            }
            if (row.Kind == "suspend" && s.SuspensionId == row.Id || row.Kind == "revoke" && s.BindingState == "revoked" ||
                row.Kind == "resume" && s.BindingState == "active" && s.BindingRevision > p.Snapshot.BindingRevision)
            { row.Complete(); await agents.SaveChangesAsync(ct); }
            return;
        }
        if (s.BindingId != p.BindingId || s.AttemptId != p.AttemptId) return;
        if (s.BindingState == "active" && s.AttemptState == "verified")
        {
            if (!await VerifyIdentity(r.CompanyId, r.ServerId, s, await ServiceAccess(r.CompanyId, s, ct), ct)) return;
            row.Complete(); await agents.SaveChangesAsync(ct); return;
        }
        // Snapshot changes other than this workflow's own checkpoints invalidate remote reconciliation.
        // Approval was pinned before dispatch. Expiry/configuration changes prohibit new execution, not observation of that exact effect.
        if (!SameAccess(p.Snapshot, s) || s.BindingState is not ("pending" or "reconciliation_required")) return;
        if (row.Step == "identity" && s.SuspensionId == null && s.AttemptState is "agent_launched" or "reconciliation_required")
        {
            if (!await transport.VerifyRunningReleaseAsync(await ServiceAccess(r.CompanyId, s, ct), p.BindingId, p.Release!, ct)) return;
            if (!await VerifyIdentity(r.CompanyId, r.ServerId, s, await ServiceAccess(r.CompanyId, s, ct), ct) || s != await LoadSnapshot(r.CompanyId, r.ServerId, ct)) return;
            var observedAttempt = await agents.ServerAgentPreparationAttempts.SingleAsync(x => x.Id == p.AttemptId && x.CompanyId == r.CompanyId, ct);
            var observedBinding = await agents.ServerAgentBindings.SingleAsync(x => x.Id == p.BindingId && x.CompanyId == r.CompanyId, ct);
            var initialized = await Gate(row, s, "initialize", checked(s.BindingRevision!.Value + 1), ct);
            if (initialized is not ("advanced" or "unsupported")) return;
            observedAttempt.ConfirmObservedIdentity(); observedBinding.ConfirmObservedPreparationIdentity(); row.Complete();
            await agents.SaveChangesAsync(ct); return;
        }
        var access = await AdministrativeAccess(r, s, ct);
        if (row.Step == "image")
        {
            var result = await transport.PrepareImageAsync(access, p.BindingId, s.AgentId!.Value, row.Id,
                p.Release! with { AllowRegistryDownload = p.DownloadImage && p.Release!.AllowRegistryDownload }, true, ct);
            if (result is not ("image_ready" or "image_rejected") || s != await LoadSnapshot(r.CompanyId, r.ServerId, ct)) return;
            row.CloseObserved(result == "image_ready" ? "image_observed" : "image_unavailable"); await agents.SaveChangesAsync(ct); return;
        }
        var credential = await agents.ServerAgentCredentials.AsNoTracking().SingleAsync(x => x.Id == s.CredentialId && x.CompanyId == r.CompanyId && x.IsActive, ct);
        var evidence = await transport.ObservePreparationAsync(access, p.BindingId, s.AgentId!.Value,
            (await agents.ServerAgentPreparationAttempts.AsNoTracking().SingleAsync(x => x.Id == p.AttemptId, ct)).LaunchExecutionId ?? p.AttemptId,
            encryption.Decrypt(credential.EncryptedValue), p.Release?.Image, p.Release?.Version, ct);
        if (s != await LoadSnapshot(r.CompanyId, r.ServerId, ct)) return;
        var attempt = await agents.ServerAgentPreparationAttempts.SingleAsync(x => x.Id == p.AttemptId && x.CompanyId == r.CompanyId, ct);
        // Only the coordinator's recorded stage selects the proof; audit text cannot promote another stage.
        if (row.Step == "credential" && evidence == "credential_observed" && attempt.State is "credential_dispatching" or "reconciliation_required")
            attempt.ConfirmObservedCredential();
        else if (row.Step == "runtime" && evidence == "runtime_observed" && attempt.State is "runtime_installing" or "reconciliation_required")
            attempt.ConfirmObservedRuntime();
        else if (row.Step == "launch" && evidence == "launch_observed" && attempt.State is "agent_launching" or "reconciliation_required")
        {
            if (!await VerifyIdentity(r.CompanyId, r.ServerId, s, await ServiceAccess(r.CompanyId, s, ct), ct) || s != await LoadSnapshot(r.CompanyId, r.ServerId, ct)) return;
            attempt.ConfirmObservedLaunch();
        }
        else if (row.Step == "ledger" && evidence is "ledger_observed" or "runtime_observed" && attempt.State is "dispatching" or "reconciliation_required")
            attempt.ConfirmReconciledLedger();
        else if (row.State != "uncertain") return;
        // Close only this coordinator after fencing it in the catalog by revision.
        // The attempt itself may remain blocked; a new plan cannot bypass that state.
        row.CloseObserved("observation_recorded");
        await agents.SaveChangesAsync(ct);
    }

    private async Task Checkpoint(ServerAgentWorkflow row, string step, CancellationToken ct)
    {
        if (!await agents.ServerAgentWorkflows.AsNoTracking().AnyAsync(x => x.Id == row.Id && x.State == "running" && x.Revision == row.Revision, ct)) throw Unavailable();
        var plan = JsonSerializer.Deserialize<Plan>(row.PlanJson)!;
        if (!SameAccess(plan.Snapshot, await LoadSnapshot(row.CompanyId, row.ServerId, ct)) || plan.Release != transport.ApprovedRelease ||
            !await authorization.HasRoleAtLeastAsync(row.CompanyId, row.RequestedByUserId, "admin", ct)) throw Unavailable();
        row.Checkpoint(step); await agents.SaveChangesAsync(ct);
    }
    private async Task Pause(ServerAgentWorkflow row, string code) { row.Pause(code); await agents.SaveChangesAsync(CancellationToken.None); }

    private async Task<ServerSshAccess> AdministrativeAccess(ManageServerAgentWorkflowCommand r, Snapshot s, CancellationToken ct)
    {
        ServerSshAccess access;
        if (r.UseSavedSshAccess)
        {
            if (r.RootPrivateKey != null || r.RootPassword != null) throw Unavailable();
            access = (await ServiceAccess(r.CompanyId, s, ct)) with { UseSudo = true };
        }
        else
        {
            if (string.IsNullOrWhiteSpace(r.RootPrivateKey) == string.IsNullOrEmpty(r.RootPassword) || r.RootPrivateKey?.Length > 32768 || r.RootPassword?.Length > 500) throw Unavailable();
            access = new(s.Host, s.Port, "root", s.Fingerprint, r.RootPrivateKey, r.RootPassword);
        }
        var permission = await accessProbe.CheckAsync(access.Host, access.Port, access.User, access.PrivateKey, access.Fingerprint, ct, access.Password);
        if (permission != AgentAdministrativeAccessStatus.Ready) throw Failure(
            "O acesso administrativo não foi confirmado. Nenhuma etapa do plano foi enviada.",
            "Administrative access was not confirmed. No plan step was dispatched.", "server.agent_administrative_access_unconfirmed");
        return access;
    }
    private async Task<ServerSshAccess> ServiceAccess(Guid company, Snapshot s, CancellationToken ct)
    {
        var secret = await context.Secrets.AsNoTracking().SingleAsync(x => x.Id == s.SshSecretId && x.CompanyId == company && x.IsActive, ct);
        if (Hash(secret.EncryptedValue) != s.SshCipherHash) throw Unavailable();
        return new(s.Host, s.Port, s.User, s.Fingerprint, encryption.Decrypt(secret.EncryptedValue));
    }
    private async Task<bool> VerifyIdentity(Guid company, Guid server, Snapshot s, ServerSshAccess access, CancellationToken ct)
    {
        if (s.BindingId == null || s.AgentId == null || s.CredentialId == null || s.AttemptId == null) return false;
        var credential = await agents.ServerAgentCredentials.AsNoTracking().SingleOrDefaultAsync(x => x.Id == s.CredentialId && x.CompanyId == company && x.IsActive, ct);
        if (credential == null || Hash(credential.EncryptedValue) != s.AgentCipherHash) return false;
        var attempt = await agents.ServerAgentPreparationAttempts.AsNoTracking().SingleAsync(x => x.Id == s.AttemptId && x.CompanyId == company, ct);
        try { return await identity.VerifyAsync(s.Host, s.Port, s.User, access.PrivateKey!, s.Fingerprint, encryption.Decrypt(credential.EncryptedValue),
            s.AgentId.Value, company, server, s.BindingId.Value, attempt.LaunchExecutionId ?? attempt.Id, ct); }
        catch (Exception) when (!ct.IsCancellationRequested) { return false; }
    }
    private async Task<Snapshot> LoadSnapshot(Guid company, Guid serverId, CancellationToken ct)
    {
        var server = await context.Servers.AsNoTracking().SingleAsync(x => x.Id == serverId && x.CompanyId == company && x.IsActive, ct);
        await ServerBootstrapGuard.EnsureResolvedAsync(bootstrap, company, serverId, ct);
        if (server.SshUser != "db-pitr-agent" || server.SshKeySecretId == null || server.HostKeyFingerprint == null) throw Unavailable();
        var secret = await context.Secrets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == server.SshKeySecretId && x.CompanyId == company && x.IsActive, ct) ?? throw Unavailable();
        var binding = await agents.ServerAgentBindings.AsNoTracking().Where(x => x.CompanyId == company && x.ServerId == serverId && x.IsActive)
            .OrderByDescending(x => x.State != "revoked").ThenByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);
        var completedBootstrap = await bootstrap.ServerBootstrapOperations.AsNoTracking().Where(x => x.CompanyId == company && x.ServerId == serverId &&
            x.State == ServerBootstrapState.Completed).Take(2).ToListAsync(ct);
        if (completedBootstrap.Count != 1 || completedBootstrap[0].ServiceKeySecretId != secret.Id || completedBootstrap[0].ExpectedFingerprint != server.HostKeyFingerprint ||
            server.Host != (binding?.VerifiedTransportHost ?? completedBootstrap[0].Host) ||
            server.SshPort != (binding?.VerifiedTransportPort ?? completedBootstrap[0].SshPort)) throw Unavailable();
        var attempt = binding == null ? null : await agents.ServerAgentPreparationAttempts.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == company &&
            x.ServerId == serverId && x.BindingId == binding.Id && x.IsActive, ct);
        if (attempt != null && (attempt.SshKeySecretId != secret.Id || attempt.ExpectedFingerprint != server.HostKeyFingerprint ||
            attempt.Host != completedBootstrap[0].Host || attempt.SshPort != completedBootstrap[0].SshPort || attempt.SshUser != server.SshUser)) throw Unavailable();
        var credential = binding == null ? null : await agents.ServerAgentCredentials.AsNoTracking().SingleOrDefaultAsync(x => x.Id == binding.CredentialId && x.CompanyId == company && x.IsActive, ct);
        if (binding != null && credential == null) throw Unavailable();
        return new(server.Host, server.SshPort, server.SshUser, server.HostKeyFingerprint, secret.Id, Hash(secret.EncryptedValue),
            binding?.Id, binding?.Revision, binding?.TransportRevision, binding?.State, binding?.AgentInstanceId, binding?.CredentialId,
            credential == null ? null : Hash(credential.EncryptedValue), attempt?.Id, attempt?.Revision, attempt?.State, binding?.SuspensionOperationId);
    }
    private async Task Authorize(Guid company, Guid user, Guid server, CancellationToken ct)
    {
        if (company == Guid.Empty || user == Guid.Empty || server == Guid.Empty || !await authorization.HasRoleAtLeastAsync(company, user, "admin", ct)) throw new ForbiddenException();
        if (!await context.Servers.AsNoTracking().AnyAsync(x => x.Id == server && x.CompanyId == company && x.IsActive, ct)) throw Unavailable();
    }
    private static bool SameAccess(Snapshot a, Snapshot b) => a.Host == b.Host && a.Port == b.Port && a.User == b.User &&
        a.Fingerprint == b.Fingerprint && a.SshSecretId == b.SshSecretId && a.SshCipherHash == b.SshCipherHash;
    private static string Hash<T>(T value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value))));
    private static string[] Effects(string kind, Plan p)
    {
        string[] effects = kind switch {
        "configure" => new[] { "control_files", "agent_credential", "agent_container", "docker_administrative_access", "identity_verification" }
            .Concat(p.InstallDocker ? new[] { "install_docker_if_missing", "docker_initial_network_policy" } : Array.Empty<string>())
            .Concat(p.DownloadImage ? new[] { "download_approved_image" } : Array.Empty<string>()).ToArray(),
        "suspend" => ["block_new_dispatches", "preserve_remote_work"],
        "resume" => ["verify_identity", "enable_new_dispatches", "preserve_historical_job_targets"],
        "rotate_ssh" => ["operation_control_records", "suspend_dispatch", "add_service_key", "verify_new_service_key", "switch_encrypted_reference", "retire_old_service_key"],
        "rotate_agent" => ["operation_control_records", "suspend_dispatch", "restart_agent_only", "rotate_agent_credential", "verify_identity", "preserve_databases"],
        "update" => new[] { "operation_control_records", "suspend_dispatch", "approved_image_only", "stop_and_preserve_previous_agent", "start_updated_agent", "verify_identity", "no_automatic_rollback" }
            .Concat(p.DownloadImage ? new[] { "download_approved_image" } : Array.Empty<string>()).ToArray(),
        "rollback" => ["operation_control_records", "suspend_dispatch", "approved_image_only", "restore_verified_previous_agent", "verify_identity", "preserve_databases"],
        "uninstall" => ["operation_control_records", "suspend_dispatch", "stop_remove_owned_agent_only", "revoke_catalog_binding", "protection_disconnected", "preserve_credentials_controls_and_data"],
        _ => ["revoke_catalog_binding", "remote_credentials_not_removed", "preserve_remote_work"]
        };
        if (IsMaintenance(kind)) effects = effects.Append("agent_quiescence_fence").ToArray();
        if (kind is "configure" or "update" or "rollback" && !p.DownloadImage && p.Release?.ArchiveSha256 != null)
            effects = effects.Append("import_approved_offline_image").ToArray();
        return effects;
    }
    private static BusinessException Unavailable() => Failure("O plano está vencido, indisponível ou os dados do servidor mudaram. Atualize o estado e preserve a operação existente.",
        "The plan expired, is unavailable, or server details changed. Refresh status and preserve the existing operation.", "server.agent_workflow_unavailable");
    private static BusinessException Failure(string pt, string en, string code) => new(LocalizedText.Select(pt, en), code);
}
