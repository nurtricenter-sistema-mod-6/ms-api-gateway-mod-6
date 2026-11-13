using System.Text.Json;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace MsApiGateway.Salud;

// S8 (H2): cuerpo JSON de /health, mismo formato que los servicios .NET. Unhealthy responde
// 503 (por defecto de MapHealthChecks) y Consul deja de considerar sano al Gateway.
public static class RespuestaSalud
{
    private static readonly JsonSerializerOptions Opciones = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static Task EscribirAsync(HttpContext context, HealthReport reporte)
    {
        context.Response.ContentType = "application/json";
        var cuerpo = new
        {
            estado = reporte.Status.ToString(),
            componentes = reporte.Entries.Select(e => new
            {
                nombre = e.Key,
                estado = e.Value.Status.ToString(),
                descripcion = e.Value.Description,
            }),
        };
        return context.Response.WriteAsync(JsonSerializer.Serialize(cuerpo, Opciones));
    }
}
