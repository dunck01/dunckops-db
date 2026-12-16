using DunckOps.Application.Interfaces;

namespace DunckOps.Infrastructure.Adapters;

public class PostgreSqlEngineAdapter : PostgreSqlAdapter
{
    public PostgreSqlEngineAdapter(IEncryptionService encryptionService) : base(encryptionService)
    {
    }
}
