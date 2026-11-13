using System.Collections.Concurrent;

namespace MsApiGateway.Seguridad;

/// <summary>
/// Catálogo de usuarios demo con los vínculos usuario → paciente en memoria (D1).
/// El vínculo inicial sale de la configuración (Seguridad:Usuarios:&lt;usuario&gt;:PacienteId,
/// variable de entorno Seguridad__Usuarios__paciente__PacienteId) y el admin puede cambiarlo
/// en caliente con PUT /auth/usuarios/{usuario}/paciente. Se pierde al reiniciar el Gateway.
/// </summary>
public sealed class RepositorioDeUsuariosEnMemoria : IRepositorioDeUsuarios
{
    private readonly ConcurrentDictionary<string, Guid> _vinculos = new(StringComparer.Ordinal);

    public RepositorioDeUsuariosEnMemoria(IConfiguration configuration)
    {
        foreach (var usuario in UsuariosDemo.Todos)
        {
            var valor = configuration[$"Seguridad:Usuarios:{usuario.Usuario}:PacienteId"];
            if (string.IsNullOrWhiteSpace(valor))
                continue;

            // Un vínculo mal configurado es un error de despliegue: el Gateway no arranca.
            if (!Guid.TryParse(valor, out var pacienteId) || pacienteId == Guid.Empty)
                throw new InvalidOperationException(
                    $"Seguridad:Usuarios:{usuario.Usuario}:PacienteId no es un identificador de paciente válido.");
            if (VincularPaciente(usuario.Usuario, pacienteId) != ResultadoVinculo.Vinculado)
                throw new InvalidOperationException(
                    $"Seguridad:Usuarios:{usuario.Usuario}:PacienteId solo se admite en usuarios con rol paciente.");
        }
    }

    public UsuariosDemo.UsuarioDemo? Validar(string? usuario, string? password) =>
        UsuariosDemo.Todos.FirstOrDefault(u => u.Usuario == usuario && u.Password == password);

    public Guid? PacienteVinculado(string usuario) =>
        _vinculos.TryGetValue(usuario, out var pacienteId) ? pacienteId : null;

    public ResultadoVinculo VincularPaciente(string usuario, Guid pacienteId)
    {
        var encontrado = UsuariosDemo.Todos.FirstOrDefault(u => u.Usuario == usuario);
        if (encontrado is null)
            return ResultadoVinculo.UsuarioInexistente;
        if (encontrado.Rol != Roles.Paciente)
            return ResultadoVinculo.UsuarioNoEsPaciente;

        _vinculos[usuario] = pacienteId;
        return ResultadoVinculo.Vinculado;
    }
}
