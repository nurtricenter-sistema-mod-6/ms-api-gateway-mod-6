namespace MsApiGateway.Seguridad;

/// <summary>
/// Usuarios que pueden iniciar sesión en el Gateway y el vínculo de cada usuario con rol
/// paciente con su paciente de BC1 (claim paciente_id, S4).
/// </summary>
public interface IRepositorioDeUsuarios
{
    UsuariosDemo.UsuarioDemo? Validar(string? usuario, string? password);

    /// <summary>Paciente vinculado al usuario, o null si no tiene vínculo.</summary>
    Guid? PacienteVinculado(string usuario);

    ResultadoVinculo VincularPaciente(string usuario, Guid pacienteId);

    /// <summary>S4: repartidor de BC6 vinculado al usuario, o null si no tiene vínculo.</summary>
    Guid? RepartidorVinculado(string usuario);

    ResultadoVinculo VincularRepartidor(string usuario, Guid repartidorId);
}

public enum ResultadoVinculo
{
    Vinculado,
    UsuarioInexistente,
    UsuarioNoEsPaciente,
    UsuarioNoEsRepartidor,
}
