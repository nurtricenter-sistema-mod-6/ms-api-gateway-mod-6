using System.Text.Json;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace MsApiGateway.Salud;

// S8 (H2, INC-7): cuerpo JSON de /health con el formato unico de los servicios: 200 o 503,
// DISPONIBLE / NO_DISPONIBLE, sin descripciones ni excepciones. Unhealthy responde 503 (por
// defecto de MapHealthChecks) y Consul deja de considerar sano al Gateway.
public static class RespuestaSalud
{
    private static readonly JsonSerializerOptions Opciones = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static Task EscribirAsync(HttpContext context, HealthReport reporte)
    {
        context.Response.ContentType = "application/json";
        var cuerpo = new
        {
            estado = Estado(reporte.Status),
            componentes = reporte.Entries.Select(e => new { nombre = e.Key, estado = Estado(e.Value.Status) }),
        };
        return context.Response.WriteAsync(JsonSerializer.Serialize(cuerpo, Opciones));
    }

    private static string Estado(HealthStatus estado) =>
        estado == HealthStatus.Healthy ? "DISPONIBLE" : "NO_DISPONIBLE";
}
