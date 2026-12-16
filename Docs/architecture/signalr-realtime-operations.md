# SignalR Real-Time para Operações de Backup/PITR

**Status:** Planejamento
**Criado:** 2026-06-06
**Prioridade:** Alta (valor empresarial premium)

---

## 1. Contexto e Motivação

O sistema atualmente executa operações críticas de backup e restore/PITR de forma assíncrona via Hangfire, mas o frontend depende de **polling HTTP** (a cada 3-5s) para acompanhar o progresso. Isso gera:

- Experiência de usuário inferior ("aguarde..." sem feedback granular)
- Carga desnecessária na API em cenários de múltiplas operações paralelas
- Impossibilidade de mostrar progresso detalhado (etapas, %, logs em tempo real)

Para empresas com SLA rigoroso, backups grandes (100GB+) e múltiplos restores simultâneos, **feedback em tempo real é diferencial competitivo**.

---

## 2. Estado Atual

### 2.1 SignalR existente

| Componente | Localização | Uso |
|---|---|---|
| `JobLogHub` | `Api/Hubs/JobLogHub.cs` | Hub em `/hubs/job-logs` |
| `IJobLogPublisher` | `Application/Interfaces/` | Interface para publicar eventos |
| `JobLogPublisher` | `Api/Services/JobLogPublisher.cs` | Implementação via `IHubContext` |
| `JobDetailPage.tsx` | `web/src/pages/` | Único consumer frontend |

**Limitação:** `IJobLogPublisher` está registrado apenas na API. O Worker (onde backup/restore executam) não tem acesso ao `IHubContext`.

### 2.2 Operações sem real-time

| Operação | Entidade | Execução | Tracking atual |
|---|---|---|---|
| Backup completo | `Backup` | `ExecuteBackupAsync` (Worker) | Polling 3s |
| Restore/PITR | `RestoreJob` | `ExecuteRestoreAsync` (Worker) | Polling 3s |
| Clone | `RestoreJob` (IsClone) | `ExecuteRestoreAsync` (Worker) | Polling 3s |
| Apply policy | — | Síncrono na API | HTTP response |
| Restart container | — | Síncrono na API | HTTP response |

### 2.3 Gap estrutural

- `Backup` e `RestoreJob` armazenam logs como string bruta (`Logs` property)
- Não têm `LogEvents` estruturados como `JobExecution`
- Worker não tem `AddSignalR()` nem `IHubContext`

---

## 3. Decisão Arquitetural

### Opções avaliadas

| Opção | Descrição | Prós | Contras |
|---|---|---|---|
| **A) Worker como SignalR Client** | Worker conecta no hub da API via `HubConnection` | Simples, sem infra extra, reconexão automática | Se API cair, Worker perde conexão temporariamente |
| B) Worker via HTTP na API | Endpoint interno `/internal/events` que publica no hub | Mais simples ainda | Latência extra, polling disfarçado |
| C) Redis backplane | Ambos conectam ao Redis, Worker publica, API distribui | Escalável, desacoplado | Requer Redis, config extra |

### Decisão: Opção A

Worker como SignalR Client. Justificativa:
- Não adiciona infraestrutura
- `withAutomaticReconnect()` resolve quedas temporárias
- Padrão recomendado pela Microsoft para cenários service-to-service
- Autenticação via API key no header

---

## 4. Fases de Implementação

### Fase 1 — Infraestrutura de eventos (Backend)

**Objetivo:** Criar abstração genérica para publicação de eventos operacionais.

#### 1.1 DTO de evento

Criar em `Application/DTOs/OperationEvent.cs`:

```csharp
public class OperationEvent
{
    public string Type { get; set; }           // "backup", "restore", "policy"
    public string EntityId { get; set; }       // BackupId, RestoreJobId
    public string Step { get; set; }           // "started", "fetching", "applying_wals", "completed", "failed"
    public string Message { get; set; }        // Mensagem legível
    public int? Progress { get; set; }         // 0-100 se aplicável
    public string? LogLevel { get; set; }      // "info", "warn", "error"
    public Dictionary<string, object>? Metadata { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}
```

