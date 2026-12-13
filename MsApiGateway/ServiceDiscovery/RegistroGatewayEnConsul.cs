using System.Net;
using System.Net.Sockets;
using Consul;

namespace MsApiGateway.ServiceDiscovery;

/// <summary>
/// Registra el propio Gateway en Consul al arrancar (con health check a GET /health) y lo da
/// de baja al apagarse, para que en la UI de Consul se vea el sistema completo.
/// Si ServiceDiscovery:Registro:Host está vacío se usa la IP del contenedor en la red Docker.
/// R-1: el registro se comprueba cada ServiceDiscovery:ReRegistroSegundos y se rehace si Consul lo perdió.
/// </summary>
public sealed class RegistroGatewayEnConsul : BackgroundService
{
    private readonly IConsulClient _consulClient;
    private readonly IConfiguration _configuration;
    private readonly ILogger<RegistroGatewayEnConsul> _logger;
    private string? _registroId;

    public RegistroGatewayEnConsul(IConsulClient consulClient, IConfiguration configuration, ILogger<RegistroGatewayEnConsul> logger)
    {
        _consulClient = consulClient;
        _configuration = configuration;
        _logger = logger;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_configuration.GetValue("ServiceDiscovery:Registro:Habilitado", false))
            return Task.CompletedTask;

        var nombre = _configuration.GetValue("ServiceDiscovery:Registro:Nombre", "api-gateway")!;
        var puerto = _configuration.GetValue("ServiceDiscovery:Registro:Puerto", 8080);
        var host = _configuration.GetValue<string>("ServiceDiscovery:Registro:Host");
        if (string.IsNullOrWhiteSpace(host))
            host = ObtenerIpLocal();

        _registroId = $"{nombre}-{Dns.GetHostName()}";
        var registro = new AgentServiceRegistration
        {
            ID = _registroId,
            Name = nombre,
            Address = host,
            Port = puerto,
            Tags = new[] { "nurtricenter", "gateway" },
            Check = new AgentServiceCheck
            {
                HTTP = $"http://{host}:{puerto}/health",
                Interval = TimeSpan.FromSeconds(10),
                Timeout = TimeSpan.FromSeconds(5),
                DeregisterCriticalServiceAfter = TimeSpan.FromMinutes(1),
            },
        };

        var intervalo = TimeSpan.FromSeconds(_configuration.GetValue("ServiceDiscovery:ReRegistroSegundos", 10));
        return new MantenedorDeRegistro(new AgenteConsul(_consulClient), intervalo, _logger)
            .MantenerAsync(registro, stoppingToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        // Primero se detiene el mantenimiento, para que no vuelva a registrar tras la baja.
        await base.StopAsync(cancellationToken);
        if (_registroId is null)
            return;

        try
        {
            await _consulClient.Agent.ServiceDeregister(_registroId, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[ServiceDiscovery] No se pudo dar de baja el Gateway en Consul.");
        }
    }

    private static string ObtenerIpLocal() =>
        Dns.GetHostAddresses(Dns.GetHostName())
            .First(ip => ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip))
            .ToString();
}
