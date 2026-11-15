using System.Net;
using System.Text;
using MsApiGateway.Errores;
using MsApiGateway.Tests.Infraestructura;

namespace MsApiGateway.Tests;

// S27 (D2.1): los errores genéricos del Gateway usan exactamente el código y el mensaje del
// catálogo de REGLAS-MINIMAS.md §2.2, idénticos a los de los seis servicios.
public sealed class CatalogoDeErroresTests : IClassFixture<FabricaGateway>
{
    private readonly HttpClient _cliente;

    public CatalogoDeErroresTests(FabricaGateway fabrica) => _cliente = fabrica.CreateClient();

    [Theory]
    [InlineData(400, "SOLICITUD_INVALIDA", "La solicitud no es válida.")]
    [InlineData(401, "NO_AUTENTICADO", "Se requiere un token válido emitido por el API Gateway.")]
    [InlineData(403, "ACCESO_DENEGADO", "No tiene permiso para realizar esta operación.")]
    [InlineData(404, "RECURSO_NO_ENCONTRADO", "El recurso solicitado no existe.")]
    [InlineData(405, "METODO_NO_PERMITIDO", "El método HTTP no está permitido en este recurso.")]
    [InlineData(413, "SOLICITUD_DEMASIADO_GRANDE", "La solicitud supera el tamaño máximo permitido.")]
    [InlineData(415, "TIPO_DE_CONTENIDO_NO_SOPORTADO", "El tipo de contenido de la solicitud no está soportado.")]
    [InlineData(429, "DEMASIADAS_SOLICITUDES", "Se superó el límite de solicitudes. Intente nuevamente en un minuto.")]
    [InlineData(500, "ERROR_INTERNO", "Ocurrió un error interno. Intente nuevamente o contacte al administrador.")]
    [InlineData(502, "SERVICIO_NO_DISPONIBLE", "El servicio no está disponible en este momento. Intente nuevamente en unos segundos.")]
    [InlineData(503, "SERVICIO_NO_DISPONIBLE", "El servicio no está disponible en este momento. Intente nuevamente en unos segundos.")]
    [InlineData(504, "SERVICIO_NO_DISPONIBLE", "El servicio no está disponible en este momento. Intente nuevamente en unos segundos.")]
    public void Cada_status_generico_usa_el_codigo_y_el_mensaje_del_catalogo(int status, string codigo, string mensaje)
    {
        // Act
        var (codigoObtenido, mensajeObtenido) = RespuestasDeError.PorStatus(status);

        // Assert
        Assert.Equal(codigo, codigoObtenido);
        Assert.Equal(mensaje, mensajeObtenido);
    }

    [Fact]
    public async Task Login_con_content_type_no_soportado_responde_415_TIPO_DE_CONTENIDO_NO_SOPORTADO()
    {
        // Act
        var respuesta = await _cliente.PostAsync("/auth/login", new StringContent("usuario=admin", Encoding.UTF8, "text/plain"));

        // Assert
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, respuesta.StatusCode);
        Assert.Equal("TIPO_DE_CONTENIDO_NO_SOPORTADO", (await CuerpoDeError.LeerAsync(respuesta))?.Codigo);
    }
}