#### 1.2 Interface

Criar em `Application/Interfaces/IOperationEventPublisher.cs`:

```csharp
public interface IOperationEventPublisher
{
    Task PublishAsync(OperationEvent evt);
}
```

#### 1.3 Implementação na API

Criar em `Api/Services/OperationEventPublisher.cs`:

```csharp
public class ApiOperationEventPublisher : IOperationEventPublisher
{
    private readonly IHubContext<JobLogHub> _hubContext;
    
    public async Task PublishAsync(OperationEvent evt)
    {
        await _hubContext.Clients.Group(evt.EntityId)
            .SendAsync("ReceiveOperationEvent", evt);
    }
}
```

#### 1.4 Implementação no Worker

Criar em `Worker/Services/WorkerOperationEventPublisher.cs`:

```csharp
public class WorkerOperationEventPublisher : IOperationEventPublisher, IDisposable
{
    private HubConnection _connection;
    private readonly string _apiBaseUrl;
    private readonly string _apiKey;
    
    public WorkerOperationEventPublisher(IConfiguration config)
    {
        _apiBaseUrl = config["Api:BaseUrl"];
        _apiKey = config["Api:InternalKey"];
    }
    
    public async Task StartAsync(CancellationToken ct)
    {
        _connection = new HubConnectionBuilder()
            .WithUrl($"{_apiBaseUrl}/hubs/job-logs", options =>
            {
                options.Headers["X-Internal-Key"] = _apiKey;
            })
            .WithAutomaticReconnect(new[] { TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10) })
            .Build();
        
        await _connection.StartAsync(ct);
    }
    
    public async Task PublishAsync(OperationEvent evt)
    {
        if (_connection.State != HubConnectionState.Connected)
            return; // Fallback: evento só persiste no DB, frontend faz polling
        
        await _connection.SendAsync("PublishOperationEvent", evt);
    }
    
    public void Dispose() => _connection?.DisposeAsync().AsTask().Wait();
}
```

#### 1.5 Hub: aceitar eventos do Worker

Adicionar método em `JobLogHub.cs`:

```csharp
public async Task PublishOperationEvent(OperationEvent evt)
{
    // Valida se conexão é do Worker (via claim ou header)
    if (!Context.User?.IsInRole("Worker") == true)
        throw new HubException("Unauthorized");
    
    await Clients.Group(evt.EntityId).SendAsync("ReceiveOperationEvent", evt);
}
```

#### 1.6 Registro nos Program.cs

**API** (`Api/Program.cs`):
```csharp
builder.Services.AddScoped<IOperationEventPublisher, ApiOperationEventPublisher>();
```

**Worker** (`Worker/Program.cs`):
```csharp
builder.Services.AddSingleton<WorkerOperationEventPublisher>();
builder.Services.AddSingleton<IOperationEventPublisher>(sp => sp.GetRequiredService<WorkerOperationEventPublisher>());

// No hosted service de startup:
await sp.GetRequiredService<WorkerOperationEventPublisher>().StartAsync(ct);
```

#### 1.7 Autenticação Worker → Hub

Adicionar claim `Worker` no `JwtBearerEvents.OnMessageReceived` se header `X-Internal-Key` for válido:

```csharp
if (context.Request.Headers.TryGetValue("X-Internal-Key", out var key) && 
    key == config["Api:InternalKey"])
{
    context.Principal = new ClaimsPrincipal(new ClaimsIdentity(new[] { 
        new Claim(ClaimTypes.Role, "Worker") 
    }, "WorkerAuth"));
}
```

**Arquivos afetados:** ~6
**Complexidade:** Média

---

### Fase 2 — Eventos de Backup

**Objetivo:** Instrumentar `ExecuteBackupAsync` para publicar eventos em cada etapa.

#### 2.1 Etapas a publicar

