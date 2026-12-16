# Guia de Arquitetura: DDD Monolitico Moderno com CQRS

Este documento descreve a arquitetura do `DunckOps` e compara as decisoes adotadas com a arquitetura de referencia do projeto `api-desafio-ccs`.

Ambos os projetos seguem a mesma base conceitual:

- Monolito modular
- Domain-Driven Design em camadas
- CQRS com MediatR
- Entity Framework Core
- PostgreSQL
- Separacao entre API, Application, Domain e Infrastructure

A diferenca principal esta no estilo de implementacao. O `api-desafio-ccs` segue um DDD mais classico/tradicional, com repositories, Unit of Work explicito, projeto central de DI e muitos tipos auxiliares. O `DunckOps` usa uma abordagem mais moderna e pragmatica, reduzindo boilerplate e usando melhor as abstracoes nativas do EF Core e do ASP.NET moderno.

## Visao Rapida

| Tema | `api-desafio-ccs` | `DunckOps` |
| --- | --- | --- |
| API | Controllers MVC | Minimal APIs organizadas por endpoints |
| CQRS | `CommandInput`, `CommandResult`, `ICommandHandler`, `IQueryHandler` | `record` + `IRequest<T>` + `IRequestHandler<TRequest,TResponse>` |
| Persistencia | Repositories por entidade + `IUnitOfWork` | `IApplicationDbContext` com `DbSet<T>` e `SaveChangesAsync` |
| DI | Projeto central `DesafioBiblico.DI` | DI vertical por camada: `AddApplication()` e `AddInfrastructure()` |
| Entidades | Base `Entidade`, `IEntidade`, auditoria automatica no `DbContext` | Entidades simples por agregado, configuracao no Infrastructure |
| Consultas | Repository expoe `IQueryable` | Handler usa `DbSet<T>` diretamente via interface |
| Erros de negocio | `Notifier` + `MediatorResult` + `BaseController.HandleResult` | Exceptions tipadas + `GlobalExceptionHandler` + `ProblemDetails` |
| Validacao | Pipeline retorna result invalido | FluentValidation no pipeline, erro vira `ProblemDetails` estruturado |
| Notificacao operacional | Notifier pode acionar Telegram em BadRequest | `IErrorNotificationService` preparado para Slack/Sentry, acionado seletivamente |
| Boilerplate | Alto | Baixo |
| Produtividade | Mais passos por feature | Menos arquivos e menos cadastro manual |

## Estrutura de Camadas

### Modelo classico da referencia

O `api-desafio-ccs` usa mais projetos e uma camada de composicao central:

```text
DesafioBiblico.Api
DesafioBiblico.Application
DesafioBiblico.Core
DesafioBiblico.Domain
DesafioBiblico.Infra.Data
DesafioBiblico.Infra.Email
DesafioBiblico.DI
```

Esse modelo favorece separacao formal e padronizacao rigida. A contrapartida e que uma feature simples costuma atravessar muitos arquivos: input, result, handler, interface de repository, implementacao do repository, registro no DI e, muitas vezes, mapeamentos auxiliares.

### Modelo atual do `DunckOps`

O projeto atual usa uma separacao mais enxuta:

```text
DunckOps.Api
DunckOps.Application
DunckOps.Domain
DunckOps.Infrastructure
```

Responsabilidades:

- `Api`: entrada HTTP, autenticacao, Swagger, middlewares, Hangfire dashboard e mapeamento de endpoints.
- `Application`: casos de uso, commands, queries, handlers, validadores, contratos de servicos e `IApplicationDbContext`.
- `Domain`: entidades e enums de negocio.
- `Infrastructure`: EF Core, configuracoes de entidades, migrations e implementacoes concretas de servicos externos.

Decisao adotada: manter o monolito modular, mas remover camadas que apenas repassam chamadas sem adicionar regra de negocio.

## Fluxo de Desenvolvimento

### Fluxo classico

Para criar uma feature com persistencia no modelo classico, normalmente sao criados ou alterados:

1. Entidade no `Domain`
2. Interface no `Domain/Interfaces/Repositories`
3. Implementacao em `Infra.Data/Repositories`
4. Registro manual no projeto de DI
5. Input do command/query
6. Result ou item de retorno
7. Handler
8. Controller/action
9. Mapping do EF Core

Exemplo real da referencia:

