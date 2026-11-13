using System.Net.Http.Headers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using MsApiGateway.Seguridad;
using MsApiGateway.ServiceDiscovery;
using Yarp.ReverseProxy.Forwarder;

namespace MsApiGateway.Tests.Infraestructura;

/// <summary>
/// Gateway en memoria sin Consul ni RabbitMQ: el Service Discovery, el cliente HTTP hacia los
/// servicios y las comprobaciones de /health se reemplazan por dobles configurables.
/// </summary>
public sealed class FabricaGateway : WebApplicationFactory<Program>
{
    private readonly Dictionary<string, string> _ajustes = new()
    {
        // Los tests de la matriz hacen cientos de solicitudes desde la misma "IP".
        ["LimitesDeTasa:General:Permitidas"] = "100000",
        ["LimitesDeTasa:Login:Permitidas"] = "100000",
    };

    public DescubrimientoFalso Descubrimiento { get; } = new();
    public HttpMessageHandler? DestinoFalso { get; set; }
    public HealthStatus EstadoConsul { get; set; } = HealthStatus.Healthy;
    public HealthStatus EstadoBroker { get; set; } = HealthStatus.Healthy;
    public bool ComprobacionesDeSaludReales { get; set; }
    public IRepositorioDeUsuarios? Usuarios { get; set; }

    public FabricaGateway ConAjuste(string clave, string valor)
    {
        _ajustes[clave] = valor;
        return this;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        foreach (var (clave, valor) in _ajustes)
            builder.UseSetting(clave, valor);

        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IDescubrimientoDeServicios>(Descubrimiento);
            if (DestinoFalso is not null)
                services.AddSingleton<IForwarderHttpClientFactory>(new FabricaDeClienteFalsa(DestinoFalso));
            if (Usuarios is not null)
                services.AddSingleton(Usuarios);
            if (!ComprobacionesDeSaludReales)
            {
                services.Configure<HealthCheckServiceOptions>(opciones =>
                {
                    opciones.Registrations.Clear();
                    opciones.Registrations.Add(new HealthCheckRegistration("consul", new ComprobacionFija(() => EstadoConsul), null, null));
                    opciones.Registrations.Add(new HealthCheckRegistration("rabbitmq", new ComprobacionFija(() => EstadoBroker), null, null));
                });
            }
        });
    }

    public HttpRequestMessage Solicitud(HttpMethod metodo, string ruta, string? token = null)
    {
        var solicitud = new HttpRequestMessage(metodo, ruta);
        if (token is not null)
            solicitud.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return solicitud;
    }
}

public sealed class DescubrimientoFalso : IDescubrimientoDeServicios
{
    public Dictionary<string, string> Destinos { get; } = new();

    public Task<IReadOnlyDictionary<string, string>> ObtenerDestinosSaludablesAsync(string nombreServicio, CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<string, string> resultado = Destinos.TryGetValue(nombreServicio, out var direccion)
            ? new Dictionary<string, string> { [$"{nombreServicio}-1"] = direccion }
            : new Dictionary<string, string>();
        return Task.FromResult(resultado);
    }
}

public sealed class FabricaDeClienteFalsa : IForwarderHttpClientFactory
{
    private readonly HttpMessageHandler _manejador;

    public FabricaDeClienteFalsa(HttpMessageHandler manejador) => _manejador = manejador;

    public HttpMessageInvoker CreateClient(ForwarderHttpClientContext context) => new(_manejador, disposeHandler: false);
}

public sealed class ManejadorFalso : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

    public ManejadorFalso(Func<HttpRequestMessage, HttpResponseMessage> responder) => _responder = responder;

    public List<string> RutasRecibidas { get; } = new();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        RutasRecibidas.Add(request.RequestUri!.AbsolutePath);
        return Task.FromResult(_responder(request));
    }
}

public sealed class ComprobacionFija : IHealthCheck
{
    private readonly Func<HealthStatus> _estado;

    public ComprobacionFija(Func<HealthStatus> estado) => _estado = estado;

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(new HealthCheckResult(_estado(), "estado fijado por el test"));
}
