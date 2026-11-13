using System.Text.Json;

namespace MsApiGateway.Tests.Infraestructura;

public sealed record CuerpoDeError(string? Codigo, string? Mensaje)
{
    private static readonly JsonSerializerOptions Opciones = new() { PropertyNameCaseInsensitive = true };

    public static async Task<CuerpoDeError?> LeerAsync(HttpResponseMessage respuesta)
    {
        var texto = await respuesta.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(texto))
            return null;
        try
        {
            return JsonSerializer.Deserialize<CuerpoDeError>(texto, Opciones);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