```csharp
public interface IUsuarioSistemaRepository : IGenericRepository<UsuarioSistema>
{
    Task<List<Guid>> ObterIdsDaPatrocinadorsVinculadas(Guid? usuarioSistemaId);
}
```

```csharp
public class UsuarioSistemaRepository
    : GenericRepository<UsuarioSistema>, IUsuarioSistemaRepository
{
    public UsuarioSistemaRepository(DesafioBiblicoContext context) : base(context)
    {
    }
}
```

O padrao e claro, mas cada nova entidade tende a exigir uma interface e uma classe mesmo quando nao existe comportamento especifico.

### Fluxo atual

No `DunckOps`, uma feature CRUD ou uma operacao de leitura geralmente precisa de:

1. Command ou Query
2. Handler
3. Endpoint
4. Ajuste de entidade/configuracao somente quando ha novo modelo de dados

Exemplo real:

```csharp
public record CreateProjectCommand(
    string CompanyId,
    string UserId,
    string Name,
    string Slug) : IRequest<string>;
```

```csharp
public class CreateProjectCommandHandler
    : IRequestHandler<CreateProjectCommand, string>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;

    public async Task<string> Handle(
        CreateProjectCommand request,
        CancellationToken cancellationToken)
    {
        if (!await _authorizationService.HasRoleAtLeastAsync(
            request.CompanyId,
            request.UserId,
            "admin",
            cancellationToken))
        {
            throw new Exception("Forbidden");
        }

        var project = new Project
        {
            Id = Guid.NewGuid(),
            CompanyId = request.CompanyId,
            Name = request.Name,
            Slug = request.Slug,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        _context.Projects.Add(project);
        await _context.SaveChangesAsync(cancellationToken);

        return project.Id;
    }
}
```

O handler acessa o caso de uso completo: autorizacao, criacao da entidade, persistencia e retorno. Nao ha repository intermediario apenas para chamar `Add` e `SaveChangesAsync`.

## Repositories Tradicionais vs `IApplicationDbContext`

### Referencia: repository generico + Unit of Work

No `api-desafio-ccs`, o repository generico encapsula o EF Core:

```csharp
public interface IGenericRepository<TEntity>
    where TEntity : class, IEntidade
{
    IUnitOfWork UnitOfWork { get; }
    void Add(TEntity entity);
    IQueryable<TEntity> Get();
    IQueryable<TEntity> GetAsNoTracking();
    Task<TEntity> GetByIdAsync(Guid id);
    void Update(TEntity entity);
    void Remove(TEntity entity);
}
```

```csharp
public abstract class GenericRepository<TEntity> : IGenericRepository<TEntity>
    where TEntity : class, IEntidade
{
    private readonly DesafioBiblicoContext _context;

    public IUnitOfWork UnitOfWork => _context;

    public IQueryable<TEntity> Get() => _context.Set<TEntity>().AsTracking();
    public IQueryable<TEntity> GetAsNoTracking() => Get().AsNoTracking();
    public void Add(TEntity entity) => _context.Add(entity);
}
```

Ponto positivo: padroniza acesso a dados e centraliza transacoes.

Ponto negativo: o repository frequentemente vira uma camada de repasse para o proprio EF Core. Como ele tambem expoe `IQueryable`, a abstracao nao isola totalmente o ORM; ela apenas adiciona mais uma indirecao.

### Projeto atual: `IApplicationDbContext`

No `DunckOps`, a aplicacao depende de uma interface que representa o contexto necessario para os casos de uso:

```csharp
public interface IApplicationDbContext
{
    DbSet<DatabaseInstance> DatabaseInstances { get; }
    DbSet<Backup> Backups { get; }
    DbSet<Project> Projects { get; }
    DbSet<Company> Companies { get; }
    DbSet<User> Users { get; }
    DbSet<AuditLog> AuditLogs { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken);
}
```

```csharp
public class ApplicationDbContext : DbContext, IApplicationDbContext
{
    public DbSet<Project> Projects { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(
            typeof(ApplicationDbContext).Assembly);
    }
}
```

Decisao adotada: tratar o EF Core como a abstracao de persistencia do monolito. O `DbContext` ja implementa Unit of Work e `DbSet<T>` ja funciona como repository por agregado.

