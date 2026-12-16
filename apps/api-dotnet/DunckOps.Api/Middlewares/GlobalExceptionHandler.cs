using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Notifications;
using DunckOps.Application.Common.Helpers;
using DunckOps.Domain.Exceptions;
using FluentValidation;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using DunckOps.Api.Helpers;

namespace DunckOps.Api.Middlewares;

using ConflictException = DunckOps.Application.Common.Exceptions.ConflictException;
using ForbiddenException = DunckOps.Application.Common.Exceptions.ForbiddenException;
using GatewayTimeoutException = DunckOps.Application.Common.Exceptions.GatewayTimeoutException;
using NotFoundException = DunckOps.Application.Common.Exceptions.NotFoundException;
using ServiceUnavailableException = DunckOps.Application.Common.Exceptions.ServiceUnavailableException;
using UnauthorizedException = DunckOps.Application.Common.Exceptions.UnauthorizedException;

public class GlobalExceptionHandler : IExceptionHandler
{
    private readonly ILogger<GlobalExceptionHandler> _logger;
    private readonly IHostEnvironment _env;

    public GlobalExceptionHandler(
        ILogger<GlobalExceptionHandler> logger,
        IHostEnvironment env)
    {
        _logger = logger;
        _env = env;
    }

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var error = MapException(exception);

        if (error.LogAsError)
        {
            _logger.LogError(exception, "Erro não tratado ao executar {Method} {Path}. TraceId={TraceId}",
                httpContext.Request.Method,
                httpContext.Request.Path,
                httpContext.TraceIdentifier);

            try
            {
                var errorNotificationService = httpContext.RequestServices.GetRequiredService<IErrorNotificationService>();

                await errorNotificationService.NotifyAsync(new ErrorNotification(
                    Source: "api.global_exception_handler",
                    Message: exception.Message,
                    Code: error.Code,
                    StatusCode: error.Status,
                    TraceId: httpContext.TraceIdentifier,
                    Path: httpContext.Request.Path,
                    Method: httpContext.Request.Method,
                    ExceptionType: exception.GetType().FullName), cancellationToken);
            }
            catch (Exception notificationException)
            {
                _logger.LogError(notificationException,
                    "Falha ao enviar notificacao operacional para {Method} {Path}. TraceId={TraceId}",
                    httpContext.Request.Method,
                    httpContext.Request.Path,
                    httpContext.TraceIdentifier);
            }
        }
        else
        {
            _logger.LogWarning("Erro esperado ao executar {Method} {Path}: {Code} (HTTP {Status}). TraceId={TraceId}",
                httpContext.Request.Method,
                httpContext.Request.Path,
                error.Code,
                error.Status,
                httpContext.TraceIdentifier);
        }

        var problemDetails = new ProblemDetails
        {
            Status = error.Status,
            Title = ErrorLocalization.Title(error.Title),
            Type = $"https://httpstatuses.com/{error.Status}",
            Detail = ErrorLocalization.Detail(error.Code, error.Detail)
        };

        problemDetails.Extensions["traceId"] = httpContext.TraceIdentifier;
        problemDetails.Extensions["code"] = error.Code;

        if (exception is ValidationException validationException)
        {
            problemDetails.Extensions["errors"] = validationException.Errors
                .GroupBy(f => ToCamelCase(string.IsNullOrWhiteSpace(f.PropertyName) ? "request" : f.PropertyName))
                .ToDictionary(g => g.Key, g => g.Select(f => f.ErrorMessage).Distinct().ToArray());
        }

        if (_env.IsDevelopment() && error.LogAsError)
        {
            problemDetails.Extensions["stackTrace"] = exception.StackTrace;
        }

        httpContext.Response.StatusCode = problemDetails.Status.Value;
        httpContext.Response.ContentType = "application/problem+json";
        httpContext.Response.Headers.ContentLanguage = ErrorLocalization.IsPortuguese ? "pt-BR" : "en";

        await httpContext.Response.WriteAsJsonAsync(problemDetails, cancellationToken);

