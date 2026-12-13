using System.Security.Cryptography;
using System.Text;

namespace MsApiGateway.Seguridad;

/// <summary>
/// Contraseñas de los usuarios demo (S6, R-8). No están en el código: salen de
/// Seguridad:Usuarios:&lt;usuario&gt;:Password (variable Seguridad__Usuarios__admin__Password, del .env).
/// Si falta alguna, el Gateway no arranca. En memoria solo se guarda su SHA-256 y la
/// comparación es de tiempo constante.
/// </summary>
public sealed class ClavesDeUsuarios
{
    private readonly Dictionary<string, byte[]> _hashes;

    private ClavesDeUsuarios(Dictionary<string, byte[]> hashes) => _hashes = hashes;

    public static ClavesDeUsuarios Desde(IConfiguration configuration)
    {
        var hashes = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var usuario in UsuariosDemo.Todos)
        {
            var clave = $"Seguridad:Usuarios:{usuario.Usuario}:Password";
            var valor = configuration[clave];
            if (string.IsNullOrWhiteSpace(valor))
                throw new InvalidOperationException(
                    $"Falta configurar {clave} (variable de entorno {clave.Replace(":", "__")}).");
            hashes[usuario.Usuario] = Hash(valor);
        }
        return new ClavesDeUsuarios(hashes);
    }

    public bool Coincide(string usuario, string? password) =>
        password is not null
        && _hashes.TryGetValue(usuario, out var esperado)
        && CryptographicOperations.FixedTimeEquals(esperado, Hash(password));

    private static byte[] Hash(string texto) => SHA256.HashData(Encoding.UTF8.GetBytes(texto));
}
