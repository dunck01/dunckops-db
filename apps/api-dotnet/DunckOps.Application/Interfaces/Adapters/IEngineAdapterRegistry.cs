using DunckOps.Domain.Enums;
using DunckOps.Domain.Models;

namespace DunckOps.Application.Interfaces.Adapters;

public interface IEngineAdapterRegistry
{
    IDatabaseEngineAdapter GetAdapter(DatabaseEngine engine);
    IEnginePreflight GetPreflight(DatabaseEngine engine);
    EngineCapabilities GetStaticCapabilities(DatabaseEngine engine);
}
