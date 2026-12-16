using System;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Domain.Entities;

using DunckOps.Domain.Enums;

namespace DunckOps.Infrastructure.Adapters;

internal static class TcpEngineConnectionTester
{
    public static async Task<bool> CanConnectAsync(DatabaseInstance instance, CancellationToken cancellationToken)
    {
        try
        {
            var host = instance.ResolveContainerName();
            if (string.IsNullOrWhiteSpace(host) || host.Equals(instance.Name, StringComparison.OrdinalIgnoreCase))
            {
                host = instance.Host?.Split(':')[0].Split(',')[0].Split('/')[0]?.Trim() ?? "localhost";
            }
            var port = instance.Port > 0 ? instance.Port : (instance.Engine switch
            {
                DatabaseEngine.Mysql or DatabaseEngine.Mariadb => 3306,
                DatabaseEngine.Mongodb => 27017,
                DatabaseEngine.Cassandra => 9042,
                _ => 5432
            });

            using var client = new TcpClient();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
            await client.ConnectAsync(host, port, timeoutCts.Token);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
