namespace MsApiGateway.Seguridad;

/// <summary>
/// Usuarios de demostración, uno por rol del sistema. En producción vendrían de un
/// Identity Provider; para la defensa basta con este catálogo en memoria. Las contraseñas
/// no están aquí: las inyecta la configuración (<see cref="ClavesDeUsuarios"/>, S6).
/// </summary>
public static class UsuariosDemo
{
    public sealed record UsuarioDemo(string Usuario, string Rol);

    public static readonly IReadOnlyList<UsuarioDemo> Todos = new[]
    {
        new UsuarioDemo("admin", Roles.Admin),
        new UsuarioDemo("nutricionista", Roles.Nutricionista),
        new UsuarioDemo("paciente", Roles.Paciente),
        new UsuarioDemo("cocina", Roles.Cocina),
        new UsuarioDemo("repartidor", Roles.Repartidor),
    };
}

public static class Roles
{
    public const string Admin = "admin";
    public const string Nutricionista = "nutricionista";
    public const string Paciente = "paciente";
    public const string Cocina = "cocina";
    public const string Repartidor = "repartidor";

    public static readonly IReadOnlySet<string> Todos = new HashSet<string>(StringComparer.Ordinal)
    {
        Admin, Nutricionista, Paciente, Cocina, Repartidor,
    };
}
