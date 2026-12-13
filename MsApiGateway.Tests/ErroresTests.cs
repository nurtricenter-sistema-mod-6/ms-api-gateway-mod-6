using System.Net;
using System.Text;
using MsApiGateway.Seguridad;
using MsApiGateway.Tests.Infraestructura;

namespace MsApiGateway.Tests;

// D2: todo lo que responde el propio Gateway lleva {codigo, mensaje}; lo que responde un
// servicio pasa sin tocar.
public sealed class ErroresTests : IClassFixture<FabricaGateway>
{
    private readonly FabricaGateway _fabrica;
    private readonly HttpClient _cliente;

    public ErroresTests(FabricaGateway fabrica)
    {
        _fabrica = fabrica;
        _cliente = fabrica.CreateClient();
    }

    private static StringContent Json(string texto) => new(texto, Encoding.UTF8, "application/json");

    [Fact]
    public async Task Sin_token_responde_401_NO_AUTENTICADO()
    {
        // Act
        var respuesta = await _cliente.GetAsync("/contratos/api/contratos");

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, respuesta.StatusCode);
        Assert.Equal("NO_AUTENTICADO", (await CuerpoDeError.LeerAsync(respuesta))?.Codigo);
    }

    [Fact]
    public async Task Rol_insuficiente_responde_403_ACCESO_DENEGADO()
    {
        // Arrange
        var solicitud = _fabrica.Solicitud(HttpMethod.Get, "/contratos/api/contratos", Tokens.Para(_fabrica, "cocina"));

        // Act
        var respuesta = await _cliente.SendAsync(solicitud);

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, respuesta.StatusCode);
        Assert.Equal("ACCESO_DENEGADO", (await CuerpoDeError.LeerAsync(respuesta))?.Codigo);
    }

    [Fact]
    public async Task Ruta_inexistente_responde_404_RECURSO_NO_ENCONTRADO()
    {
        // Arrange: con token válido (sin token la FallbackPolicy responde antes 401, S8)
        var solicitud = _fabrica.Solicitud(HttpMethod.Get, "/no-existe", Tokens.Para(_fabrica, Roles.Admin));

        // Act
        var respuesta = await _cliente.SendAsync(solicitud);

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, respuesta.StatusCode);
        Assert.Equal("RECURSO_NO_ENCONTRADO", (await CuerpoDeError.LeerAsync(respuesta))?.Codigo);
    }

    [Fact]
    public async Task Path_inexistente_bajo_un_prefijo_responde_403_ACCESO_DENEGADO_a_un_no_admin()
    {
        // Arrange: la ruta comodín del prefijo es solo admin, así que quien no es admin nunca llega al 404
        var solicitud = _fabrica.Solicitud(HttpMethod.Get, "/catering/no/existe", Tokens.Para(_fabrica, "paciente"));

        // Act
        var respuesta = await _cliente.SendAsync(solicitud);

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, respuesta.StatusCode);
        Assert.Equal("ACCESO_DENEGADO", (await CuerpoDeError.LeerAsync(respuesta))?.Codigo);
    }

    [Fact]
    public async Task Login_con_credenciales_invalidas_responde_401_CREDENCIALES_INVALIDAS()
    {
        // Act
        var respuesta = await _cliente.PostAsync("/auth/login", Json("{\"usuario\":\"admin\",\"password\":\"mala\"}"));

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, respuesta.StatusCode);
        Assert.Equal("CREDENCIALES_INVALIDAS", (await CuerpoDeError.LeerAsync(respuesta))?.Codigo);
    }

    [Theory]
    [InlineData("{\"usuario\": ")]
    [InlineData("no es json")]
    [InlineData("{\"usuario\": 5, \"password\": []}")]
    public async Task Login_con_json_malformado_responde_400_SOLICITUD_INVALIDA(string cuerpo)
    {
        // Act
        var respuesta = await _cliente.PostAsync("/auth/login", Json(cuerpo));

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, respuesta.StatusCode);
        Assert.Equal("SOLICITUD_INVALIDA", (await CuerpoDeError.LeerAsync(respuesta))?.Codigo);
    }

    [Fact]
    public async Task Servicio_sin_instancias_responde_503_SERVICIO_NO_DISPONIBLE()
    {
        // Arrange
        var solicitud = _fabrica.Solicitud(HttpMethod.Get, "/contratos/api/contratos", Tokens.Para(_fabrica, "admin"));

        // Act
        var respuesta = await _cliente.SendAsync(solicitud);

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, respuesta.StatusCode);
        Assert.Equal("SERVICIO_NO_DISPONIBLE", (await CuerpoDeError.LeerAsync(respuesta))?.Codigo);
    }

    [Fact]
    public async Task Servicio_que_no_responde_da_502_SERVICIO_NO_DISPONIBLE()
    {
        // Arrange
        await using var fabrica = new FabricaGateway
        {
            DestinoFalso = new ManejadorFalso(_ => throw new HttpRequestException("conexion rechazada")),
        };
        fabrica.Descubrimiento.Destinos["ms-contratos"] = "http://contratos-falso:8080";
        var solicitud = fabrica.Solicitud(HttpMethod.Get, "/contratos/api/contratos", Tokens.Para(fabrica, "admin"));

        // Act
        var respuesta = await fabrica.CreateClient().SendAsync(solicitud);

        // Assert
        Assert.Equal(HttpStatusCode.BadGateway, respuesta.StatusCode);
        Assert.Equal("SERVICIO_NO_DISPONIBLE", (await CuerpoDeError.LeerAsync(respuesta))?.Codigo);
    }

    [Fact]
    public async Task El_error_de_un_servicio_pasa_sin_tocar()
    {
        // Arrange
        const string cuerpoDelServicio = "{\"codigo\":\"CONTRATO_ANULADO\",\"mensaje\":\"El contrato fue anulado.\"}";
        await using var fabrica = new FabricaGateway
        {
            DestinoFalso = new ManejadorFalso(_ => new HttpResponseMessage(HttpStatusCode.Conflict)
            {
                Content = new StringContent(cuerpoDelServicio, Encoding.UTF8, "application/json"),
            }),
        };
        fabrica.Descubrimiento.Destinos["ms-contratos"] = "http://contratos-falso:8080";
        var solicitud = fabrica.Solicitud(HttpMethod.Post, "/contratos/api/contratos/abc/pago", Tokens.Para(fabrica, "admin"));

        // Act
        var respuesta = await fabrica.CreateClient().SendAsync(solicitud);

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, respuesta.StatusCode);
        Assert.Equal(cuerpoDelServicio, await respuesta.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Una_respuesta_sin_cuerpo_de_un_servicio_tampoco_se_reescribe()
    {
        // Arrange
        await using var fabrica = new FabricaGateway
        {
            DestinoFalso = new ManejadorFalso(_ => new HttpResponseMessage(HttpStatusCode.NotFound)),
        };
        fabrica.Descubrimiento.Destinos["ms-contratos"] = "http://contratos-falso:8080";
        var solicitud = fabrica.Solicitud(HttpMethod.Get, "/contratos/api/contratos/abc", Tokens.Para(fabrica, "admin"));

        // Act
        var respuesta = await fabrica.CreateClient().SendAsync(solicitud);

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, respuesta.StatusCode);
        Assert.Equal(string.Empty, await respuesta.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Superar_el_limite_de_login_responde_429_DEMASIADAS_SOLICITUDES()
    {
        // Arrange
        await using var fabrica = new FabricaGateway().ConAjuste("LimitesDeTasa:Login:Permitidas", "1");
        var cliente = fabrica.CreateClient();
        await cliente.PostAsync("/auth/login", Json("{\"usuario\":\"admin\",\"password\":\"" + SecretosDePrueba.Claves["admin"] + "\"}"));

        // Act
        var respuesta = await cliente.PostAsync("/auth/login", Json("{\"usuario\":\"admin\",\"password\":\"" + SecretosDePrueba.Claves["admin"] + "\"}"));

        // Assert
        Assert.Equal(HttpStatusCode.TooManyRequests, respuesta.StatusCode);
        Assert.Equal("DEMASIADAS_SOLICITUDES", (await CuerpoDeError.LeerAsync(respuesta))?.Codigo);
    }

    // R-11: el límite general frena también una ráfaga sin token (antes respondía 401 siempre).
    [Fact]
    public async Task Superar_el_limite_general_sin_token_responde_429_DEMASIADAS_SOLICITUDES()
    {
        // Arrange
        await using var fabrica = new FabricaGateway().ConAjuste("LimitesDeTasa:General:Permitidas", "1");
        var cliente = fabrica.CreateClient();
        await cliente.GetAsync("/contratos/api/contratos");

        // Act
        var respuesta = await cliente.GetAsync("/contratos/api/contratos");

        // Assert
        Assert.Equal(HttpStatusCode.TooManyRequests, respuesta.StatusCode);
        Assert.Equal("DEMASIADAS_SOLICITUDES", (await CuerpoDeError.LeerAsync(respuesta))?.Codigo);
    }

    [Fact]
    public async Task Un_fallo_interno_responde_500_ERROR_INTERNO_con_mensaje_fijo()
    {
        // Arrange
        await using var fabrica = new FabricaGateway { Usuarios = new UsuariosQueFallan() };

        // Act
        var respuesta = await fabrica.CreateClient().PostAsync("/auth/login", Json("{\"usuario\":\"admin\",\"password\":\"" + SecretosDePrueba.Claves["admin"] + "\"}"));

        // Assert
        Assert.Equal(HttpStatusCode.InternalServerError, respuesta.StatusCode);
        var cuerpo = await CuerpoDeError.LeerAsync(respuesta);
        Assert.Equal("ERROR_INTERNO", cuerpo?.Codigo);
        Assert.DoesNotContain("detalle secreto", cuerpo?.Mensaje ?? "detalle secreto");
    }

    private sealed class UsuariosQueFallan : IRepositorioDeUsuarios
    {
        public UsuariosDemo.UsuarioDemo? Validar(string? usuario, string? password) => throw new InvalidOperationException("detalle secreto");
        public Guid? PacienteVinculado(string usuario) => throw new InvalidOperationException("detalle secreto");
        public ResultadoVinculo VincularPaciente(string usuario, Guid pacienteId) => throw new InvalidOperationException("detalle secreto");
        public Guid? RepartidorVinculado(string usuario) => throw new InvalidOperationException("detalle secreto");
        public ResultadoVinculo VincularRepartidor(string usuario, Guid repartidorId) => throw new InvalidOperationException("detalle secreto");
    }
}
