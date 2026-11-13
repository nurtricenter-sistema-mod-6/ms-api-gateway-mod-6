using Consul;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace MsApiGateway.Salud;

/// <summary>
/// S8 (H2, D10): sin Consul el Gateway no puede resolver destinos. Está sano si Consul responde
/// y tiene un líder elegido.
/// </summary>
public sealed class ConsulHealthCheck : IHealthCheck
{
    private static readonly TimeSpan Espera = TimeSpan.FromSeconds(3);
    private readonly IConsulClient _consul;

    public ConsulHealthCheck(IConsulClient consul) => _consul = consul;

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            using var limite = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limite.CancelAfter(Espera);
            var lider = await _consul.Status.Leader(limite.Token);
            return string.IsNullOrWhiteSpace(lider)
                ? HealthCheckResult.Unhealthy("Consul no tiene líder.")
                : HealthCheckResult.Healthy("Consul disponible.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy("Consul no está disponible.");
        }
    }
}