Trade-off: a camada `Application` conhece tipos do EF Core (`DbSet<T>`, `AsNoTracking`, `ToListAsync`). Isso e uma decisao consciente para ganhar produtividade e consultas mais expressivas. A aplicacao continua sem depender do `ApplicationDbContext` concreto, do provider PostgreSQL ou das migrations.

## Consultas e Projecoes

### Consulta no modelo classico

Exemplo real da referencia:

```csharp
var query = _repository
    .GetAsNoTracking()
    .Include(x => x.Usuario)
    .AsQueryable();

query = ApplyFilters(query, request);

var (result, pagination) = await query
    .Select(x => new ObterUsuarioSistemaQueryPaginatedItem
    {
        Id = x.Id,
        NomeCompleto = x.Usuario.NomeCompleto,
        Email = x.Usuario.Email,
        Status = x.Status.ToString(),
        NivelAcesso = Convert.ToInt32(x.Usuario.NivelAcesso),
    })
    .PaginateAsync(request.PageNumber, request.PageSize, cancellationToken);
```

Mesmo usando repository, a query continua sendo escrita com LINQ e EF Core. Isso confirma que, na pratica, o repository nao substitui o ORM para consultas mais especificas.

### Consulta no modelo atual

Exemplo real do `DunckOps`:

```csharp
var projectsQuery = _context.Projects
    .AsNoTracking()
    .Where(p => p.CompanyId == request.CompanyId);

var projects = await projectsQuery
    .OrderByDescending(p => p.CreatedAt)
    .ToListAsync(cancellationToken);
```

A consulta fica no handler, onde o requisito esta sendo implementado. Isso facilita enxergar filtros, autorizacao, ordenacao e projecao em um unico lugar.

Regra pratica do projeto: consultas devem retornar DTOs ou records especificos do caso de uso, evitando carregar grafo completo de entidades quando uma projecao resolve.

## Commands, Queries e Handlers

### Referencia: mais tipos por operacao

O `api-desafio-ccs` separa cada operacao em classes como `Input`, `Result` e `Handler`:

```csharp
public class CriarUsuarioSistemaCommandInput
    : CommandInput<CriarUsuarioSistemaCommandResult>
{
    public string Email { get; set; }
    public string Senha { get; set; }
    public string Nome { get; set; }
}
```

```csharp
public class CriarUsuarioSistemaCommandHandler
    : ICommandHandler<CriarUsuarioSistemaCommandInput,
        CriarUsuarioSistemaCommandResult>
{
    private readonly IUsuarioSistemaRepository _usuarioSistemaRepository;

    public async Task<CriarUsuarioSistemaCommandResult> Handle(
        CriarUsuarioSistemaCommandInput request,
        CancellationToken cancellationToken)
    {
        await _usuarioSistemaRepository.UnitOfWork.BeginTransaction(cancellationToken);
        _usuarioSistemaRepository.Add(usuarioSistema);
        await _usuarioSistemaRepository.UnitOfWork.SaveChangesAsync(cancellationToken);
        await _usuarioSistemaRepository.UnitOfWork.CommitTransactionAsync(cancellationToken);
    }
}
```

Esse formato e util quando o projeto exige um framework interno de notificacoes, logs, validacoes e resultados padronizados. O custo e aumentar a quantidade de arquivos e conceitos que o desenvolvedor precisa conhecer.

### Projeto atual: MediatR direto

O `DunckOps` usa os contratos nativos do MediatR:

```csharp
public record StartBackupCommand(
    string DatabaseInstanceId,
    string BackupType) : IRequest<string>;
```

```csharp
public class StartBackupCommandHandler
    : IRequestHandler<StartBackupCommand, string>
{
    public Task<string> Handle(
        StartBackupCommand request,
        CancellationToken cancellationToken)
    {
        var jobId = _backgroundJobService.EnqueueBackupJob(
            request.DatabaseInstanceId,
            request.BackupType);

        return Task.FromResult(jobId);
    }
}
```

Decisao adotada: usar `record` para comandos e queries simples, evitando `Input` e `Result` quando eles nao agregam semantica. Quando o retorno tem estrutura propria, o projeto usa DTOs/records especificos do caso de uso.

## Injecao de Dependencia

### Referencia: DI centralizada

O `api-desafio-ccs` concentra registros em `DesafioBiblico.DI`:

