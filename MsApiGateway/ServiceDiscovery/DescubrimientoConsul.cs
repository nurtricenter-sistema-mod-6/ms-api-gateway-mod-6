using Consul;

namespace MsApiGateway.ServiceDiscovery;

/// <summary>
/// Adaptador de Consul: pregunta por las instancias que pasan su health check.
/// </summary>
public sealed class DescubrimientoConsul : IDescubrimientoDeServicios
{
    private readonly IConsulClient _consulClient;

    public DescubrimientoConsul(IConsulClient consulClient) => _consulClient = consulClient;

    public async Task<IReadOnlyDictionary<string, string>> ObtenerDestinosSaludablesAsync(string nombreServicio, CancellationToken cancellationToken)
    {
        var respuesta = await _consulClient.Health.Service(nombreServicio, null, true, cancellationToken);
        return respuesta.Response.ToDictionary(
            entrada => entrada.Service.ID,
            entrada => ConstruirDireccion(entrada.Service.Address, entrada.Service.Port));
    }

    // Los servicios .NET y los de Python registran la dirección con o sin esquema
    // ("http://10.0.0.5" o "10.0.0.5"); YARP necesita una URL completa.
    private static string ConstruirDireccion(string direccion, int puerto)
    {
        var conEsquema = direccion.Contains("://") ? direccion : $"http://{direccion}";
        return $"{conEsquema.TrimEnd('/')}:{puerto}";
    }
}