| Step | Message | Quando |
|---|---|---|
| `started` | "Iniciando backup completo" | Início do job |
| `preparing` | "Preparando ambiente de backup" | Antes de gerar preview |
| `running_backup` | "Executando backup-push" | Durante `ExecuteCommandAsync` |
| `pushing_wals` | "Enviando WALs pendentes" | Após backup base |
| `verifying` | "Verificando integridade" | Validação do backup |
| `completed` | "Backup concluído ({size}, {duration})" | Sucesso |
| `failed` | "Falha: {error}" | Exceção |

#### 2.2 Instrumentação

Em `BackgroundJobService.ExecuteBackupAsync`:

```csharp
await _eventPublisher.PublishAsync(new OperationEvent
{
    Type = "backup",
    EntityId = backup.Id.ToString(),
    Step = "started",
    Message = "Iniciando backup completo"
});

// ... antes de ExecuteCommandAsync
await _eventPublisher.PublishAsync(new OperationEvent
{
    Type = "backup",
    EntityId = backup.Id.ToString(),
    Step = "running_backup",
    Message = "Executando backup-push"
});

// ... no catch
await _eventPublisher.PublishAsync(new OperationEvent
{
    Type = "backup",
    EntityId = backup.Id.ToString(),
    Step = "failed",
    Message = $"Falha: {ex.Message}",
    LogLevel = "error"
});
```

**Arquivos afetados:** 1-2 (`BackgroundJobService.cs`)
**Complexidade:** Baixa

---

### Fase 3 — Eventos de Restore/PITR

**Objetivo:** Instrumentar `ExecuteRestoreAsync` com granularidade maior (restore tem mais etapas).

#### 3.1 Etapas a publicar

| Step | Message | Quando |
|---|---|---|
| `started` | "Iniciando restore pontual" | Início do job |
| `cloning` | "Criando clone do container" | Se `IsClone` |
| `fetching_backup` | "Buscando backup base do storage" | `GetRestorePreviewAsync` |
| `applying_wals` | "Aplicando WALs até {target_time}" | Durante restore |
| `configuring` | "Configuring PostgreSQL" | Ajustes pós-restore |
| `validating` | "Validando integridade" | Se `IsValidation` |
| `completed` | "Restore concluído em {duration}" | Sucesso |
| `failed` | "Falha: {error}" | Exceção |
| `failover` | "Tentando storage secundário" | Se storage primário falhar |

#### 3.2 Instrumentação

Mesmo padrão da Fase 2, adaptado para as etapas de restore.

**Arquivos afetados:** 1-2 (`BackgroundJobService.cs`)
**Complexidade:** Baixa

---

### Fase 4 — Eventos de Policy/Restart

**Objetivo:** Dar feedback durante apply de policy (que pode envolver restart).

#### 4.1 Etapas a publicar

| Step | Message | Quando |
|---|---|---|
| `applying` | "Aplicando configurações de arquivamento" | `ApplyBackupPolicySettingsAsync` |
| `restarting` | "Reiniciando container para ativar archive_mode" | Antes de `RestartDatabaseContainerAsync` |
| `ready` | "PITR ativo" | Sucesso |
| `failed` | "Falha ao aplicar policy: {error}" | Exceção |

#### 4.2 Instrumentação

Em `CreateBackupPolicyCommand.cs` e `UpdateBackupPolicyCommand.cs`:

```csharp
await _eventPublisher.PublishAsync(new OperationEvent
{
    Type = "policy",
    EntityId = database.Id.ToString(),
    Step = "applying",
    Message = "Aplicando configurações de arquivamento"
});
```

**Nota:** Estes comandos rodam na API (síncrono), então usam `ApiOperationEventPublisher` diretamente.

**Arquivos afetados:** 2-3 (Commands + possivelmente Orchestrator)
**Complexidade:** Baixa

---

### Fase 5 — Frontend: hook e componentes

**Objetivo:** Criar abstração reutilizável para consumir eventos em tempo real.

#### 5.1 Hook `useOperationEvents`

Criar em `web/src/hooks/useOperationEvents.ts`:

