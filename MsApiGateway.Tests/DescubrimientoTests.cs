using System.Net;
using Microsoft.Extensions.DependencyInjection;
using MsApiGateway.Tests.Infraestructura;
using Yarp.ReverseProxy.Configuration;

namespace MsApiGateway.Tests;

// R-12: ventana de destinos obsoletos. Un cambio en Consul debe llegar a YARP sin esperar un
// intervalo de sondeo, la configuración no se reconstruye si los destinos no cambian, y una
// instancia que falla en el transporte sale del balanceo sin esperar a Consul.
public sealed class DescubrimientoTests
{
    private const string Ruta = "/contratos/api/contratos";

    private static string[] DireccionesDe(FabricaGateway fabrica, string servicio)
    {
        var configuracion = fabrica.Services.GetRequiredService<InMemoryConfigProvider>().GetConfig();
        var cluster = configuracion.Clusters.Single(c => c.ClusterId == $"{servicio}-cluster");
        return cluster.Destinations?.Values.Select(d => d.Address).ToArray() ?? [];
    }

    private static async Task<bool> EsperarAsync(Func<bool> condicion, TimeSpan limite)
    {
        var fin = DateTime.UtcNow + limite;
        while (DateTime.UtcNow < fin)
        {
            if (condicion())
                return true;
            await Task.Delay(25);
        }
        return condicion();
    }

    [Fact]
    public async Task Un_cambio_en_Consul_llega_a_YARP_sin_esperar_el_intervalo()
    {
        // Arrange
        await using var fabrica = new FabricaGateway().ConAjuste("ServiceDiscovery:IntervaloSegundos", "60");
        fabrica.CreateClient();

        // Act
        fabrica.Descubrimiento.Destinos["ms-contratos"] = "http://contratos-nuevo:8080";

        // Assert
        Assert.True(await EsperarAsync(
            () => DireccionesDe(fabrica, "ms-contratos").Contains("http://contratos-nuevo:8080"),
            TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public async Task Sin_cambios_en_Consul_no_se_reconstruye_la_configuracion_de_YARP()
    {
        // Arrange
        await using var fabrica = new FabricaGateway().ConAjuste("ServiceDiscovery:IntervaloSegundos", "1");
        fabrica.Descubrimiento.Destinos["ms-contratos"] = "http://contratos:8080";
        fabrica.CreateClient();
        var proveedor = fabrica.Services.GetRequiredService<InMemoryConfigProvider>();
        Assert.True(await EsperarAsync(() => DireccionesDe(fabrica, "ms-contratos").Length == 1, TimeSpan.FromSeconds(3)));
        var configuracionInicial = proveedor.GetConfig();

        // Act
        await Task.Delay(TimeSpan.FromSeconds(2.5));

        // Assert
        Assert.Same(configuracionInicial, proveedor.GetConfig());
    }

    [Fact]
    public async Task Con_Consul_caido_se_conservan_los_ultimos_destinos_sanos()
    {
        // Arrange
        await using var fabrica = new FabricaGateway().ConAjuste("ServiceDiscovery:IntervaloSegundos", "1");
        fabrica.Descubrimiento.Destinos["ms-contratos"] = "http://contratos:8080";
        fabrica.CreateClient();
        Assert.True(await EsperarAsync(() => DireccionesDe(fabrica, "ms-contratos").Length == 1, TimeSpan.FromSeconds(3)));

        // Act
        fabrica.Descubrimiento.Caido = true;
        await Task.Delay(TimeSpan.FromSeconds(1.5));

        // Assert: R-1, sin Consul el gateway sigue enrutando a lo último que supo sano.
        Assert.Equal(["http://contratos:8080"], DireccionesDe(fabrica, "ms-contratos"));
    }

    [Fact]
    public async Task Una_instancia_que_falla_en_el_transporte_sale_del_balanceo_sin_esperar_a_Consul()
    {
        // Arrange
        await using var fabrica = new FabricaGateway
        {
            DestinoFalso = new ManejadorFalso(solicitud => solicitud.RequestUri!.Host == "contratos-caido"
                ? throw new HttpRequestException("conexion rechazada")
                : new HttpResponseMessage(HttpStatusCode.OK)),
        };
        fabrica.Descubrimiento.Instancias["ms-contratos"] = ["http://contratos-caido:8080", "http://contratos-sano:8080"];
        var cliente = fabrica.CreateClient();
        var token = Tokens.Para(fabrica, "admin");
        Assert.True(await EsperarAsync(() => DireccionesDe(fabrica, "ms-contratos").Length == 2, TimeSpan.FromSeconds(3)));

        // Act
        var estados = new List<HttpStatusCode>();
        for (var i = 0; i < 30; i++)
            estados.Add((await cliente.SendAsync(fabrica.Solicitud(HttpMethod.Get, Ruta, token))).StatusCode);

        // Assert: tras los primeros fallos, todo el tráfico va a la instancia sana.
        Assert.All(estados.TakeLast(15), estado => Assert.Equal(HttpStatusCode.OK, estado));
    }
}
