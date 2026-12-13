using MsApiGateway.Configuracion;
using RouteConfig = Yarp.ReverseProxy.Configuration.RouteConfig;
using InMemoryConfigProvider = Yarp.ReverseProxy.Configuration.InMemoryConfigProvider;

namespace MsApiGateway.ServiceDiscovery;

/// <summary>
/// Mantiene los destinos de cada cluster de YARP iguales a las instancias sanas que Consul conoce.
/// Por cada microservicio de la sección "Servicios" corre una consulta bloqueante (R-12): Consul
/// responde en cuanto cambia el estado del servicio, así que una instancia que se da de baja o
/// pasa a crítica sale del balanceo sin esperar un intervalo de sondeo. La configuración de YARP
/// se reconstruye solo si cambia el conjunto de destinos, lo que además conserva el estado de
/// salud pasivo que YARP lleva por destino.
/// </summary>
public sealed class ActualizadorDeDestinosBackgroundService : BackgroundService
{
    private static readonly IReadOnlyDictionary<string, string> SinDestinos = new Dictionary<string, string>();

    private readonly IDescubrimientoDeServicios _descubrimiento;
    private readonly InMemoryConfigProvider _configProvider;
    private readonly IReadOnlyList<RouteConfig> _rutas;
    private readonly IReadOnlyList<ServicioDestino> _servicios;
    private readonly ChequeoPasivo _chequeoPasivo;
    private readonly TimeSpan _esperaTrasError;
    private readonly ILogger<ActualizadorDeDestinosBackgroundService> _logger;
    private readonly Dictionary<string, IReadOnlyDictionary<string, string>> _destinosPorCluster = new();
    private readonly object _candado = new();

    public ActualizadorDeDestinosBackgroundService(
        IDescubrimientoDeServicios descubrimiento,
        InMemoryConfigProvider configProvider,
        IReadOnlyList<RouteConfig> rutas,
        IReadOnlyList<ServicioDestino> servicios,
        ChequeoPasivo chequeoPasivo,
        IConfiguration configuration,
        ILogger<ActualizadorDeDestinosBackgroundService> logger)
    {
        _descubrimiento = descubrimiento;
        _configProvider = configProvider;
        _rutas = rutas;
        _servicios = servicios;
        _chequeoPasivo = chequeoPasivo;
        _esperaTrasError = TimeSpan.FromSeconds(configuration.GetValue("ServiceDiscovery:IntervaloSegundos", 10));
        _logger = logger;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(_servicios.Select(servicio => VigilarAsync(servicio, stoppingToken)));

    private async Task VigilarAsync(ServicioDestino servicio, CancellationToken cancellationToken)
    {
        ulong indice = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var estado = await _descubrimiento.EsperarCambioAsync(servicio.Nombre, indice, cancellationToken);
                // Si el índice retrocede (Consul reiniciado), se vuelve a empezar desde 0.
                indice = estado.Indice < indice ? 0 : estado.Indice;
                Publicar(servicio, estado.Destinos);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // R-1: sin Consul se conservan los últimos destinos sanos; el chequeo pasivo de YARP
                // sigue sacando del balanceo a los que fallen. Al volver se consulta desde 0.
                _logger.LogWarning(ex, "[ServiceDiscovery] No se pudo consultar Consul para el servicio '{Servicio}'; se conservan los últimos destinos.", servicio.Nombre);
                indice = 0;
                try
                {
                    await Task.Delay(_esperaTrasError, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private void Publicar(ServicioDestino servicio, IReadOnlyDictionary<string, string> destinos)
    {
        lock (_candado)
        {
            if (_destinosPorCluster.TryGetValue(servicio.ClusterId, out var anteriores) && MismosDestinos(anteriores, destinos))
                return;

            _destinosPorCluster[servicio.ClusterId] = destinos;
            var clusters = _servicios
                .Select(s => _chequeoPasivo.Cluster(s.ClusterId, _destinosPorCluster.GetValueOrDefault(s.ClusterId) ?? SinDestinos))
                .ToList();
            _configProvider.Update(_rutas, clusters);
        }

        _logger.LogInformation("[ServiceDiscovery] {Servicio}: {Cantidad} instancia(s) saludable(s).", servicio.Nombre, destinos.Count);
    }

    private static bool MismosDestinos(IReadOnlyDictionary<string, string> a, IReadOnlyDictionary<string, string> b) =>
        a.Count == b.Count && a.All(par => b.TryGetValue(par.Key, out var direccion) && direccion == par.Value);
}