```csharp
private static IServiceCollection AddRepositories(this IServiceCollection services)
{
    services.AddScoped<IUsuarioRepository, UsuarioRepository>();
    services.AddScoped<IUsuarioAppRepository, UsuarioAppRepository>();
    services.AddScoped<IUsuarioSistemaRepository, UsuarioSistemaRepository>();
    services.AddScoped<IPlanoRepository, PlanoRepository>();
    services.AddScoped<IPedidoOracaoRepository, PedidoOracaoRepository>();

    return services;
}
```

Vantagem: existe um ponto unico para enxergar a composicao inteira.

Desvantagem: o projeto de DI passa a conhecer detalhes de varias camadas e precisa ser atualizado com frequencia.

### Projeto atual: DI vertical por camada

No `DunckOps`, cada camada registra suas dependencias:

```csharp
public static IServiceCollection AddApplication(this IServiceCollection services)
{
    var assembly = Assembly.GetExecutingAssembly();

    services.AddValidatorsFromAssembly(assembly);
    services.AddMediatR(cfg =>
    {
        cfg.RegisterServicesFromAssembly(assembly);
        cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
    });

    services.AddSingleton<IPasswordHasher, PasswordHasher>();

    return services;
}
```

```csharp
public static IServiceCollection AddInfrastructure(this IServiceCollection services)
{
    services.AddScoped<IApplicationDbContext>(provider =>
        provider.GetRequiredService<ApplicationDbContext>());

    services.AddScoped<ITokenService, TokenService>();
    services.AddScoped<IAuthorizationService, AuthorizationService>();
    return services;
}
```

No `Program.cs`, a API apenas compoe os modulos:

```csharp
builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseNpgsql(connectionString));

builder.Services.AddApplication();
builder.Services.AddInfrastructure();
builder.Services.AddEndpoints();
```

Decisao adotada: cada camada deve carregar sua propria configuracao. O `Program.cs` fica como orquestrador, nao como deposito de registros.

## API: Controllers vs Minimal APIs

### Referencia

O projeto de referencia usa controllers:

```csharp
[HttpGet("usuario-sistema")]
public async Task<IActionResult> ObterPaginadoUsuarioSistema(
    [FromQuery] ObterUsuarioSistemaQueryPaginatedInput input)
{
    return HandleResult(await _mediator.Send(input));
}
```

Esse modelo e familiar e funciona bem para APIs grandes com convencoes MVC, filtros e atributos.

### Projeto atual

O `DunckOps` usa endpoint classes com Minimal APIs:

```csharp
public class ProjectEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/projects")
            .WithTags("Projects")
            .RequireAuthorization();

        group.MapPost("/", async (
            CreateProjectRequest request,
            IMediator mediator,
            HttpContext context) =>
        {
            var command = new CreateProjectCommand(
                companyId,
                userId,
                request.Name,
                request.Slug);

            var projectId = await mediator.Send(command);
            return Results.Created($"/api/v1/projects/{projectId}", new { projectId });
        });
    }
}
```

Decisao adotada: manter a leveza de Minimal APIs, mas sem colocar todas as rotas no `Program.cs`. Cada grupo de endpoints implementa `IEndpoint`, preservando organizacao por contexto.

## Fluxo de Erros, BadRequest e Notificacoes

Esta foi uma das principais diferencas arquiteturais avaliadas entre os dois projetos. O projeto de referencia usa um fluxo classico baseado em `Notifier` e resultados padronizados. O `DunckOps` adotou um fluxo mais alinhado ao ASP.NET moderno: exceptions tipadas, `ProblemDetails`, handler global e frontend preparado para interpretar esse contrato.

### Modelo classico da referencia: `Notifier`

No `api-desafio-ccs`, erros de negocio e validacao sao acumulados em um notificador compartilhado no escopo da requisicao:

```csharp
public interface INotifier
{
    bool IsValid { get; }
    IReadOnlyCollection<Notification> Notifications { get; }
    void Notify(params string[] messages);
    List<string> GetErrorList();
}
```

O fluxo simplificado e:

```text
Controller -> MediatR -> Handler -> INotifier.Notify(...)
                     -> PipelineBehavior -> MediatorResult.Errors
Controller -> BaseController.HandleResult(result) -> BadRequest(...)
```

Esse modelo tem vantagens:

- Permite acumular varias notificacoes sem usar exceptions para fluxo esperado.
- Centraliza a decisao de `Ok`, `BadRequest` ou erro interno no controller base.
- Facilita adicionar comportamentos no pipeline, como envio de alerta operacional.
- Funciona bem em projetos com controllers MVC e uma hierarquia propria de `CommandResult`.

