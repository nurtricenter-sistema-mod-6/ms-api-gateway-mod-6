using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using MsApiGateway.Tests.Infraestructura;

namespace MsApiGateway.Tests;

// S8 (H2, D10): /health del Gateway comprueba Consul y RabbitMQ; si uno falla responde 503
// para que Consul deje de considerarlo sano.
public sealed class SaludTests
{
    private static async Task<JsonElement> CuerpoAsync(HttpResponseMessage respuesta) =>
        JsonDocument.Parse(await respuesta.Content.ReadAsStringAsync()).RootElement;

    [Fact]
    public async Task Con_Consul_y_broker_sanos_responde_200()
    {
        // Arrange
        await using var fabrica = new FabricaGateway();

        // Act
        var respuesta = await fabrica.CreateClient().GetAsync("/health");

        // Assert
        Assert.Equal(HttpStatusCode.OK, respuesta.StatusCode);
        var cuerpo = await CuerpoAsync(respuesta);
        Assert.Equal("Healthy", cuerpo.GetProperty("estado").GetString());
        Assert.Equal(2, cuerpo.GetProperty("componentes").GetArrayLength());
    }

    [Fact]
    public async Task Con_Consul_caido_responde_503()
    {
        // Arrange
        await using var fabrica = new FabricaGateway { EstadoConsul = HealthStatus.Unhealthy };

        // Act
        var respuesta = await fabrica.CreateClient().GetAsync("/health");

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, respuesta.StatusCode);
        Assert.Equal("Unhealthy", (await CuerpoAsync(respuesta)).GetProperty("estado").GetString());
    }

    [Fact]
    public async Task Con_el_broker_caido_responde_503()
    {
        // Arrange
        await using var fabrica = new FabricaGateway { EstadoBroker = HealthStatus.Unhealthy };

        // Act
        var respuesta = await fabrica.CreateClient().GetAsync("/health");

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, respuesta.StatusCode);
    }

    [Fact]
    public async Task Las_comprobaciones_reales_fallan_sin_Consul_ni_broker()
    {
        // Arrange: direcciones donde no escucha nadie.
        await using var fabrica = new FabricaGateway { ComprobacionesDeSaludReales = true }
            .ConAjuste("ServiceDiscovery:ConsulAddress", "http://127.0.0.1:1")
            .ConAjuste("RabbitMq:HostName", "127.0.0.1")
            .ConAjuste("RabbitMq:Port", "1");

        // Act
        var respuesta = await fabrica.CreateClient().GetAsync("/health");

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, respuesta.StatusCode);
        var componentes = (await CuerpoAsync(respuesta)).GetProperty("componentes").EnumerateArray()
            .ToDictionary(c => c.GetProperty("nombre").GetString()!, c => c.GetProperty("estado").GetString());
        Assert.Equal("Unhealthy", componentes["consul"]);
        Assert.Equal("Unhealthy", componentes["rabbitmq"]);
    }
}
