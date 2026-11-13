namespace MsApiGateway.Enrutamiento;

/// <summary>
/// Una fila de matriz-roles.json (S20): la ruta pública (con el prefijo del servicio), los
/// métodos HTTP y los roles que pueden usarla. El Gateway crea una ruta YARP por fila.
/// </summary>
public sealed class FilaMatrizRoles
{
    public string Ruta { get; init; } = string.Empty;
    public string[] Metodos { get; init; } = [];
    public string[] Roles { get; init; } = [];
}