Mas tambem tem custos importantes:

- Todo command/query precisa retornar um tipo compativel com `MediatorResult`.
- O handler pode parecer bem-sucedido mesmo quando notificou erro, exigindo disciplina para sempre checar o result.
- O controller precisa conhecer o protocolo de resultado da aplicacao.
- BadRequest comum pode virar notificacao operacional em excesso se o filtro nao for muito bem definido.
- O contrato HTTP tende a ser customizado, em vez de usar o padrao `ProblemDetails`.

No projeto de referencia tambem havia um ponto critico: a integracao de notificacao operacional estava acoplada ao fluxo de BadRequest e possuia configuracao sensivel hardcoded. Esse padrao nao deve ser copiado diretamente.

### Modelo atual: exceptions tipadas + `ProblemDetails`

No `DunckOps`, a regra adotada e que erros esperados devem ser expressos por exceptions semanticas, e a borda HTTP deve padronizar a resposta:

```text
Endpoint -> Command/Query -> Handler
                         -> FluentValidation ValidationException
                         -> BusinessException / NotFoundException / UnauthorizedException
                         -> GlobalExceptionHandler
                         -> application/problem+json
                         -> Frontend getApiErrorMessage(...)
                         -> Toast/FormAlert
```

Exemplo de erro de negocio:

```csharp
throw new BusinessException(
    "Email ou senha incorretos.",
    "auth.invalid_credentials");
```

Exemplo de recurso inexistente:

```csharp
throw new NotFoundException(
    "Banco de dados nao encontrado ou sem permissao.",
    "database.not_found");
```

O `GlobalExceptionHandler` converte essas exceptions em `ProblemDetails`:

```json
{
  "type": "https://httpstatuses.com/400",
  "title": "Erro de negocio",
  "status": 400,
  "detail": "Email ou senha incorretos.",
  "traceId": "00-...",
  "code": "auth.invalid_credentials"
}
```

Para validacoes, o contrato inclui `errors` por campo:

```json
{
  "type": "https://httpstatuses.com/400",
  "title": "Erro de validacao",
  "status": 400,
  "detail": "Um ou mais campos estao invalidos.",
  "traceId": "00-...",
  "code": "validation.failed",
  "errors": {
    "email": ["Informe um e-mail valido."],
    "password": ["Informe a senha."]
  }
}
```

### Mapeamento oficial de erros

| Origem | HTTP | `title` | `code` | Notificacao operacional |
| --- | --- | --- | --- | --- |
| `ValidationException` | 400 | `Erro de validacao` | `validation.failed` | Nao |
| `BusinessException` | 400 | `Erro de negocio` | definido no caso de uso | Nao |
| `ArgumentException` | 400 | `Requisicao invalida` | `bad_request` | Nao |
| `UnauthorizedException` | 401 | `Nao autorizado` | definido na exception | Nao |
| `ForbiddenException` / `UnauthorizedAccessException` | 403 | `Acesso negado` | `forbidden` | Nao |
| `NotFoundException` / `KeyNotFoundException` | 404 | `Nao encontrado` | definido na exception | Nao |
| `ConflictException` | 409 | `Conflito` | definido na exception | Nao |
| Exception inesperada | 500 | `Erro interno` | `internal.server_error` | Sim |

Decisao adotada: BadRequest comum nao deve disparar Slack/Sentry/Telegram. Validacoes, login incorreto e erros de negocio esperados sao eventos normais de produto. A notificacao operacional deve ser reservada para erros inesperados, falhas criticas de integracao, webhooks com comportamento anormal e riscos operacionais.

### Interface para Slack/Sentry

O projeto possui uma fronteira propria para notificacao operacional:

```csharp
public interface IErrorNotificationService
{
    Task NotifyAsync(
        ErrorNotification notification,
        CancellationToken cancellationToken = default);
}
```

A implementacao inicial e `LoggingErrorNotificationService`, que registra o evento de forma estruturada. Futuramente, essa implementacao pode ser trocada por Slack, Sentry, Datadog, Telegram ou outro canal sem alterar handlers, endpoints ou o middleware global.

Regra pratica:

