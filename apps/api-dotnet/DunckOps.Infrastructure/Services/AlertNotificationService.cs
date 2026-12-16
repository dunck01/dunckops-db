using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Common.Helpers;
using DunckOps.Domain.Exceptions;
using DunckOps.Application.Common.Observability;
using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DunckOps.Infrastructure.Services;

public class AlertNotificationService : IAlertNotificationService
{
    private readonly IApplicationDbContext _context;
    private readonly IEncryptionService _encryptionService;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IMonitoringPublisher _monitoringPublisher;
    private readonly ILogger<AlertNotificationService> _logger;
    private readonly DunckOpsMetrics _metrics;

    public AlertNotificationService(
        IApplicationDbContext context,
        IEncryptionService encryptionService,
        IHttpClientFactory httpClientFactory,
        IMonitoringPublisher monitoringPublisher,
        ILogger<AlertNotificationService> logger,
        DunckOpsMetrics metrics)
    {
        _context = context;
        _encryptionService = encryptionService;
        _httpClientFactory = httpClientFactory;
        _monitoringPublisher = monitoringPublisher;
        _logger = logger;
        _metrics = metrics;
    }

    public async Task DispatchAlertNotificationAsync(Alert alert, CancellationToken cancellationToken)
    {
        try
        {
            _metrics.AlertsFiredTotal.Add(1,
                new KeyValuePair<string, object?>("severity", alert.Severity.ToString().ToLower()),
                new KeyValuePair<string, object?>("type", alert.Type.ToString().ToLower()));

            _logger.LogInformation("Iniciando envio de notificações para o Alerta: {AlertId} da Empresa: {CompanyId}", alert.Id, alert.CompanyId);

            // Enviar alerta via SignalR para o frontend em tempo real
            try
            {
                var alertDto = new DunckOps.Application.Queries.Alerts.AlertDto(
                    alert.Id,
                    alert.Type.ToString().ToLower(),
                    alert.Severity.ToString().ToLower(),
                    alert.Message,
                    alert.ResourceType,
                    alert.ResourceId,
                    alert.AcknowledgedAt,
                    alert.ResolvedAt,
                    alert.ResolutionReason,
                    alert.CreatedAt
                );
                await _monitoringPublisher.PublishAlertAsync(alert.CompanyId, alertDto);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erro ao publicar alerta via SignalR: {AlertId}", alert.Id);
            }

            var settings = await _context.NotificationSettings
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.CompanyId == alert.CompanyId, cancellationToken);

            if (settings == null)
            {
                _logger.LogInformation("Nenhuma configuração de notificação encontrada para a empresa {CompanyId}. Pulando envio.", alert.CompanyId);
                return;
            }

            if (settings.TelegramEnabled)
            {
                await SendTelegramAlertAsync(alert, settings, cancellationToken);
            }

            if (settings.SlackEnabled)
            {
                await SendSlackAlertAsync(alert, settings, cancellationToken);
            }

            if (settings.TeamsEnabled)
            {
                await SendTeamsAlertAsync(alert, settings, cancellationToken);
            }

            if (settings.DiscordEnabled)
            {
                await SendDiscordAlertAsync(alert, settings, cancellationToken);
            }

            if (settings.EmailEnabled)
            {
                await SendEmailAlertAsync(alert, settings, cancellationToken);
            }

            if (settings.MattermostEnabled) await SendMattermostAsync(alert, settings, cancellationToken);
            if (settings.WebhookEnabled)
            {
                await SendWebhookAlertAsync(alert, settings, cancellationToken);
            }

        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erro crítico ao processar o despacho de notificações do alerta {AlertId}", alert.Id);
        }
    }

    private async Task SendTelegramAlertAsync(Alert alert, NotificationSettings settings, CancellationToken cancellationToken, bool strict = false)
    {
        if (string.IsNullOrWhiteSpace(settings.TelegramBotToken) || string.IsNullOrWhiteSpace(settings.TelegramChatId))
        {
            const string message = "Telegram habilitado, mas token ou chat ID estão vazios.";
            _logger.LogWarning("{Message} Empresa: {CompanyId}", message, settings.CompanyId);
            await LogNotificationAsync(settings.CompanyId, strict ? null : alert.Id, "telegram", string.Empty, "failed");
            if (strict)
            {
                throw new InvalidOperationException(message);
            }
            return;
        }

        try
        {
            var botToken = _encryptionService.Decrypt(settings.TelegramBotToken);
            var url = $"https://api.telegram.org/bot{botToken}/sendMessage";

            var client = _httpClientFactory.CreateClient();
            var messageText = $"ALERTA {alert.Severity.ToString().ToUpper()}\n\n" +
                              $"Mensagem: {alert.Message}\n" +
                              $"Recurso: {alert.ResourceType} ({alert.ResourceId})\n" +
                              $"Data: {DateTime.UtcNow:dd/MM/yyyy HH:mm:ss} UTC";

            var payload = new
            {
                chat_id = settings.TelegramChatId,
                text = messageText
            };

            var response = await client.PostAsJsonAsync(url, payload, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync(cancellationToken);
                _logger.LogError("Falha ao enviar alerta para o Telegram. Status: {StatusCode}, Resposta: {Response}", response.StatusCode, error);
                await LogNotificationAsync(settings.CompanyId, strict ? null : alert.Id, "telegram", settings.TelegramChatId, "failed");
                if (strict)
                {
                    throw new InvalidOperationException($"Falha ao enviar alerta para o Telegram. Status: {(int)response.StatusCode}. Resposta: {error}");
                }
            }
            else
            {
                _logger.LogInformation("Alerta enviado com sucesso para o Telegram. Empresa: {CompanyId}", settings.CompanyId);
                await LogNotificationAsync(settings.CompanyId, strict ? null : alert.Id, "telegram", settings.TelegramChatId, "success");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exceção ao enviar notificação de alerta para o Telegram da empresa {CompanyId}", settings.CompanyId);
            await LogNotificationAsync(settings.CompanyId, strict ? null : alert.Id, "telegram", settings.TelegramChatId ?? string.Empty, "failed");
            if (strict)
            {
                throw;
            }
        }
    }

    private async Task SendSlackAlertAsync(Alert alert, NotificationSettings settings, CancellationToken cancellationToken, bool strict = false)
    {
        if (string.IsNullOrWhiteSpace(settings.SlackWebhookUrl))
        {
            const string message = "Slack habilitado, mas URL de webhook está vazia.";
            _logger.LogWarning("{Message} Empresa: {CompanyId}", message, settings.CompanyId);
            await LogNotificationAsync(settings.CompanyId, strict ? null : alert.Id, "slack", string.Empty, "failed");
            if (strict)
            {
                throw new InvalidOperationException(message);
            }
            return;
        }

        try
        {
            var client = _httpClientFactory.CreateClient();
            var payload = new
            {
                text = $"⚠️ *[ALERTA {alert.Severity.ToString().ToUpper()}]*\n" +
                       $"*Mensagem:* {alert.Message}\n" +
                       $"*Recurso:* {alert.ResourceType} ({alert.ResourceId})\n" +
                       $"*Data:* {DateTime.UtcNow:dd/MM/yyyy HH:mm:ss} UTC"
            };

            var response = await client.PostAsJsonAsync(settings.SlackWebhookUrl, payload, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync(cancellationToken);
                _logger.LogError("Falha ao enviar alerta para o Slack. Status: {StatusCode}, Resposta: {Response}", response.StatusCode, error);
                await LogNotificationAsync(settings.CompanyId, strict ? null : alert.Id, "slack", SafeWebhookRecipient(settings.SlackWebhookUrl), "failed");
                if (strict)
                {
                    throw new InvalidOperationException($"Falha ao enviar alerta para o Slack. Status: {(int)response.StatusCode}. Resposta: {error}");
                }
            }
            else
            {
                _logger.LogInformation("Alerta enviado com sucesso para o Slack. Empresa: {CompanyId}", settings.CompanyId);
                await LogNotificationAsync(settings.CompanyId, strict ? null : alert.Id, "slack", SafeWebhookRecipient(settings.SlackWebhookUrl), "success");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exceção ao enviar notificação de alerta para o Slack da empresa {CompanyId}", settings.CompanyId);
            await LogNotificationAsync(settings.CompanyId, strict ? null : alert.Id, "slack", SafeWebhookRecipient(settings.SlackWebhookUrl), "failed");
            if (strict)
            {
                throw;
            }
        }
    }

    private async Task SendTeamsAlertAsync(Alert alert, NotificationSettings settings, CancellationToken cancellationToken, bool strict = false)
    {
        if (string.IsNullOrWhiteSpace(settings.TeamsWebhookUrl))
        {
            const string message = "MS Teams habilitado, mas URL de webhook está vazia.";
            _logger.LogWarning("{Message} Empresa: {CompanyId}", message, settings.CompanyId);
            await LogNotificationAsync(settings.CompanyId, strict ? null : alert.Id, "teams", string.Empty, "failed");
            if (strict)
            {
                throw new InvalidOperationException(message);
            }
            return;
        }

        try
        {
            var client = _httpClientFactory.CreateClient();
            var payload = new
            {
                text = $"⚠️ **[ALERTA {alert.Severity.ToString().ToUpper()}]**\n\n" +
                       $"**Mensagem:** {alert.Message}\n\n" +
                       $"**Recurso:** {alert.ResourceType} ({alert.ResourceId})\n\n" +
                       $"**Data:** {DateTime.UtcNow:dd/MM/yyyy HH:mm:ss} UTC"
            };

            var response = await client.PostAsJsonAsync(settings.TeamsWebhookUrl, payload, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync(cancellationToken);
                _logger.LogError("Falha ao enviar alerta para o MS Teams. Status: {StatusCode}, Resposta: {Response}", response.StatusCode, error);
                await LogNotificationAsync(settings.CompanyId, strict ? null : alert.Id, "teams", SafeWebhookRecipient(settings.TeamsWebhookUrl), "failed");
                if (strict)
                {
                    throw new InvalidOperationException($"Falha ao enviar alerta para o MS Teams. Status: {(int)response.StatusCode}. Resposta: {error}");
                }
            }
            else
            {
                _logger.LogInformation("Alerta enviado com sucesso para o MS Teams. Empresa: {CompanyId}", settings.CompanyId);
                await LogNotificationAsync(settings.CompanyId, strict ? null : alert.Id, "teams", SafeWebhookRecipient(settings.TeamsWebhookUrl), "success");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exceção ao enviar notificação de alerta para o MS Teams da empresa {CompanyId}", settings.CompanyId);
            await LogNotificationAsync(settings.CompanyId, strict ? null : alert.Id, "teams", SafeWebhookRecipient(settings.TeamsWebhookUrl), "failed");
            if (strict)
            {
                throw;
            }
        }
    }

    private async Task SendDiscordAlertAsync(Alert alert, NotificationSettings settings, CancellationToken cancellationToken, bool strict = false)
    {
        if (string.IsNullOrWhiteSpace(settings.DiscordWebhookUrl))
        {
            const string message = "Discord habilitado, mas URL de webhook está vazia.";
            _logger.LogWarning("{Message} Empresa: {CompanyId}", message, settings.CompanyId);
            await LogNotificationAsync(settings.CompanyId, strict ? null : alert.Id, "discord", string.Empty, "failed");
            if (strict)
            {
                throw new InvalidOperationException(message);
            }
            return;
        }

        try
        {
            var webhookUrl = _encryptionService.Decrypt(settings.DiscordWebhookUrl);
            var payload = new
            {
                embeds = new[]
                {
                    new
                    {
                        title = $"ALERTA {alert.Severity.ToString().ToUpper()}",
                        description = alert.Message,
                        color = alert.Severity.ToString().ToLower() switch
                        {
                            "critical" => 15158332,
                            "error" => 15158332,
                            "warning" => 16763904,
                            _ => 3447003
                        },
                        fields = new[]
                        {
                            new { name = "Tipo", value = alert.Type.ToString(), inline = true },
                            new { name = "Recurso", value = $"{alert.ResourceType} ({alert.ResourceId})", inline = true }
                        },
                        timestamp = DateTime.UtcNow.ToString("O")
                    }
                }
            };

            var client = _httpClientFactory.CreateClient();
            var response = await client.PostAsJsonAsync(webhookUrl, payload, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync(cancellationToken);
                _logger.LogError("Falha ao enviar alerta para o Discord. Status: {StatusCode}, Resposta: {Response}", response.StatusCode, error);
                await LogNotificationAsync(settings.CompanyId, strict ? null : alert.Id, "discord", SafeWebhookRecipient(webhookUrl), "failed");
                if (strict)
                {
                    throw new InvalidOperationException($"Falha ao enviar alerta para o Discord. Status: {(int)response.StatusCode}. Resposta: {error}");
                }
            }
            else
            {
                _logger.LogInformation("Alerta enviado com sucesso para o Discord. Empresa: {CompanyId}", settings.CompanyId);
                await LogNotificationAsync(settings.CompanyId, strict ? null : alert.Id, "discord", SafeWebhookRecipient(webhookUrl), "success");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exceção ao enviar notificação de alerta para o Discord da empresa {CompanyId}", settings.CompanyId);
            await LogNotificationAsync(settings.CompanyId, strict ? null : alert.Id, "discord", string.Empty, "failed");
            if (strict)
            {
                throw;
            }
        }
    }

    public async Task<bool> TestNotificationChannelAsync(string channel, NotificationSettings settings, CancellationToken cancellationToken)
    {
        var testAlert = new Alert
        {
            CompanyId = settings.CompanyId,
            Type = DunckOps.Domain.Enums.AlertType.StorageUnhealthy,
            Severity = DunckOps.Domain.Enums.AlertSeverity.Warning,
            // Same shape as real alerts: pt-BR message plus its English copy.
            Message = $"Este é um teste de integração do canal {channel}.",
            MessageEn = $"This is an integration test for the {channel} channel.",
            ResourceType = "system_test",
            ResourceId = Guid.NewGuid()
        };

        try
        {
            switch (channel.ToLower())
            {
                case "telegram":
                    await SendTelegramAlertAsync(testAlert, settings, cancellationToken, strict: true);
                    break;
                case "slack":
                    await SendSlackAlertAsync(testAlert, settings, cancellationToken, strict: true);
                    break;
                case "teams":
                    await SendTeamsAlertAsync(testAlert, settings, cancellationToken, strict: true);
                    break;
                case "discord":
                    await SendDiscordAlertAsync(testAlert, settings, cancellationToken, strict: true);
                    break;
                case "email":
                    await SendEmailAlertAsync(testAlert, settings, cancellationToken, strict: true);
                    break;
                case "mattermost":
                    await SendMattermostAsync(testAlert, settings, cancellationToken, strict: true);
                    break;
                case "webhook":
                    await SendWebhookAlertAsync(testAlert, settings, cancellationToken, strict: true);
                    break;
                default:
                    throw new ArgumentException(LocalizedText.Select($"Canal de notificação '{channel}' não é suportado.", $"Notification channel '{channel}' is not supported."), nameof(channel));
            }
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Falha no envio do alerta de teste para o canal {Channel}", channel);
            // Safe category only (never the raw provider text): enough to tell auth, connection and HTTP status apart.
            var cause = ex is InvalidOperationException { InnerException: { } inner } ? inner : ex;
            var reason = cause switch
            {
                System.Net.Mail.SmtpException { StatusCode: System.Net.Mail.SmtpStatusCode.MustIssueStartTlsFirst } =>
                    LocalizedText.Select(" O servidor SMTP exige TLS.", " The SMTP server requires TLS."),
                // SmtpClient reports a rejected login as GeneralFailure with its fixed (English) runtime text, not the 535 reply code.
                System.Net.Mail.SmtpException smtp when (int)smtp.StatusCode is 530 or 535 || smtp.Message.Contains("Authentication failed", StringComparison.OrdinalIgnoreCase) =>
                    LocalizedText.Select(" O servidor SMTP recusou o usuário ou a senha.", " The SMTP server rejected the username or password."),
                HttpRequestException { StatusCode: { } status } =>
                    LocalizedText.Select($" O destino respondeu HTTP {(int)status}.", $" The destination responded HTTP {(int)status}."),
                TaskCanceledException or TimeoutException =>
                    LocalizedText.Select(" O destino não respondeu a tempo.", " The destination did not respond in time."),
                _ when cause.GetBaseException() is System.Net.Sockets.SocketException =>
                    LocalizedText.Select(" Não foi possível conectar ao servidor informado.", " Could not connect to the given server."),
                _ => ""
            };
            throw new BusinessException(LocalizedText.Select(
                "Não foi possível enviar a notificação de teste. Verifique as configurações do canal.",
                "The test notification could not be sent. Check the channel settings.") + reason, "notification.test_failed");
        }
    }

    private async Task SendEmailAlertAsync(Alert alert, NotificationSettings settings, CancellationToken cancellationToken, bool strict = false)
    {
        var recipients = (settings.SmtpTo ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (string.IsNullOrWhiteSpace(settings.SmtpHost) || string.IsNullOrWhiteSpace(settings.SmtpFrom) || recipients.Length == 0)
        {
            const string message = "E-mail habilitado, mas servidor, remetente ou destinatários estão vazios.";
            await LogNotificationAsync(settings.CompanyId, strict ? null : alert.Id, "email", string.Empty, "failed");
            if (strict) throw new InvalidOperationException(message);
            return;
        }
        try
        {
            using var mail = new System.Net.Mail.MailMessage { From = new System.Net.Mail.MailAddress(settings.SmtpFrom),
                Subject = strict
                    ? LocalizedText.Select("[DunckOps] Teste de notificação", "[DunckOps] Test notification")
                    : $"[DunckOps] {alert.Severity.ToString().ToUpperInvariant()}: {alert.Type}",
                Body = $"{alert.Message}{(string.IsNullOrEmpty(alert.MessageEn) ? "" : "\n\n" + alert.MessageEn)}\n\nRecurso / Resource: {alert.ResourceType} ({alert.ResourceId})\n{DateTime.UtcNow:O}" };
            foreach (var to in recipients) mail.To.Add(to);
            using var smtp = new System.Net.Mail.SmtpClient(settings.SmtpHost, settings.SmtpPort ?? (settings.SmtpUseTls ? 587 : 25))
            {
                EnableSsl = settings.SmtpUseTls,
                Timeout = 30000,
                Credentials = string.IsNullOrWhiteSpace(settings.SmtpUsername) ? null
                    : new System.Net.NetworkCredential(settings.SmtpUsername, string.IsNullOrEmpty(settings.SmtpPassword) ? "" : _encryptionService.Decrypt(settings.SmtpPassword))
            };
            await smtp.SendMailAsync(mail, cancellationToken);
            await LogNotificationAsync(settings.CompanyId, strict ? null : alert.Id, "email", string.Join(",", recipients), "success");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Never log credentials: the SMTP exception message carries only the server reply.
            _logger.LogError("Falha ao enviar alerta por e-mail da empresa {CompanyId}: {Error}", settings.CompanyId, ex.Message);
            await LogNotificationAsync(settings.CompanyId, strict ? null : alert.Id, "email", string.Join(",", recipients), "failed");
            if (strict) throw new InvalidOperationException($"Falha ao enviar e-mail: {ex.Message}", ex);
        }
    }

    private async Task SendMattermostAsync(Alert alert, NotificationSettings settings, CancellationToken ct, bool strict = false)
    {
        var recipient = string.Empty;
        try
        {
            var url = _encryptionService.Decrypt(settings.MattermostUrl ?? string.Empty);
            recipient = SafeWebhookRecipient(url);
            using var client = _httpClientFactory.CreateClient("mattermost");
            var text = string.IsNullOrEmpty(alert.MessageEn) ? alert.Message : alert.Message + "\n\n" + alert.MessageEn;
            using var response = await client.PostAsJsonAsync(url, new { text }, ct);
            response.EnsureSuccessStatusCode();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            await LogNotificationAsync(settings.CompanyId, strict ? null : alert.Id, "mattermost", recipient, "failed");
            if (strict) throw new HttpRequestException("Mattermost delivery failed.", ex, (ex as HttpRequestException)?.StatusCode);
            return;
        }
        await LogNotificationAsync(settings.CompanyId, strict ? null : alert.Id, "mattermost", recipient, "success");
    }

    // Generic webhook: JSON POST; with a secret, X-DunckOps-Signature = "sha256=" + HMAC-SHA256(secret, body) in hex.
    private async Task SendWebhookAlertAsync(Alert alert, NotificationSettings settings, CancellationToken cancellationToken, bool strict = false)
    {
        if (string.IsNullOrWhiteSpace(settings.WebhookUrl))
        {
            const string message = "Webhook habilitado, mas a URL está vazia.";
            await LogNotificationAsync(settings.CompanyId, strict ? null : alert.Id, "webhook", string.Empty, "failed");
            if (strict) throw new InvalidOperationException(message);
            return;
        }
        string url = "";
        try
        {
            url = _encryptionService.Decrypt(settings.WebhookUrl);
            var body = System.Text.Json.JsonSerializer.Serialize(new
            {
                @event = strict ? "alert.test" : "alert",
                alert = new { id = alert.Id, severity = alert.Severity.ToString().ToLowerInvariant(), type = strict ? "TestNotification" : alert.Type.ToString(),
                    message = alert.Message, messageEn = alert.MessageEn, resourceType = alert.ResourceType, resourceId = alert.ResourceId, createdAt = alert.CreatedAt },
                sentAt = DateTime.UtcNow
            });
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
            if (!string.IsNullOrEmpty(settings.WebhookSecret))
            {
                var key = System.Text.Encoding.UTF8.GetBytes(_encryptionService.Decrypt(settings.WebhookSecret));
                var signature = Convert.ToHexString(System.Security.Cryptography.HMACSHA256.HashData(key, System.Text.Encoding.UTF8.GetBytes(body))).ToLowerInvariant();
                request.Headers.Add("X-DunckOps-Signature", "sha256=" + signature);
            }
            var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(15);
            using var response = await client.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var error = $"HTTP {(int)response.StatusCode}";
                _logger.LogWarning("Webhook delivery refused for company {CompanyId}: {Error}", settings.CompanyId, error);
                await LogNotificationAsync(settings.CompanyId, strict ? null : alert.Id, "webhook", SafeWebhookRecipient(url), "failed");
                if (strict) throw new InvalidOperationException($"Falha ao enviar webhook: {error}.", new HttpRequestException(error, null, response.StatusCode));
                return;
            }
            await LogNotificationAsync(settings.CompanyId, strict ? null : alert.Id, "webhook", SafeWebhookRecipient(url), "success");
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !(strict && ex is InvalidOperationException))
        {
            _logger.LogError("Falha ao enviar alerta por webhook da empresa {CompanyId}: {Error}", settings.CompanyId, ex.Message);
            await LogNotificationAsync(settings.CompanyId, strict ? null : alert.Id, "webhook", SafeWebhookRecipient(url), "failed");
            if (strict) throw new InvalidOperationException($"Falha ao enviar webhook: {ex.Message}", ex);
        }
    }

    private static string SafeWebhookRecipient(string? webhookUrl)
    {
        if (string.IsNullOrWhiteSpace(webhookUrl))
        {
            return string.Empty;
        }

        return Uri.TryCreate(webhookUrl, UriKind.Absolute, out var uri)
            ? $"{uri.Host}/..."
            : "webhook/...";
    }

    private async Task LogNotificationAsync(Guid companyId, Guid? alertId, string channel, string recipient, string status)
    {
        try
        {
            var log = new NotificationLog
            {
                CompanyId = companyId,
                AlertId = alertId,
                Channel = channel,
                Recipient = recipient,
                Status = status,
                ErrorMessage = status == "failed" ? "notification.delivery_failed" : null
            };

            _context.NotificationLogs.Add(log);
            await _context.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erro ao gravar log de notificação no banco de dados para a empresa {CompanyId}", companyId);
        }
    }
}
