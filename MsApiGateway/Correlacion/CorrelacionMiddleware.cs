namespace MsApiGateway.Correlacion;

/// <summary>
/// Primero del pipeline: fija el id de correlación, lo reenvía al servicio (YARP copia las
/// cabeceras de la petición) y lo devuelve en toda respuesta, incluidos los errores propios.
/// </summary>
public sealed class CorrelacionMiddleware
{
    private readonly RequestDelegate _siguiente;
    private readonly ILogger<CorrelacionMiddleware> _logger;

    public CorrelacionMiddleware(RequestDelegate siguiente, ILogger<CorrelacionMiddleware> logger)
    {
        _siguiente = siguiente;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext contexto)
    {
        var id = ContextoDeCorrelacion.ValidoONuevo(contexto.Request.Headers[ContextoDeCorrelacion.Cabecera].FirstOrDefault());
        contexto.Request.Headers[ContextoDeCorrelacion.Cabecera] = id;
        // Se asigna (no se agrega) al iniciar la respuesta: si el servicio ya la devolvió, no se duplica.
        contexto.Response.OnStarting(() =>
        {
            contexto.Response.Headers[ContextoDeCorrelacion.Cabecera] = id;
            return Task.CompletedTask;
        });

        using (_logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = id }))
            await _siguiente(contexto);
    }
}
