using System.Collections.Concurrent;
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
        ["Jwt:Secret"] = SecretosDePrueba.Jwt,
        ["RabbitMq:UserName"] = SecretosDePrueba.RabbitMqUsuario,
        ["RabbitMq:Password"] = SecretosDePrueba.RabbitMqPassword,
    };

    public FabricaGateway()
    {
        foreach (var (usuario, clave) in SecretosDePrueba.Claves)
            _ajustes[$"Seguridad:Usuarios:{usuario}:Password"] = clave;
    }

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

    /// <summary>Quita un ajuste de los tests para comprobar que el Gateway no arranca sin él (S6).</summary>
    public FabricaGateway SinAjuste(string clave)
    {
        _ajustes.Remove(clave);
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
                    opciones.Registrations.Add(new HealthCheckRegistration("broker", new ComprobacionFija(() => EstadoBroker), null, null));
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

/// <summary>
/// Consul en memoria. <see cref="Destinos"/> fija una instancia por servicio e
/// <see cref="Instancias"/>, varias; el test puede cambiarlas con el Gateway ya arrancado.
/// </summary>
public sealed class DescubrimientoFalso : IDescubrimientoDeServicios
{
    public ConcurrentDictionary<string, string> Destinos { get; } = new();
    public ConcurrentDictionary<string, string[]> Instancias { get; } = new();

    public IReadOnlyDictionary<string, string> Saludables(string nombreServicio)
    {
        var resultado = new Dictionary<string, string>();
        if (Destinos.TryGetValue(nombreServicio, out var direccion))
            resultado[$"{nombreServicio}-1"] = direccion;
        if (Instancias.TryGetValue(nombreServicio, out var direcciones))
            for (var i = 0; i < direcciones.Length; i++)
                resultado[$"{nombreServicio}-{i + 1}"] = direcciones[i];
        return resultado;
    }

    /// <summary>Lo que tarda en vencer una consulta sin cambios (en Consul, hasta 55 s).</summary>
    public TimeSpan EsperaMaxima { get; set; } = TimeSpan.FromMilliseconds(200);

    private readonly Dictionary<string, (ulong Indice, IReadOnlyDictionary<string, string> Destinos)> _estados = new();

    // Como Consul: el índice sube cada vez que cambia el conjunto de instancias sanas.
    private (ulong Indice, IReadOnlyDictionary<string, string> Destinos) Estado(string nombreServicio)
    {
        lock (_estados)
        {
            var actuales = Saludables(nombreServicio);
            if (_estados.TryGetValue(nombreServicio, out var estado)
                && estado.Destinos.Count == actuales.Count
                && estado.Destinos.All(par => actuales.TryGetValue(par.Key, out var direccion) && direccion == par.Value))
                return estado;

            var nuevo = (estado.Indice + 1, actuales);
            _estados[nombreServicio] = nuevo;
            return nuevo;
        }
    }

    /// <summary>Consul inalcanzable: toda consulta falla (R-1).</summary>
    public bool Caido { get; set; }

    public async Task<DestinosSaludables> EsperarCambioAsync(string nombreServicio, ulong indiceConocido, CancellationToken cancellationToken)
    {
        var limite = DateTime.UtcNow + EsperaMaxima;
        while (true)
        {
            if (Caido)
                throw new HttpRequestException("Consul no responde");
            var (indice, destinos) = Estado(nombreServicio);
            if (indice != indiceConocido || DateTime.UtcNow >= limite)
                return new DestinosSaludables(indice, destinos);
            await Task.Delay(20, cancellationToken);
        }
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
