using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace MsApiGateway.Seguridad;

/// <summary>
/// Firma el JWT (HS256) que el cliente usa en todas las rutas. El rol viaja en el claim
/// "rol", que es el que leen los microservicios .NET (RoleClaimType) y los de Python.
/// </summary>
public sealed class EmisorDeTokens
{
    private readonly JwtOptions _opciones;

    public EmisorDeTokens(IOptions<JwtOptions> opciones) => _opciones = opciones.Value;

    /// <param name="pacienteId">
    /// S4: paciente vinculado al usuario. Solo viaja como claim "paciente_id" cuando el rol
    /// es paciente; sin vínculo no hay claim y los servicios responden 403 a sus recursos.
    /// </param>
    /// <param name="repartidorId">
    /// S4: repartidor de BC6 vinculado al usuario. Solo viaja como claim "repartidor_id" cuando el
    /// rol es repartidor; sin vínculo no hay claim y logística responde 403 a sus rutas.
    /// </param>
    public (string Token, DateTime ExpiraEn) Emitir(UsuariosDemo.UsuarioDemo usuario, Guid? pacienteId = null, Guid? repartidorId = null)
    {
        var expiraEn = DateTime.UtcNow.AddMinutes(_opciones.ExpiracionMinutos);
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, usuario.Usuario),
            new(JwtRegisteredClaimNames.Name, usuario.Usuario),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new("rol", usuario.Rol),
        };
        if (usuario.Rol == Roles.Paciente && pacienteId is { } id && id != Guid.Empty)
            claims.Add(new Claim("paciente_id", id.ToString()));
        if (usuario.Rol == Roles.Repartidor && repartidorId is { } rid && rid != Guid.Empty)
            claims.Add(new Claim("repartidor_id", rid.ToString()));

        var credenciales = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_opciones.Secret)),
            SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: _opciones.Issuer,
            audience: _opciones.Audience,
            claims: claims,
            expires: expiraEn,
            signingCredentials: credenciales);

        return (new JwtSecurityTokenHandler().WriteToken(token), expiraEn);
    }
}
