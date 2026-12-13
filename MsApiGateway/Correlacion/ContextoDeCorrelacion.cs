using System.Text.RegularExpressions;

namespace MsApiGateway.Correlacion;

/// <summary>
/// H3: id de correlación de la petición. Se acepta el que manda el cliente si cumple el
/// formato (evita inyección en logs y cabeceras); si no, se genera uno.
/// </summary>
public static partial class ContextoDeCorrelacion
{
    public const string Cabecera = "X-Correlation-Id";

    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,64}\z")] // \z: `$` aceptaría un \n final
    private static partial Regex Formato();

    public static bool EsValido(string? valor) => valor is not null && Formato().IsMatch(valor);

    public static string Nuevo() => Guid.NewGuid().ToString("N");

    public static string ValidoONuevo(string? valor) => EsValido(valor) ? valor! : Nuevo();
}
