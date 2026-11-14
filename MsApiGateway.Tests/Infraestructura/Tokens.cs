using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace MsApiGateway.Tests.Infraestructura;

/// <summary>Firma tokens con la misma configuración Jwt que el Gateway (sin pasar por el login).</summary>
public static class Tokens
{
    public static string Para(FabricaGateway fabrica, string rol, Guid? pacienteId = null) =>
        ConRoles(fabrica, [rol], pacienteId);

    /// <summary>Varios roles se serializan como un arreglo JSON en el claim "rol" (token malformado para S26).</summary>
    public static string ConRoles(FabricaGateway fabrica, string[] roles, Guid? pacienteId = null)
    {
        var jwt = fabrica.Services.GetRequiredService<IConfiguration>().GetSection("Jwt");
        var claims = new List<Claim> { new(JwtRegisteredClaimNames.Sub, roles[0]) };
        claims.AddRange(roles.Select(r => new Claim("rol", r)));
        if (pacienteId is not null)
            claims.Add(new Claim("paciente_id", pacienteId.Value.ToString()));

        var token = new JwtSecurityToken(
            issuer: jwt["Issuer"],
            audience: jwt["Audience"],
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(10),
            signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt["Secret"]!)), SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public static IReadOnlyDictionary<string, string> Claims(string token) =>
        new JwtSecurityTokenHandler().ReadJwtToken(token).Claims
            .GroupBy(c => c.Type)
            .ToDictionary(g => g.Key, g => g.First().Value);
}