- `GlobalExceptionHandler` chama `IErrorNotificationService` apenas para erro interno ou operacionalmente critico.
- Handlers nao devem chamar Slack/Sentry diretamente.
- Endpoints nao devem montar mensagens operacionais manualmente.
- Integracoes externas devem lancar exceptions significativas e deixar o handler global decidir a resposta HTTP.

### Papel dos endpoints

Endpoints devem ser finos. Eles nao devem retornar manualmente:

```csharp
return Results.BadRequest(new { error = "..." });
return Results.NotFound(new { error = "..." });
return Results.Problem(ex.Message);
return Results.Unauthorized();
```

Em vez disso, devem:

- Extrair dados HTTP necessarios, como claims e route params.
- Criar command/query.
- Enviar via MediatR.
- Retornar sucesso.
- Deixar falhas serem representadas por validators ou exceptions.

Para claims, o projeto usa `EndpointClaims`:

```csharp
var companyId = EndpointClaims.GetCompanyId(context);
var userId = EndpointClaims.GetUserId(context);
```

Se a sessao estiver invalida, o helper lanca `UnauthorizedException`, e o contrato HTTP continua padronizado.

### Papel do frontend

O frontend nao deve depender de formatos antigos como `{ error: "..." }`. O parser oficial e `getApiErrorMessage`, localizado em `apps/web/src/lib/apiError.ts`.

O fluxo recomendado e:

```text
Mutation/Query falha -> getApiErrorMessage(error) -> toast.error(...) -> mensagem clara ao usuario
```

Exemplo:

```tsx
const showApiError = useApiErrorToast("Erro");

mutation.mutate(payload, {
  onError: (error) => {
    showApiError(
      error,
      "Nao foi possivel concluir a operacao.",
      "Nao foi possivel salvar"
    );
  },
});
```

No login, a API retorna `400 BadRequest` com `code = auth.invalid_credentials` e `detail = "Email ou senha incorretos."`. O frontend exibe essa mensagem em toast e tambem pode manter `FormAlert` inline para melhorar a experiencia do usuario.

### Por que este modelo e preferido para o `DunckOps`

O modelo com Notifier e valido, mas ele cria um framework proprio de resultado. Para este projeto, o modelo atual e mais adequado porque:

- Usa o padrao HTTP nativo `ProblemDetails`.
- Reduz contratos customizados entre API e frontend.
- Funciona naturalmente com Minimal APIs.
- Mantem handlers claros: sucesso retorna valor, falha lanca exception semantica.
- Permite `traceId` e `code` em todos os erros.
- Permite validacao estruturada por campo.
- Separa erro de produto de notificacao operacional.
- Evita spam operacional para BadRequest comum.

Em resumo: o Notifier e uma boa solucao classica quando o projeto inteiro gira em torno de `MediatorResult`. No `DunckOps`, o fluxo profissional e `Exception semantica -> GlobalExceptionHandler -> ProblemDetails -> Frontend parser/toast`.

## Entidades e Configuracao do EF Core

### Referencia: entidade base

O `api-desafio-ccs` padroniza entidades com uma base comum:

```csharp
public abstract class Entidade : IEntidade
{
    protected Entidade()
    {
        Id = Guid.NewGuid();
        DataCriacao = DateTime.Now;
    }

    public Status Status { get; set; }
    public Guid Id { get; set; }
    public DateTime DataCriacao { get; private set; }
    public DateTime? DataAlteracao { get; set; }
}
```

O `DbContext` preenche propriedades auditaveis no `SaveChangesAsync`.

Vantagem: forte padronizacao para entidades com ciclo de vida parecido.

Desvantagem: todos os modelos herdam o mesmo formato, mesmo quando o dominio poderia ter identificadores ou metadados diferentes.

### Projeto atual: entidades explicitas por contexto

No `DunckOps`, as entidades sao simples e diretas:

```csharp
public class Project
{
    public string Id { get; set; }
    public string CompanyId { get; set; }
    public string Name { get; set; }
    public string Slug { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    public Company Company { get; set; }
    public ICollection<DatabaseInstance> Databases { get; set; } = new List<DatabaseInstance>();
}
```

E a configuracao fica no Infrastructure:

```csharp
public class ProjectConfiguration : IEntityTypeConfiguration<Project>
{
    public void Configure(EntityTypeBuilder<Project> builder)
    {
        builder.ToTable("projects");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.CompanyId).HasColumnName("company_id");
        builder.Property(x => x.Name).HasColumnName("name");
    }
}
```

