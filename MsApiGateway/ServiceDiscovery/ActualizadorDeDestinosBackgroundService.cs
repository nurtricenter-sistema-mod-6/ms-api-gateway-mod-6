using MsApiGateway.Configuracion;
using RouteConfig = Yarp.ReverseProxy.Configuration.RouteConfig;
using ClusterConfig = Yarp.ReverseProxy.Configuration.ClusterConfig;
using DestinationConfig = Yarp.ReverseProxy.Configuration.DestinationConfig;
using InMemoryConfigProvider = Yarp.ReverseProxy.Configuration.InMemoryConfigProvider;

namespace MsApiGateway.ServiceDiscovery;

/// <summary>
/// Consulta periódicamente el Service Discovery (Consul) para saber qué instancias de cada
/// microservicio de la sección "Servicios" están saludables en este momento, y actualiza en
/// caliente los destinos de cada cluster de YARP mediante InMemoryConfigProvider.Update().
/// Si un servicio se cae, su health check en Consul empieza a fallar, deja de aparecer en la
/// consulta y el Gateway deja de enviarle tráfico — sin reiniciar nada ni tocar
/// configuración estática. Con varias réplicas sanas, YARP balancea entre ellas.
/// </summary>
public sealed class ActualizadorDeDestinosBackgroundService : BackgroundService
{
    private readonly IDescubrimientoDeServicios _descubrimiento;
    private readonly InMemoryConfigProvider _configProvider;
    private readonly IReadOnlyList<RouteConfig> _rutas;
    private readonly IReadOnlyList<ServicioDestino> _servicios;
    private readonly TimeSpan _intervalo;
    private readonly ILogger<ActualizadorDeDestinosBackgroundService> _logger;

    public ActualizadorDeDestinosBackgroundService(
        IDescubrimientoDeServicios descubrimiento,
        InMemoryConfigProvider configProvider,
        IReadOnlyList<RouteConfig> rutas,
        IReadOnlyList<ServicioDestino> servicios,
        IConfiguration configuration,
        ILogger<ActualizadorDeDestinosBackgroundService> logger)
    {
        _descubrimiento = descubrimiento;
        _configProvider = configProvider;
        _rutas = rutas;
        _servicios = servicios;
        _intervalo = TimeSpan.FromSeconds(configuration.GetValue("ServiceDiscovery:IntervaloSegundos", 30));
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Primera actualización inmediata: no tiene sentido esperar el intervalo completo
        // antes de poder enrutar tráfico la primera vez que arranca el Gateway.
        await ActualizarDestinosAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_intervalo, stoppingToken);
            }
            catch (TaskCanceledException)
            {
                break;
            }

            await ActualizarDestinosAsync(stoppingToken);
        }
    }

    private async Task ActualizarDestinosAsync(CancellationToken cancellationToken)
    {
        var nuevosClusters = new List<ClusterConfig>();

        foreach (var servicio in _servicios)
        {
            var destinos = new Dictionary<string, DestinationConfig>();

            try
            {
                var saludables = await _descubrimiento.ObtenerDestinosSaludablesAsync(servicio.Nombre, cancellationToken);
                foreach (var (id, direccion) in saludables)
                    destinos[id] = new DestinationConfig { Address = direccion };
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "[ServiceDiscovery] No se pudo consultar Consul para el servicio '{Servicio}'.", servicio.Nombre);
            }

            nuevosClusters.Add(new ClusterConfig { ClusterId = servicio.ClusterId, Destinations = destinos });
            _logger.LogInformation("[ServiceDiscovery] {Servicio}: {Cantidad} instancia(s) saludable(s).", servicio.Nombre, destinos.Count);
        }

        _configProvider.Update(_rutas, nuevosClusters);
    }
}
