namespace MsApiGateway.Errores;

/// <summary>
/// S19: primero del pipeline. Una solicitud mal formada (BadHttpRequestException) es 400; cualquier
/// otra excepción es un bug del Gateway: 500 ERROR_INTERNO con mensaje fijo, sin detalles.
/// </summary>
public sealed class ManejoDeExcepcionesMiddleware
{
    private readonly RequestDelegate _siguiente;
    private readonly ILogger<ManejoDeExcepcionesMiddleware> _logger;

    public ManejoDeExcepcionesMiddleware(RequestDelegate siguiente, ILogger<ManejoDeExcepcionesMiddleware> logger)
    {
        _siguiente = siguiente;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _siguiente(context);
        }
        catch (BadHttpRequestException ex) when (!context.Response.HasStarted)
        {
            var (codigo, mensaje) = RespuestasDeError.PorStatus(ex.StatusCode);
            await RespuestasDeError.EscribirAsync(context.Response, ex.StatusCode, codigo, mensaje);
        }
        catch (Exception ex) when (!context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
        {
            _logger.LogError(ex, "Error no controlado en {Metodo} {Ruta}.", context.Request.Method, context.Request.Path);
            context.Response.Clear();
            await RespuestasDeError.EscribirAsync(
                context.Response, StatusCodes.Status500InternalServerError, "ERROR_INTERNO", RespuestasDeError.MensajeErrorInterno);
        }
    }
}
