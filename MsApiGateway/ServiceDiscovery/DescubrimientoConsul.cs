using Consul;

namespace MsApiGateway.ServiceDiscovery;

/// <summary>
/// Adaptador de Consul: pregunta por las instancias que pasan su health check con una consulta
/// bloqueante (<c>index</c> + <c>wait</c>), así el gateway se entera de un cambio en cuanto
/// Consul lo registra, sin sondear.
/// </summary>
public sealed class DescubrimientoConsul : IDescubrimientoDeServicios
{
    // Menor que el timeout del HttpClient de Consul.NET; Consul le suma hasta 1/16 de jitter.
    private static readonly TimeSpan EsperaMaxima = TimeSpan.FromSeconds(55);

    private readonly IConsulClient _consulClient;

    public DescubrimientoConsul(IConsulClient consulClient) => _consulClient = consulClient;

    public async Task<DestinosSaludables> EsperarCambioAsync(string nombreServicio, ulong indiceConocido, CancellationToken cancellationToken)
    {
        var opciones = new QueryOptions { WaitIndex = indiceConocido, WaitTime = EsperaMaxima };
        var respuesta = await _consulClient.Health.Service(nombreServicio, null, true, opciones, cancellationToken);
        var destinos = respuesta.Response.ToDictionary(
            entrada => entrada.Service.ID,
            entrada => ConstruirDireccion(entrada.Service.Address, entrada.Service.Port));
        return new DestinosSaludables(respuesta.LastIndex, destinos);
    }

    // Los servicios .NET y los de Python registran la dirección con o sin esquema
    // ("http://10.0.0.5" o "10.0.0.5"); YARP necesita una URL completa.
    private static string ConstruirDireccion(string direccion, int puerto)
    {
        var conEsquema = direccion.Contains("://") ? direccion : $"http://{direccion}";
        return $"{conEsquema.TrimEnd('/')}:{puerto}";
    }
}
