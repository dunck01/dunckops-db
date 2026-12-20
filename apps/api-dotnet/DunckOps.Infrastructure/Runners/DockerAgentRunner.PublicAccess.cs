using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Exceptions;

namespace DunckOps.Infrastructure.Runners;

public partial class DockerAgentRunner
{
    public async Task<DockerPublicAccessState> SetPublicAccessAsync(string containerName, bool enabled, int internalPort, int? publicPort, string? allow,
        CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(60));
        HttpResponseMessage response;
        try
        {
            response = await _httpClient.PostAsJsonAsync($"/api/containers/{Uri.EscapeDataString(containerName)}/public-access",
                new { enabled, internalPort, publicPort, allow }, cts.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new ServiceUnavailableException(LocalizedText.Select(
                "O agente Docker não respondeu. Tente de novo em instantes.", "The Docker agent did not respond. Try again in a moment."),
                "public_access.agent_unavailable");
        }
        using (response)
        {
            if (response.IsSuccessStatusCode)
                return await response.Content.ReadFromJsonAsync<DockerPublicAccessState>(cancellationToken: cancellationToken)
                    ?? throw new ServiceUnavailableException(LocalizedText.Select("Resposta vazia do agente.", "Empty agent response."), "public_access.agent_unavailable");

            string? code = null;
            try { code = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken)).RootElement.GetProperty("code").GetString(); }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException) { }
            throw (response.StatusCode, code) switch
            {
                (HttpStatusCode.NotFound, _) => new BusinessException(LocalizedText.Select(
                    "O container deste banco não foi encontrado no servidor.", "This database's container was not found on the server."), "public_access.container_not_found"),
                (_, "public_access.port_in_use") => new BusinessException(LocalizedText.Select(
                    "Essa porta já está em uso no servidor. Escolha outra ou deixe em branco para o DunckOps escolher.",
                    "That port is already in use on the server. Choose another or leave it blank for DunckOps to choose."), "public_access.port_in_use"),
                (_, "public_access.no_network") => new BusinessException(LocalizedText.Select(
                    "Não foi possível identificar a rede Docker deste banco.", "Could not identify this database's Docker network."), "public_access.no_network"),
                (_, "public_access.invalid_request") => new BusinessException(LocalizedText.Select(
                    "Porta ou lista de IPs inválida.", "Invalid port or IP list."), "public_access.invalid_request"),
                _ => new ServiceUnavailableException(LocalizedText.Select(
                    "O agente não conseguiu aplicar o acesso pela internet.", "The agent could not apply internet access."), "public_access.apply_failed")
            };
        }
    }
}
