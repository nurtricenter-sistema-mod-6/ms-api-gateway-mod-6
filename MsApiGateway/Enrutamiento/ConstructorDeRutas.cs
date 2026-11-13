using MsApiGateway.Configuracion;
using MsApiGateway.Seguridad;
using RouteConfig = Yarp.ReverseProxy.Configuration.RouteConfig;
using RouteMatch = Yarp.ReverseProxy.Configuration.RouteMatch;

namespace MsApiGateway.Enrutamiento;

/// <summary>
/// S20 (D2, D3): convierte matriz-roles.json en rutas YARP. Cada fila es una ruta con sus
/// métodos y la política de su conjunto de roles; cada servicio conserva además una ruta
/// comodín de menor prioridad, solo admin, para lo que la matriz no declara.
/// </summary>
public static class ConstructorDeRutas
{
    public const string PoliticaGeneral = "general";
    private const int OrdenComodin = 1000;

    public static string NombreDePolitica(IEnumerable<string> roles) =>
        "roles:" + string.Join(",", roles.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));

    public static IReadOnlyList<RouteConfig> Construir(IReadOnlyList<ServicioDestino> servicios, IReadOnlyList<FilaMatrizRoles> matriz)
    {
        var rutas = new List<RouteConfig>();

        for (var i = 0; i < matriz.Count; i++)
        {
            var fila = matriz[i];
            var servicio = ServicioDe(fila, servicios);
            Validar(fila);
            rutas.Add(new RouteConfig
            {
                RouteId = $"{servicio.Nombre}-matriz-{i + 1:D3}",
                ClusterId = servicio.ClusterId,
                AuthorizationPolicy = NombreDePolitica(fila.Roles),
                RateLimiterPolicy = PoliticaGeneral,
                Match = new RouteMatch { Path = fila.Ruta, Methods = fila.Metodos.Select(m => m.ToUpperInvariant()).ToArray() },
                Transforms = new[] { new Dictionary<string, string> { ["PathRemovePrefix"] = servicio.Prefijo } },
            });
        }

        rutas.AddRange(servicios.Select(s => new RouteConfig
        {
            RouteId = s.RouteId,
            ClusterId = s.ClusterId,
            AuthorizationPolicy = NombreDePolitica(new[] { Roles.Admin }),
            RateLimiterPolicy = PoliticaGeneral,
            Order = OrdenComodin,
            Match = new RouteMatch { Path = $"{s.Prefijo}/{{**catch-all}}" },
            Transforms = new[] { new Dictionary<string, string> { ["PathRemovePrefix"] = s.Prefijo } },
        }));

        return rutas;
    }

    /// <summary>Conjuntos de roles distintos de la matriz más el de la ruta comodín (admin).</summary>
    public static IEnumerable<string[]> ConjuntosDeRoles(IReadOnlyList<FilaMatrizRoles> matriz) =>
        matriz.Select(f => f.Roles).Append(new[] { Roles.Admin }).DistinctBy(NombreDePolitica);

    private static ServicioDestino ServicioDe(FilaMatrizRoles fila, IReadOnlyList<ServicioDestino> servicios) =>
        servicios.FirstOrDefault(s => fila.Ruta.StartsWith(s.Prefijo + "/", StringComparison.Ordinal))
        ?? throw new InvalidOperationException($"matriz-roles.json: la ruta '{fila.Ruta}' no empieza con el prefijo de ningún servicio.");

    private static void Validar(FilaMatrizRoles fila)
    {
        if (fila.Metodos.Length == 0)
            throw new InvalidOperationException($"matriz-roles.json: la ruta '{fila.Ruta}' no declara métodos.");
        if (fila.Roles.Length == 0)
            throw new InvalidOperationException($"matriz-roles.json: la ruta '{fila.Ruta}' no declara roles.");
        var desconocido = fila.Roles.FirstOrDefault(r => !Roles.Todos.Contains(r));
        if (desconocido is not null)
            throw new InvalidOperationException($"matriz-roles.json: la ruta '{fila.Ruta}' usa el rol desconocido '{desconocido}'.");
    }
}