```typescript
interface OperationStep {
  step: string;
  message: string;
  timestamp: string;
  progress?: number;
  logLevel?: string;
}

interface UseOperationEventsResult {
  currentStep: OperationStep | null;
  steps: OperationStep[];
  status: 'idle' | 'running' | 'completed' | 'failed';
  isLive: boolean;
  error: string | null;
}

export function useOperationEvents(
  entityId: string,
  type: 'backup' | 'restore' | 'policy'
): UseOperationEventsResult {
  const [steps, setSteps] = useState<OperationStep[]>([]);
  const [status, setStatus] = useState<'idle' | 'running' | 'completed' | 'failed'>('idle');
  const [isLive, setIsLive] = useState(false);
  
  useEffect(() => {
    const connection = new HubConnectionBuilder()
      .withUrl(getHubUrl())
      .withAutomaticReconnect()
      .build();
    
    connection.start().then(() => {
      setIsLive(true);
      connection.invoke('JoinJobGroup', entityId);
      
      connection.on('ReceiveOperationEvent', (evt: OperationEvent) => {
        if (evt.Type !== type) return;
        
        setSteps(prev => [...prev, {
          step: evt.Step,
          message: evt.Message,
          timestamp: evt.Timestamp,
          progress: evt.Progress,
          logLevel: evt.LogLevel
        }]);
        
        if (evt.Step === 'completed') setStatus('completed');
        else if (evt.Step === 'failed') setStatus('failed');
        else if (evt.Step === 'started') setStatus('running');
      });
    });
    
    return () => {
      connection.invoke('LeaveJobGroup', entityId);
      connection.stop();
    };
  }, [entityId, type]);
  
  return {
    currentStep: steps[steps.length - 1] || null,
    steps,
    status,
    isLive,
    error: status === 'failed' ? steps[steps.length - 1]?.message : null
  };
}
```

#### 5.2 Componente `<OperationProgress>`

Criar em `web/src/components/OperationProgress.tsx`:

```typescript
interface OperationProgressProps {
  steps: OperationStep[];
  currentStep: OperationStep | null;
  status: 'idle' | 'running' | 'completed' | 'failed';
  isLive: boolean;
}

export function OperationProgress({ steps, currentStep, status, isLive }: OperationProgressProps) {
  return (
    <div className="space-y-2">
      <div className="flex items-center gap-2">
        <Badge variant={status === 'running' ? 'default' : status === 'completed' ? 'success' : 'destructive'}>
          {isLive && <span className="animate-pulse mr-1">●</span>}
          {status === 'running' ? 'Em andamento' : status === 'completed' ? 'Concluído' : 'Falhou'}
        </Badge>
        {currentStep?.progress && (
          <span className="text-sm text-muted-foreground">{currentStep.progress}%</span>
        )}
      </div>
      
      <div className="space-y-1">
        {steps.map((step, i) => (
          <div key={i} className={cn(
            "flex items-start gap-2 text-sm",
            step.logLevel === 'error' && "text-destructive"
          )}>
            <span className="text-muted-foreground font-mono text-xs">
              {new Date(step.timestamp).toLocaleTimeString()}
            </span>
            <span>{step.message}</span>
          </div>
        ))}
      </div>
    </div>
  );
}
```

#### 5.3 Integração nas páginas

**`DatabaseDetail.tsx`:**
```typescript
// No topo do componente
const { steps, currentStep, status, isLive } = useOperationEvents(
  databaseId,
  activeBackupId ? 'backup' : activeRestoreId ? 'restore' : 'policy'
);

// Na UI, acima da lista de backups
{status === 'running' && (
  <Card>
    <CardHeader>
      <CardTitle>Operação em andamento</CardTitle>
    </CardHeader>
    <CardContent>
      <OperationProgress steps={steps} currentStep={currentStep} status={status} isLive={isLive} />
    </CardContent>
  </Card>
)}
```

**`JobDetailPage.tsx`:**
- Estender para funcionar com `Backup` e `RestoreJob` (hoje só `JobExecution`)
- Usar `useOperationEvents` para merge com logs existentes

