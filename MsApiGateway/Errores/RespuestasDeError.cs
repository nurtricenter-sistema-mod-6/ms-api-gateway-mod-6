using System.Text.Json;

namespace MsApiGateway.Errores;

/// <summary>
/// S19 (D2): cuerpo único de error {codigo, mensaje} para todo lo que responde el propio
/// Gateway. Las respuestas que vienen de un servicio se reenvían sin tocar.
/// </summary>
public static class RespuestasDeError
{
    // S27 (D2.1): mensajes del catálogo de REGLAS-MINIMAS.md §2.2, idénticos en los seis servicios.
    public const string MensajeErrorInterno = "Ocurrió un error interno. Intente nuevamente o contacte al administrador.";

    public const string MensajeServicioNoDisponible = "El servicio no está disponible en este momento. Intente nuevamente en unos segundos.";

    private static readonly JsonSerializerOptions Opciones = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static IResult Resultado(int statusCode, string codigo, string mensaje) =>
        Results.Json(new { codigo, mensaje }, Opciones, statusCode: statusCode);

    public static async Task EscribirAsync(HttpResponse response, int statusCode, string codigo, string mensaje)
    {
        response.StatusCode = statusCode;
        response.ContentType = "application/json";
        await response.WriteAsync(JsonSerializer.Serialize(new { codigo, mensaje }, Opciones));
    }

    /// <summary>Código y mensaje de un error del Gateway que salió sin cuerpo (status code pages).</summary>
    public static (string Codigo, string Mensaje) PorStatus(int statusCode) => statusCode switch
    {
        StatusCodes.Status400BadRequest => ("SOLICITUD_INVALIDA", "La solicitud no es válida."),
        StatusCodes.Status401Unauthorized => ("NO_AUTENTICADO", "Se requiere un token válido emitido por el API Gateway."),
        StatusCodes.Status403Forbidden => ("ACCESO_DENEGADO", "No tiene permiso para realizar esta operación."),
        StatusCodes.Status404NotFound => ("RECURSO_NO_ENCONTRADO", "El recurso solicitado no existe."),
        StatusCodes.Status405MethodNotAllowed => ("METODO_NO_PERMITIDO", "El método HTTP no está permitido en este recurso."),
        StatusCodes.Status413PayloadTooLarge => ("SOLICITUD_DEMASIADO_GRANDE", "La solicitud supera el tamaño máximo permitido."),
        StatusCodes.Status415UnsupportedMediaType => ("TIPO_DE_CONTENIDO_NO_SOPORTADO", "El tipo de contenido de la solicitud no está soportado."),
        StatusCodes.Status429TooManyRequests => ("DEMASIADAS_SOLICITUDES", "Se superó el límite de solicitudes. Intente nuevamente en un minuto."),
        StatusCodes.Status502BadGateway or StatusCodes.Status503ServiceUnavailable or StatusCodes.Status504GatewayTimeout
            => ("SERVICIO_NO_DISPONIBLE", MensajeServicioNoDisponible),
        >= 500 => ("ERROR_INTERNO", MensajeErrorInterno),
        _ => ("SOLICITUD_INVALIDA", "La solicitud no es válida."),
    };
}
