using DunckOps.Application.Common.Helpers;
using DunckOps.Domain.Exceptions;
using DunckOps.Domain.Models;

namespace DunckOps.Application.Common;

// User-facing capability refusals: localized 4xx with stable codes instead of an internal error.
public static class EngineCapabilityGuard
{
    public static void Require(bool supported, EngineCapabilities capabilities, string pt, string en, string code)
    {
        if (supported) return;
        throw new BusinessException(LocalizedText.Select(pt, en), code);
    }
}