**`JobsPage.tsx`:**
- Atualizar status de jobs ativos em tempo real
- Remover polling de 5s

**Arquivos afetados:** 4-6
**Complexidade:** Alta

---

### Fase 6 — Limpeza e otimização

**Objetivo:** Remover polling redundante, manter fallback.

#### 6.1 Remover polling

- `DatabaseDetail.tsx`: remover `refetchInterval: 3000` de backups
- `JobsPage.tsx`: remover `refetchInterval: 5000` de jobs
- `useOperational.ts`: remover polling de `useJob` e `useJobs`

#### 6.2 Fallback inteligente

Se SignalR desconectar por >30s, reativar polling temporariamente:

```typescript
const shouldPoll = !isLive || status === 'idle';
const { data } = useQuery({
  queryKey: ['backup', backupId],
  queryFn: () => fetchBackup(backupId),
  refetchInterval: shouldPoll ? 3000 : false
});
```

**Arquivos afetados:** 2-3
**Complexidade:** Baixa

---

## 5. Estima de Esforço

| Fase | Complexidade | Arquivos ~ | Tempo estimado |
|---|---|---|---|
| 1. Infraestrutura | Média | 6 | 4-6h |
| 2. Backup events | Baixa | 2 | 2-3h |
| 3. Restore events | Baixa | 2 | 2-3h |
| 4. Policy events | Baixa | 3 | 1-2h |
| 5. Frontend | Alta | 5 | 6-8h |
| 6. Limpeza | Baixa | 3 | 1-2h |
| **Total** | | **~21** | **16-24h** |

---

## 6. Critérios de Aceite

### Funcionais
- [ ] Backup em andamento mostra progresso em tempo real em `DatabaseDetail`
- [ ] Restore/PITR mostra etapas granulares (fetching, applying WALs, configuring)
- [ ] Apply de policy mostra status de restart se necessário
- [ ] `JobDetailPage` funciona para backup/restore (não só generic jobs)
- [ ] `JobsPage` atualiza status sem polling
- [ ] Se SignalR cair, polling reativa automaticamente como fallback
- [ ] Toast notification quando operação conclui ou falha

### Não-funcionais
- [ ] Latência evento → UI < 500ms
- [ ] Worker reconecta automaticamente se API reiniciar
- [ ] Sem vazamento de memória em conexões SignalR de longa duração
- [ ] Autenticação Worker → Hub via API key (não exposta no frontend)

### Testes
- [ ] Teste de integração: Worker publica evento → API recebe → frontend exibe
- [ ] Teste de resiliência: API reinicia → Worker reconecta → eventos voltam a fluir
- [ ] Smoke test: criar backup → ver progresso em tempo real

---

## 7. Riscos e Mitigações

| Risco | Impacto | Mitigação |
|---|---|---|
| Worker não conecta no hub (firewall, auth) | Sem real-time | Fallback para polling, logs de erro claros |
| SignalR desconecta durante operação longa | Perde eventos | Reconexão automática + fallback polling |
| Múltiplos Workers publicando no mesmo hub | Conflito de eventos | Cada Worker publica apenas seus próprios jobs |
| Hub sobrecarregado com muitas conexões | Latência alta | Limitar conexões por Worker, usar Redis backplane se escalar |

---

## 8. Próximos Passos

1. Validar este planejamento com stakeholders
2. Decidir sobre autenticação Worker (API key vs JWT service-to-service)
3. Implementar Fase 1 (infraestrutura) como spike técnico
4. Validar com POC: 1 evento de backup → frontend
5. Se POC ok, implementar Fases 2-6 em sequência

---

## 9. Referências

- [SignalR documentation](https://learn.microsoft.com/aspnet/core/signalr/introduction)
- [SignalR background services](https://learn.microsoft.com/aspnet/core/signalr/background-services)
- [HubContext in minimal APIs](https://learn.microsoft.com/aspnet/core/signalr/hubcontext)
