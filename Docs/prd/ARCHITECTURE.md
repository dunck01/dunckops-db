# DunckOps - ARCHITECTURE

Este documento descreve a arquitetura técnica e as decisões de design do **DunckOps**. Ele detalha como o backend em .NET 10, o processador de tarefas Hangfire, o Docker Agent e o Backup Runtime cooperam para prover backups, restores granulares e replicação geográfica híbrida.

---

## 1. Visão Geral da Arquitetura

O sistema é desenhado sob os conceitos de **monorepo modular**, segregando a interface com o usuário, o agente de controle local na VPS e o core de processamento de regras de negócios.

### Diagrama de Comunicação de Componentes

```mermaid
graph TD
    UI[Frontend Web / React 19] -->|HTTPS / REST| API[DunckOps API / .NET 10]
    API -->|Grava Config/Metadata| DB[(Control DB / Postgres)]
    API -->|Agenda/Dispara Jobs| HF[(Hangfire Queue)]
    
    Worker[Worker / .NET 10] -->|Consome Filas| HF
    Worker -->|Grava Logs/Status| DB
    
    Worker -->|gRPC / HTTP Seguro| Agent[Docker Agent / .NET 10]
    
    subgraph VPS do Cliente [Ambiente do Banco de Dados]
        Agent -->|Orquestra via Docker Socket| Docker[Docker Daemon]
        Docker -->|Instancia| Runtime[Backup Runtime / WAL-G]
        Runtime -->|Monta Read-Only| VolDB[(Volume PostgreSQL Cliente)]
        Runtime -->|Lê/Escreve Backups| VolBackup[(Volume dunckops-local-backups)]
    end
    
    subgraph Estratégia de Storage Híbrida
        VolBackup -->|Storage Quente / Local| FileSystem[Sistemas de Arquivos Local]
        Worker -->|Job de Replicação Sincroniza| Cloud[Storage Frio / Cloudflare R2 ou S3]
    end
```

---

## 2. Componentes do Sistema

### 2.1 Backend Core (.NET 10.0)
O backend foi migrado de Node.js para .NET 10.0 visando robustez, tipagem estática e suporte nativo a tarefas altamente concorrentes e I/O intensivo. A arquitetura segue os princípios de **DDD (Domain-Driven Design)** e **CQRS** via **MediatR**:
*   **DunckOps.Domain**: Entidades de negócio ricas (Company, Project, Database, Storage, BackupJob, RestoreWizard, AuditLog). É uma camada sem dependências externas.
*   **DunckOps.Application**: Implementa os casos de uso utilizando Handlers para `Commands` (escrita) e `Queries` (leitura). A validação dos dados de entrada ocorre nesta camada através do `FluentValidation`.
*   **DunckOps.Infrastructure**: Contém os adaptadores e infraestrutura concreta. Implementa a persistência via Entity Framework Core (PostgreSQL), encriptação de credenciais em repouso (AES-256-GCM), integrações externas e a comunicação gRPC/HTTP com o **Docker Agent**.
*   **DunckOps.Api**: Expõe a interface HTTP usando **Minimal APIs** do ASP.NET Core registradas através de implementações de `IEndpoint`.
*   **DunckOps.Worker**: Processador assíncrono rodando em background que hospeda o servidor do **Hangfire**. Consome e executa as filas operacionais (`Critical`, `High`, `Normal`, `Low`).

### 2.2 Agente de Execução (Docker Agent)
Um agente enxuto escrito em .NET 10 que roda diretamente na VPS do cliente.
*   Ele expõe um canal de comunicação seguro (mTLS / gRPC) para receber comandos da API/Worker central.
*   Interage com o **Docker Daemon** local usando a API oficial para gerenciar os containers do PostgreSQL do cliente, configurar o `archive_command` e orquestrar o ciclo de vida do **Backup Runtime**.

