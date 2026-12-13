using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace MsApiGateway.Salud;

/// <summary>Conexión con el broker para /health (sección RabbitMq, igual que los servicios .NET).</summary>
public sealed class RabbitMqOptions
{
    public string HostName { get; set; } = "localhost";
    public int Port { get; set; } = 5672;
    // S6: sin valor por defecto; el Gateway no arranca si faltan (Program.cs).
    public string UserName { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
}

/// <summary>
/// H2: el broker está sano si se puede abrir (y cerrar) una conexión.
/// El Gateway no publica ni consume eventos: no mantiene una conexión abierta.
/// </summary>
public sealed class RabbitMqHealthCheck : IHealthCheck
{
    private static readonly TimeSpan Espera = TimeSpan.FromSeconds(3);
    private readonly RabbitMqOptions _opciones;

    public RabbitMqHealthCheck(IOptions<RabbitMqOptions> opciones) => _opciones = opciones.Value;

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var fabrica = new ConnectionFactory
        {
            HostName = _opciones.HostName,
            Port = _opciones.Port,
            UserName = _opciones.UserName,
            Password = _opciones.Password,
            RequestedConnectionTimeout = Espera,
            AutomaticRecoveryEnabled = false,
        };

        try
        {
            // CreateConnection es síncrono en RabbitMQ.Client 6: se espera con el token del check.
            await Task.Run(() =>
            {
                using var conexion = fabrica.CreateConnection("api-gateway-health");
                conexion.Close();
            }, cancellationToken).WaitAsync(Espera + Espera, cancellationToken);
            return HealthCheckResult.Healthy("Conexión con RabbitMQ disponible.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy("RabbitMQ no está disponible.");
        }
    }
}
