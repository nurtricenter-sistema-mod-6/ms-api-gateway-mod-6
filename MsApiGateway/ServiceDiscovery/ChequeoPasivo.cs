using Yarp.ReverseProxy.Configuration;

namespace MsApiGateway.ServiceDiscovery;

/// <summary>
/// Health check pasivo de YARP (R-12): un destino cuyas solicitudes reales fallan en el transporte
/// (conexión rechazada, timeout) sale del balanceo sin esperar a que Consul lo marque crítico, y
/// vuelve a probarse pasado <see cref="ReactivacionSegundos"/>. Con una sola instancia sana no
/// cambia nada: la política por defecto de YARP (HealthyOrPanic) la sigue usando.
/// Sección <c>ServiceDiscovery:ChequeoPasivo</c>.
/// </summary>
public sealed class ChequeoPasivo
{
    public int VentanaSegundos { get; init; } = 30;
    public int MinimoDeSolicitudes { get; init; } = 3;
    public double TasaDeFallos { get; init; } = 0.5;
    public int ReactivacionSegundos { get; init; } = 30;

    public ClusterConfig Cluster(string clusterId, IReadOnlyDictionary<string, string> destinos) => new()
    {
        ClusterId = clusterId,
        Destinations = destinos.ToDictionary(d => d.Key, d => new DestinationConfig { Address = d.Value }),
        HealthCheck = new HealthCheckConfig
        {
            Passive = new PassiveHealthCheckConfig
            {
                Enabled = true,
                Policy = "TransportFailureRate",
                ReactivationPeriod = TimeSpan.FromSeconds(ReactivacionSegundos),
            },
        },
    };
}
