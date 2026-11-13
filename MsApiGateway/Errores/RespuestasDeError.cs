using System.Text.Json;

namespace MsApiGateway.Errores;

/// <summary>
/// S19 (D2): cuerpo único de error {codigo, mensaje} para todo lo que responde el propio
/// Gateway. Las respuestas que vienen de un servicio se reenvían sin tocar.
/// </summary>
public static class RespuestasDeError
{
    public const string MensajeErrorInterno = "Ocurrió un error interno. Intente nuevamente más tarde.";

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
        StatusCodes.Status401Unauthorized => ("NO_AUTENTICADO", "Se requiere un token válido emitido por POST /auth/login."),
        StatusCodes.Status403Forbidden => ("ACCESO_DENEGADO", "El rol del usuario no permite esta operación."),
        StatusCodes.Status404NotFound => ("RECURSO_NO_ENCONTRADO", "El recurso solicitado no existe."),
        StatusCodes.Status405MethodNotAllowed => ("METODO_NO_PERMITIDO", "El método HTTP no está permitido en este recurso."),
        StatusCodes.Status415UnsupportedMediaType => ("SOLICITUD_INVALIDA", "El tipo de contenido de la solicitud no es válido."),
        StatusCodes.Status429TooManyRequests => ("DEMASIADAS_SOLICITUDES", "Se superó el límite de solicitudes. Intente más tarde."),
        StatusCodes.Status502BadGateway or StatusCodes.Status503ServiceUnavailable or StatusCodes.Status504GatewayTimeout
            => ("SERVICIO_NO_DISPONIBLE", "El servicio no está disponible en este momento. Intente más tarde."),
        >= 500 => ("ERROR_INTERNO", MensajeErrorInterno),
        _ => ("SOLICITUD_INVALIDA", "La solicitud no es válida."),
    };
}
