# DunckOps - PRODUCT

Este documento define a visão do produto, os objetivos estratégicos e as premissas funcionais do **DunckOps**.

---

## 1. Visão Geral do Produto

O **DunckOps** é uma plataforma self-hosted de recuperabilidade visual e controle operacional para bancos de dados rodando na VPS ou infraestrutura própria do usuário. Inspirado na simplicidade operacional do *Coolify* e na sofisticação técnica de *Time Travel* de plataformas modernas de banco de dados (como o *NeonDB*), ele oferece uma camada visual segura e resiliente para backups físicos, replicação geográfica e restauração instantânea de dados.

### A Tese Central:
> **Democratizar a segurança de dados de missão crítica em ambientes self-hosted, tornando a recuperação Point-in-Time (PITR) e a clonagem de bancos de dados tão simples quanto criar um branch de código.**

---

## 2. Objetivos Principais

1.  **Onboarding Instantâneo (Plug-and-Play)**:
    *   Permitir que o usuário implante o DunckOps e proteja o primeiro banco de dados local imediatamente sem precisar criar contas adicionais de nuvem (R2/S3).
    *   Uso nativo de **armazenamento em disco local** mapeado em volumes Docker como storage padrão quente de altíssima velocidade.
2.  **Recuperabilidade Resiliente e Visível (Jobs em 1ª Classe)**:
    *   Tornar todos os processos operacionais (backups, restores, validações e replicação) observáveis em tempo real.
    *   Exibição visual de Timelines de passos de execução detalhadas e logs estruturados em tempo real, fornecendo diagnóstico imediato para falhas.
3.  **Restore Seguro via Time Travel e Clonagem (Branches)**:
    *   Permitir restaurar bancos de dados em instâncias clonadas e isoladas com base em um milissegundo exato da janela de recuperação.
    *   **Proteção de Produção**: Bloquear restores destrutivos diretos sobre bancos ativos. O restore deve criar sempre um clone isolado para validação ou migração rápida de dados.
4.  **Estratégia Híbrida de Storage (Quente ➔ Frio)**:
    *   Garantir a velocidade de restore local usando armazenamento quente e, simultaneamente, replicar de forma assíncrona novos arquivos para um storage frio (Cloudflare R2 / AWS S3) geograficamente distribuído contra sinistros físicos da VPS.
5.  **Multi-Tenancy Integrado e RBAC**:
    *   Organizar recursos logicamente por Empresa (`Company`) e Projetos.
    *   Permitir controle granular de acesso (`owner`, `admin`, `operator`, `viewer`) para restringir quem pode rodar backups, visualizar dados sensíveis (connection strings) ou disparar restores.
6.  **Geração e Manutenção de Contratos de Alta Integridade**:
    *   Uso de OpenAPI e geração automática de tipagens para sincronizar perfeitamente contratos de backend .NET 10 com frontends React 19, evitando quebras em produção.

---

## 3. O que o Produto NÃO é (Non-Goals)

*   **Não é um banco de dados serverless**: Nós não escrevemos um motor de persistência de dados. Nós controlamos e protegemos os motores existentes.
*   **Não realiza restores destrutivos diretos**: Não expõe botões de rollback direto que sobrescrevam a base ativa de produção (redução ativa de risco de erro humano).
*   **Não armazena chaves de acesso cruas centralmente**: Segredos e credenciais de storages e bancos são encriptados localmente na VPS do cliente com chaves únicas geradas em tempo de instalação.
*   **Não é um substituto de ferramentas de migração**: Nós fornecemos o ambiente clonado para rodar a migração e validar dados, mas não geramos arquivos de migration de aplicação.

---

## 4. Personas Alvo

| Persona | Cenário de Uso | Principal Benefício no Produto |
|---|---|---|
| **Desenvolvedor Backend / Solo** | Roda bancos de dados em VPS própria (ex: Hostinger, Hetzner, DigitalOcean). | Segurança de PITR visual sem precisar escrever scripts bash complexos de WAL-G. |
| **Founder / CTO de Bootstrapped Startup** | Gerencia infraestrutura própria para manter custos baixos. | Dashboard unificado mostrando a saúde de proteção e o risco operacional de todos os bancos. |
| **DevOps / Operador** | Responsável pela integridade e backup de múltiplos clientes. | Facilidade de gerenciar storages quentes/frios separados por projeto e logs de auditoria centralizados. |
| **Tech Lead** | Precisa validar migrações pesadas ou investigar bugs de dados de produção. | Criar um clone isolado de um timestamp exato da noite anterior para debugar localmente com segurança. |
