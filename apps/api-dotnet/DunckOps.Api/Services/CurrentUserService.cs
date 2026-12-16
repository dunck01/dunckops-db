using System;
using System.Linq;
using System.Security.Claims;
using DunckOps.Application.Interfaces;
using Microsoft.AspNetCore.Http;

namespace DunckOps.Api.Services;

public class CurrentUserService : ICurrentUserService
{
    private readonly IHttpContextAccessor _httpContextAccessor;

    public CurrentUserService(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    public Guid? UserId
    {
        get
        {
            var userIdStr = _httpContextAccessor.HttpContext?.User?.Claims.FirstOrDefault(c => c.Type == "userId" || c.Type == ClaimTypes.NameIdentifier)?.Value;
            if (Guid.TryParse(userIdStr, out var userId)) return userId;
            return null;
        }
    }

    public Guid? CompanyId
    {
        get
        {
            var companyIdStr = _httpContextAccessor.HttpContext?.User?.Claims.FirstOrDefault(c => c.Type == "companyId")?.Value;
            if (Guid.TryParse(companyIdStr, out var companyId)) return companyId;
            return null;
        }
    }
}
