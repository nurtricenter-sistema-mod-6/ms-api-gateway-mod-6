using System.Net;
using MsApiGateway.Correlacion;
using MsApiGateway.Tests.Infraestructura;

namespace MsApiGateway.Tests;

// H3 (R-13): el gateway acepta o genera X-Correlation-Id, lo reenvía al servicio y lo devuelve.
public sealed class CorrelacionTests
{
    private const string Cabecera = "X-Correlation-Id";

    private static string? Valor(HttpResponseMessage respuesta) =>
        respuesta.Headers.TryGetValues(Cabecera, out var valores) ? valores.Single() : null;

    [Fact]
    public async Task Un_id_valido_vuelve_en_la_respuesta()
    {
        // Arrange
        await using var fabrica = new FabricaGateway();
        var solicitud = new HttpRequestMessage(HttpMethod.Get, "/");
        solicitud.Headers.Add(Cabecera, "contratacion-42");

        // Act
        var respuesta = await fabrica.CreateClient().SendAsync(solicitud);

        // Assert
        Assert.Equal("contratacion-42", Valor(respuesta));
    }

    [Fact]
    public async Task Sin_id_se_genera_uno_valido()
    {
        // Arrange
        await using var fabrica = new FabricaGateway();

        // Act
        var respuesta = await fabrica.CreateClient().GetAsync("/");

        // Assert
        Assert.True(ContextoDeCorrelacion.EsValido(Valor(respuesta)));
    }

    [Theory]
    [InlineData("con espacios")]
    [InlineData("inyeccion\u0000nula")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")] // 65
    public async Task Un_id_invalido_se_reemplaza(string invalido)
    {
        // Arrange
        await using var fabrica = new FabricaGateway();
        var solicitud = new HttpRequestMessage(HttpMethod.Get, "/");
        solicitud.Headers.TryAddWithoutValidation(Cabecera, invalido);

        // Act
        var respuesta = await fabrica.CreateClient().SendAsync(solicitud);

        // Assert
        var valor = Valor(respuesta);
        Assert.NotEqual(invalido, valor);
        Assert.True(ContextoDeCorrelacion.EsValido(valor));
    }

    [Fact]
    public async Task Una_respuesta_401_tambien_lo_trae()
    {
        // Arrange
        await using var fabrica = new FabricaGateway();
        var solicitud = new HttpRequestMessage(HttpMethod.Get, "/contratos/api/contratos");
        solicitud.Headers.Add(Cabecera, "sin-token-1");

        // Act
        var respuesta = await fabrica.CreateClient().SendAsync(solicitud);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, respuesta.StatusCode);
        Assert.Equal("sin-token-1", Valor(respuesta));
    }

    [Fact]
    public async Task El_servicio_recibe_el_mismo_id_que_devuelve_el_gateway()
    {
        // Arrange
        string? recibido = null;
        await using var fabrica = new FabricaGateway
        {
            DestinoFalso = new ManejadorFalso(peticion =>
            {
                recibido = peticion.Headers.TryGetValues(Cabecera, out var v) ? v.Single() : null;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
            }),
        };
        fabrica.Descubrimiento.Destinos["ms-contratos"] = "http://contratos-falso:8080";
        var solicitud = fabrica.Solicitud(HttpMethod.Get, "/contratos/api/contratos", Tokens.Para(fabrica, "admin"));

        // Act
        var respuesta = await fabrica.CreateClient().SendAsync(solicitud);

        // Assert
        Assert.True(ContextoDeCorrelacion.EsValido(recibido));
        Assert.Equal(recibido, Valor(respuesta));
    }

    [Fact]
    public async Task Si_el_servicio_devuelve_la_cabecera_no_queda_duplicada()
    {
        // Arrange
        await using var fabrica = new FabricaGateway
        {
            DestinoFalso = new ManejadorFalso(peticion =>
            {
                var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
                r.Headers.Add(Cabecera, peticion.Headers.GetValues(Cabecera).Single());
                return r;
            }),
        };
        fabrica.Descubrimiento.Destinos["ms-contratos"] = "http://contratos-falso:8080";
        var solicitud = fabrica.Solicitud(HttpMethod.Get, "/contratos/api/contratos", Tokens.Para(fabrica, "admin"));
        solicitud.Headers.Add(Cabecera, "unico-1");

        // Act
        var respuesta = await fabrica.CreateClient().SendAsync(solicitud);

        // Assert
        Assert.Equal("unico-1", Valor(respuesta));
    }
}
