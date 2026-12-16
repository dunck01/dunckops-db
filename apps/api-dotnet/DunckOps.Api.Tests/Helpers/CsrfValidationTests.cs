using DunckOps.Api.Helpers;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using FluentAssertions;
using Xunit;

namespace DunckOps.Api.Tests.Helpers;

public class RequiresCsrfValidationTests
{
    private static HttpRequest CreateRequest(string method, string path)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        return context.Request;
    }

    [Theory]
    [InlineData("GET", "/api/v1/auth/me")]
    [InlineData("GET", "/api/v1/admin/dashboard-stats")]
    [InlineData("HEAD", "/api/v1/auth/csrf-token")]
    [InlineData("OPTIONS", "/api/v1/anything")]
    [InlineData("TRACE", "/api/v1/trace")]
    public void SafeMethods_DoNotRequireCsrf(string method, string path)
    {
        var request = CreateRequest(method, path);
        SecurityHelper.RequiresCsrfValidation(request).Should().BeFalse();
    }

    [Theory]
    [InlineData("POST", "/api/v1/auth/register")]
    [InlineData("POST", "/api/v1/auth/login")]
    [InlineData("POST", "/api/v1/auth/refresh")]
    [InlineData("POST", "/api/v1/auth/sso/callback")]
    [InlineData("POST", "/api/v1/auth/mfa/setup")]
    [InlineData("POST", "/api/v1/auth/mfa/verify")]
    [InlineData("POST", "/api/v1/auth/accept-invite")]
    [InlineData("POST", "/api/v1/setup")]
    public void ExemptMutatingPaths_DoNotRequireCsrf(string method, string path)
    {
        var request = CreateRequest(method, path);
        SecurityHelper.RequiresCsrfValidation(request).Should().BeFalse();
    }

    [Theory]
    [InlineData("POST", "/api/v1/auth/logout")]
    [InlineData("POST", "/api/v1/auth/revoke-all")]
    [InlineData("POST", "/api/v1/auth/invite")]
    [InlineData("POST", "/api/v1/admin/users/1/role")]
    [InlineData("PUT", "/api/v1/company/1")]
    [InlineData("DELETE", "/api/v1/servers/1")]
    [InlineData("PATCH", "/api/v1/company/1")]
    public void ProtectedMutatingPaths_RequireCsrf(string method, string path)
    {
        var request = CreateRequest(method, path);
        SecurityHelper.RequiresCsrfValidation(request).Should().BeTrue();
    }

    [Fact]
    public void PostToNonExemptPath_RequiresCsrf()
    {
        var request = CreateRequest("POST", "/api/v1/databases");
        SecurityHelper.RequiresCsrfValidation(request).Should().BeTrue();
    }

    [Theory]
    [InlineData("POST", "/api/v1/auth/Register")]
    [InlineData("POST", "/api/v1/auth/LOGIN")]
    public void ExemptPaths_AreCaseInsensitive(string method, string path)
    {
        var request = CreateRequest(method, path);
        SecurityHelper.RequiresCsrfValidation(request).Should().BeFalse();
    }

    [Theory]
    [InlineData("POST", "/hubs/job-logs")]
    [InlineData("POST", "/hubs/job-logs/negotiate")]
    [InlineData("POST", "/HUBS/ANYTHING")]
    public void HubPaths_DoNotRequireCsrf(string method, string path)
    {
        var request = CreateRequest(method, path);
        SecurityHelper.RequiresCsrfValidation(request).Should().BeFalse();
    }
}