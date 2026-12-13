namespace MsApiGateway.Tests.Infraestructura;

/// <summary>
/// Secretos que solo existen en los tests (S6): el código y appsettings.json no traen ninguno,
/// así que la fábrica los inyecta como configuración.
/// </summary>
public static class SecretosDePrueba
{
    public const string Jwt = "secreto-de-pruebas-del-gateway-de-al-menos-32-bytes";
    public const string RabbitMqUsuario = "usuario-prueba-broker";
    public const string RabbitMqPassword = "clave-prueba-broker";

    public static readonly IReadOnlyDictionary<string, string> Claves = new Dictionary<string, string>
    {
        ["admin"] = "clave-prueba-admin",
        ["nutricionista"] = "clave-prueba-nutricionista",
        ["paciente"] = "clave-prueba-paciente",
        ["cocina"] = "clave-prueba-cocina",
        ["repartidor"] = "clave-prueba-repartidor",
    };
}