Decisao adotada: evitar uma entidade base global enquanto o dominio ainda tem agregados com necessidades distintas. Padronizacoes devem surgir quando houver repeticao real, nao por antecipacao.

## Interfaces: Onde Usar e Onde Evitar

### Interfaces que continuam valendo

Interfaces sao mantidas quando representam fronteiras reais:

- Servicos externos: `ITokenService`, `IControlPlaneOrchestrator`
- Infraestrutura operacional: `IBackgroundJobService`
- Politicas de aplicacao: `IAuthorizationService`
- Persistencia abstrata do caso de uso: `IApplicationDbContext`

Essas interfaces protegem a aplicacao contra detalhes concretos de HTTP, JWT, Hangfire, SSH e EF provider.

### Interfaces evitadas

O projeto evita interfaces que apenas duplicam uma classe sem variar comportamento:

```csharp
// Evitar quando nao ha comportamento especifico
public interface IProjectRepository
{
    void Add(Project project);
    IQueryable<Project> GetAsNoTracking();
}
```

Motivo: isso replica `DbSet<Project>` e adiciona custo de manutencao sem isolar de fato a tecnologia.

## Estrategias de Persistencia

### Escrita

No projeto atual, commands podem adicionar ou alterar entidades diretamente pelo contexto:

```csharp
_context.Projects.Add(project);
_context.AuditLogs.Add(auditLog);
await _context.SaveChangesAsync(cancellationToken);
```

O `SaveChangesAsync` funciona como commit do Unit of Work. Se houver necessidade de transacao explicita entre multiplos recursos, ela deve ser introduzida no ponto especifico, nao como requisito padrao para toda operacao.

### Leitura

Queries devem preferir:

- `AsNoTracking()` para leitura
- `Select` para DTOs
- filtros no banco, nao em memoria
- carregamento de navegacoes apenas quando necessario

Exemplo recomendado:

```csharp
var databases = await _context.DatabaseInstances
    .AsNoTracking()
    .Where(x => x.CompanyId == request.CompanyId)
    .Select(x => new DatabaseInstanceDto(
        x.Id,
        x.Name,
        x.Provider.ToString()))
    .ToListAsync(cancellationToken);
```

## Pros e Contras

### Abordagem classica/tradicional

Pros:

- Separacao formal muito clara.
- Repository e Unit of Work sao familiares para muitos times.
- Facil impor convencoes globais.
- Bom para organizacoes que exigem padroes corporativos rigidos.
- Pode ser util quando ha multiplas estrategias reais de persistencia por agregado.

Contras:

- Mais arquivos por feature.
- Mais registros manuais de DI.
- Mais interfaces com uma unica implementacao.
- Risco de repository virar apenas wrapper do EF Core.
- Consultas complexas acabam vazando `IQueryable`, reduzindo o valor da abstracao.

### Abordagem moderna/pragmatica do `DunckOps`

Pros:

- Menos boilerplate.
- Menos saltos entre arquivos para entender um caso de uso.
- Melhor uso de recursos do EF Core: `AsNoTracking`, `Include`, `Select`, `AnyAsync`, `ToListAsync`.
- Handlers ficam mais objetivos.
- DI mais coesa por camada.
- Minimal APIs reduzem cerimonia na borda HTTP.

Contras:

- Application fica ciente de tipos do EF Core.
- Menos protecao caso exista uma exigencia real de trocar ORM.
- Exige disciplina para nao colocar regras HTTP dentro dos handlers nem regras de negocio dentro dos endpoints.
- Queries muito grandes podem ficar verbosas se nao forem bem divididas.

## Impactos Praticos

### Manutencao

No modelo classico, a manutencao favorece rastreabilidade por padrao. No modelo atual, favorece rastreabilidade por caso de uso. Para o `DunckOps`, a segunda opcao e mais eficiente porque o dominio ainda evolui rapido e o custo de alterar muitos arquivos seria alto.

### Escalabilidade

Ambas as abordagens escalam dentro de um monolito modular. A escalabilidade aqui nao depende do repository, mas de:

- limites claros entre modulos
- queries eficientes
- transacoes curtas
- uso correto de indices
- separacao entre commands e queries
- evitar acoplamento da API com Infrastructure concreta

O modelo atual facilita escalar desenvolvimento; o modelo classico facilita impor governanca.

### Legibilidade