        return true;
    }

    private ErrorMap MapException(Exception exception)
    {
        return exception switch
        {
            ValidationException => new ErrorMap(
                StatusCodes.Status400BadRequest,
                "Erro de validação",
                "Um ou mais campos estão inválidos.",
                "validation.failed",
                false),
            BusinessException businessException => new ErrorMap(
                StatusCodes.Status400BadRequest,
                "Erro de negócio",
                businessException.Message,
                businessException.Code,
                false),
            ArgumentException => new ErrorMap(
                StatusCodes.Status400BadRequest,
                "Requisição inválida",
                exception.Message,
                "bad_request",
                false),
            BadHttpRequestException => new ErrorMap(
                StatusCodes.Status400BadRequest,
                "Requisição inválida",
                "O corpo da requisição está inválido. Verifique tipos, campos obrigatórios e formato JSON.",
                "bad_request.invalid_json",
                false),
            JsonException => new ErrorMap(
                StatusCodes.Status400BadRequest,
                "Requisição inválida",
                "O corpo da requisição contém JSON inválido ou incompatível com o contrato esperado.",
                "bad_request.invalid_json",
                false),
            UnauthorizedException unauthorizedException => new ErrorMap(
                StatusCodes.Status401Unauthorized,
                "Não autorizado",
                unauthorizedException.Message,
                unauthorizedException.Code,
                false),
            ForbiddenException forbiddenException => new ErrorMap(
                StatusCodes.Status403Forbidden,
                "Acesso negado",
                forbiddenException.Message,
                forbiddenException.Code,
                false),
            UnauthorizedAccessException => new ErrorMap(
                StatusCodes.Status403Forbidden,
                "Acesso negado",
                exception.Message,
                "forbidden",
                false),
            NotFoundException notFoundException => new ErrorMap(
                StatusCodes.Status404NotFound,
                "Não encontrado",
                notFoundException.Message,
                notFoundException.Code,
                false),
            KeyNotFoundException => new ErrorMap(
                StatusCodes.Status404NotFound,
                "Não encontrado",
                exception.Message,
                "not_found",
                false),
            ConflictException conflictException => new ErrorMap(
                StatusCodes.Status409Conflict,
                "Conflito",
                conflictException.Message,
                conflictException.Code,
                false),
            GatewayTimeoutException gatewayTimeoutException => new ErrorMap(
                StatusCodes.Status504GatewayTimeout,
                "Tempo limite do serviço externo",
                gatewayTimeoutException.Message,
                gatewayTimeoutException.Code,
                false),
            ServiceUnavailableException serviceUnavailableException => new ErrorMap(
                StatusCodes.Status503ServiceUnavailable,
                "Serviço indisponível",
                serviceUnavailableException.Message,
                serviceUnavailableException.Code,
                false),
            HttpRequestException httpRequestException => new ErrorMap(
                httpRequestException.StatusCode.HasValue
                    ? StatusCodes.Status502BadGateway
                    : StatusCodes.Status503ServiceUnavailable,
                httpRequestException.StatusCode.HasValue ? "Falha no serviço externo" : "Serviço indisponível",
                httpRequestException.StatusCode.HasValue
                    ? "Um serviço externo respondeu com erro. Tente novamente em instantes."
                    : "Não foi possível conectar a um serviço externo. Verifique se ele está em execução.",
                httpRequestException.StatusCode.HasValue ? "external_service.bad_gateway" : "external_service.unavailable",
                false),
            _ => new ErrorMap(
                StatusCodes.Status500InternalServerError,
                "Erro interno",
                FriendlyErrorParser.Parse(exception),
                "internal.server_error",
                true)
        };
    }

    private static string ToCamelCase(string value)
    {
        if (string.IsNullOrEmpty(value) || char.IsLower(value[0])) return value;
        return char.ToLowerInvariant(value[0]) + value[1..];
    }

    private sealed record ErrorMap(int Status, string Title, string Detail, string Code, bool LogAsError);
}