### 2.3 Runtime de Backup (Backup Runtime)
Uma imagem Docker altamente otimizada que encapsula o **WAL-G** (e outros utilitários específicos de engines no futuro).
*   **Isolamento**: O PostgreSQL de produção do cliente não precisa de nenhuma ferramenta de backup instalada em sua imagem padrão.
*   **Mapeamento de Volume**: Para backups, o Docker Agent inicializa o Backup Runtime mapeando os volumes de dados do PostgreSQL em modo *Somente Leitura* (`ro`) para segurança física.
*   **Acesso a Storage**: A imagem recebe as credenciais do Storage configurado e realiza a operação física (`backup-push`, `wal-push`, `backup-fetch`, etc.) diretamente.

---

## 3. Decisões Arquiteturais Relevantes

### 3.1 Armazenamento Híbrido (Quente e Frio)
Visando facilidade de instalação (*plug-and-play*) e redundância geográfica, implementamos uma estratégia de armazenamento híbrido:
1.  **Storage Principal (Quente - Local)**:
    *   O sistema cria automaticamente uma configuração do tipo `Local` se o usuário não definir credenciais de nuvem.
    *   Um volume Docker nomeado `dunckops-local-backups` é compartilhado entre a API, o Worker e o Docker Agent, sendo montado em `/backups`.
    *   O WAL-G utiliza o prefixo de arquivos locais (`file:///backups/{database_slug}`) como destino primário. Isso elimina custos iniciais e aumenta dramaticamente a velocidade de backups e restores.
2.  **Storage de Réplica (Frio - Cloud/S3)**:
    *   O usuário pode cadastrar opcionalmente um storage Cloudflare R2 ou AWS S3.
    *   O backend mantém o `StorageReplicationJob` agendado no Hangfire. Esse job analisa periodicamente novos arquivos gravados no disco local e os envia via stream para o S3 de forma assíncrona.
    *   Esta topologia protege os dados do cliente contra falha catastrófica da VPS (perda total de disco).

### 3.2 Desacoplamento da Engine de Banco do Cliente
A decisão de não forçar a customização da imagem PostgreSQL do cliente foi crucial:
*   **Antes**: Exigia-se um Dockerfile customizado instalando WAL-G e adicionando dependências pesadas na imagem de banco de dados do cliente.
*   **Agora**: Qualquer container padrão do PostgreSQL pode ser gerenciado. O Docker Agent monta o volume do banco e executa o **Backup Runtime** isolado. A única modificação no banco do cliente é a escrita das flags `archive_mode = on` e `archive_command` (para desviar os WALs ao volume compartilhado local `/backups/wal_archive`).

### 3.3 Orquestração via Hangfire
As tarefas de infraestrutura (backup, restore, replica) exigem alta resiliência e controle transacional:
*   A escolha do Hangfire centraliza o controle das filas na base PostgreSQL do DunckOps.
*   Os logs e timelines de passos de cada tarefa (ex: "1. Inicializando Backup Runtime", "2. Executando physical dump", "3. Concluído com sucesso") são persistidos em tabelas de auditoria e vinculados ao job ID correspondente.

---

## 4. Estratégia Multi-Engine (Capabilities)

Embora o PostgreSQL seja a engine padrão suportada, o domínio foi modelado para suportar capacidades dinâmicas por meio de adapters (`EngineAdapter`):

| Capability | PostgreSQL | MongoDB (Roadmap) | MySQL/MariaDB (Roadmap) |
|---|---|---|---|
| `supportsLogicalBackup` | Sim | Sim | Sim |
| `supportsPhysicalBackup`| Sim | Não | Sim |
| `supportsPitr`          | Sim (WAL archive) | Sim (Replica Set/Oplog) | Sim (Binlog) |
| `supportsCloneRestore`  | Sim (Volume mount) | Sim | Sim |

---

## 5. Escalabilidade e Dados

### 5.1 Telemetria e Monitoramento
*   **Readiness Probes**: O Worker executa rotinas periódicas de diagnóstico (`ReadinessCheckJob`) para monitorar o status do Docker Agent, a latência de rede da VPS, o espaço disponível no volume `/backups` e a saúde dos storages vinculados.
*   **Compactação de Logs**: A tabela de logs de auditoria e status de execuções possui políticas de purga automática baseadas na retenção configurada para cada projeto para evitar consumo excessivo de disco no banco de controle.