O modelo atual reduz indirecao. Um desenvolvedor consegue abrir um handler e ver o fluxo completo. O modelo classico distribui responsabilidades em mais tipos, o que pode ajudar em sistemas muito padronizados, mas aumenta o custo cognitivo para tarefas simples.

### Produtividade

No `DunckOps`, uma nova rota geralmente e implementada com menos artefatos:

```text
Endpoint -> Command/Query -> Handler -> DbContext
```

Na referencia, o fluxo tende a ser:

```text
Controller -> Input -> Handler -> Repository Interface -> Repository -> UnitOfWork -> DbContext
```

Menos etapas reduzem tempo de implementacao, revisao e refatoracao.

## O Que Foi Modernizado

- Controllers MVC foram substituidos por Minimal APIs organizadas por endpoint class.
- Repositories genericos foram substituidos por `IApplicationDbContext`.
- `CommandInput`/`CommandResult` foram simplificados com `record` e retorno direto quando apropriado.
- DI centralizada foi substituida por DI vertical por camada.
- Handlers passaram a expressar consultas e persistencia diretamente com EF Core.
- Validacao usa pipeline behavior do MediatR no `Application`.
- Erros HTTP passaram a usar `ProblemDetails` com `traceId`, `code` e `errors` estruturados.
- Retornos manuais de erro em endpoints foram substituidos por exceptions tipadas.
- Notificacao operacional foi isolada em `IErrorNotificationService`, preparada para Slack/Sentry.
- Frontend passou a interpretar o contrato de erro oficial via `getApiErrorMessage` e `useApiErrorToast`.
- Infraestrutura concreta fica isolada no `Infrastructure`.

## O Que Continua Valendo do Padrao Classico

- Domain continua separado de API e Infrastructure.
- Application continua sendo a camada de casos de uso.
- Infrastructure continua dona do banco, provider, migrations e configuracoes EF.
- CQRS continua separando intencao de escrita e leitura.
- MediatR continua desacoplando HTTP dos casos de uso.
- Interfaces continuam importantes para fronteiras externas e servicos com implementacao substituivel.
- Configuracoes de entidades continuam fora das entidades.
- A ideia de notificacao centralizada continua valida, mas aplicada somente a eventos operacionais criticos, nao a todo BadRequest comum.

## Diretrizes do Projeto

- Criar repository somente se houver comportamento de persistencia realmente especifico e reutilizavel.
- Preferir `IApplicationDbContext` para commands e queries comuns.
- Usar `AsNoTracking()` em leituras.
- Projetar para DTOs diretamente nas queries sempre que possivel.
- Manter endpoints finos: extrair regra para command/query handler.
- Endpoints nao devem retornar manualmente `Results.BadRequest`, `Results.NotFound`, `Results.Problem` ou objetos `{ error = ... }`.
- Usar exceptions tipadas (`BusinessException`, `NotFoundException`, `UnauthorizedException`, `ForbiddenException`, `ConflictException`) para falhas esperadas.
- Usar FluentValidation para validacao de payloads, deixando o pipeline e o handler global montarem o `ProblemDetails`.
- Incluir `code` estavel em erros de negocio para o frontend poder reagir sem depender apenas do texto.
- Acionar notificacao operacional apenas para erros inesperados ou eventos criticos; login invalido e validacao de campo nao devem gerar alerta operacional.
- Manter handlers objetivos: se uma consulta crescer demais, extrair metodos privados ou specifications locais, nao criar camada prematura.
- Criar interface apenas para fronteiras reais ou variacao concreta de implementacao.
- Registrar dependencias na camada que as possui.
- Evitar nomes genericos ou tipos auxiliares sem responsabilidade clara, independentemente do sufixo usado.

## Conclusao

A arquitetura do `DunckOps` nao abandona DDD, CQRS ou separacao de camadas. Ela remove partes cerimoniais do DDD classico que hoje sao redundantes em um monolito moderno com EF Core e MediatR.

O objetivo e manter os limites importantes: dominio separado, casos de uso claros, infraestrutura isolada e fluxo HTTP desacoplado. Ao mesmo tempo, o projeto reduz interfaces, repositories, classes auxiliares e registros manuais que nao agregam comportamento.

Em resumo: o padrao classico prioriza formalismo e governanca; o padrao atual prioriza clareza operacional, produtividade e uso direto das ferramentas modernas do ecossistema .NET.
