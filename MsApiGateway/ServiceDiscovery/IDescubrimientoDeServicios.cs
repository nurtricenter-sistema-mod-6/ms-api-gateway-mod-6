namespace MsApiGateway.ServiceDiscovery;

/// <summary>
/// Puerto de Service Discovery: devuelve las instancias saludables de un microservicio
/// (id de instancia → URL base). En producción lo implementa Consul; los tests lo reemplazan
/// por un doble para no depender de la infraestructura.
/// </summary>
public interface IDescubrimientoDeServicios
{
    Task<IReadOnlyDictionary<string, string>> ObtenerDestinosSaludablesAsync(string nombreServicio, CancellationToken cancellationToken);
}
