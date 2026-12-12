namespace MsApiGateway.ServiceDiscovery;

/// <summary>
/// Instancias saludables de un microservicio (id de instancia → URL base) y el índice de
/// Consul que identifica ese estado.
/// </summary>
public sealed record DestinosSaludables(ulong Indice, IReadOnlyDictionary<string, string> Destinos);

/// <summary>
/// Puerto de Service Discovery. En producción lo implementa Consul; los tests lo reemplazan por un
/// doble para no depender de la infraestructura.
/// </summary>
public interface IDescubrimientoDeServicios
{
    /// <summary>
    /// Consulta bloqueante (R-12): responde en cuanto el estado del servicio deja de ser el de
    /// <paramref name="indiceConocido"/>, o al vencer la espera máxima con el mismo estado. Con
    /// <paramref name="indiceConocido"/> = 0 responde de inmediato.
    /// </summary>
    Task<DestinosSaludables> EsperarCambioAsync(string nombreServicio, ulong indiceConocido, CancellationToken cancellationToken);
}
