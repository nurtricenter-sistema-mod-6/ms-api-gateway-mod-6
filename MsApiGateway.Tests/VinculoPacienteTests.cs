using System.Net;
using System.Net.Http.Json;
using System.Text;
using MsApiGateway.Tests.Infraestructura;

namespace MsApiGateway.Tests;

// S4: el usuario paciente lleva el claim paciente_id solo cuando está vinculado; el admin
// lo vincula en memoria con PUT /auth/usuarios/{usuario}/paciente o por configuración.
public sealed class VinculoPacienteTests
{
    private const string PacienteId = "8b6f1c2e-0d4a-4f6e-9a51-2c7d3e4f5a6b";

    private static StringContent Json(string texto) => new(texto, Encoding.UTF8, "application/json");

    private static string CuerpoVinculo(string pacienteId) => "{\"pacienteId\":\"" + pacienteId + "\"}";

    private static async Task<IReadOnlyDictionary<string, string>> ClaimsDelLoginAsync(HttpClient cliente, string usuario, string password)
    {
        var respuesta = await cliente.PostAsync("/auth/login", Json("{\"usuario\":\"" + usuario + "\",\"password\":\"" + password + "\"}"));
        respuesta.EnsureSuccessStatusCode();
        var cuerpo = await respuesta.Content.ReadFromJsonAsync<RespuestaLogin>();
        return Tokens.Claims(cuerpo!.AccessToken);
    }

    private static Task<HttpResponseMessage> VincularAsync(FabricaGateway fabrica, string usuario, string cuerpo, string rol = "admin")
    {
        var solicitud = fabrica.Solicitud(HttpMethod.Put, $"/auth/usuarios/{usuario}/paciente", Tokens.Para(fabrica, rol));
        solicitud.Content = Json(cuerpo);
        return fabrica.CreateClient().SendAsync(solicitud);
    }

    [Fact]
    public async Task Sin_vinculo_el_token_del_paciente_no_lleva_paciente_id()
    {
        // Arrange
        await using var fabrica = new FabricaGateway();

        // Act
        var claims = await ClaimsDelLoginAsync(fabrica.CreateClient(), "paciente", SecretosDePrueba.Claves["paciente"]);

        // Assert
        Assert.Equal("paciente", claims["rol"]);
        Assert.False(claims.ContainsKey("paciente_id"));
    }

    [Fact]
    public async Task El_admin_vincula_al_paciente_y_el_login_emite_paciente_id()
    {
        // Arrange
        await using var fabrica = new FabricaGateway();

        // Act
        var vinculo = await VincularAsync(fabrica, "paciente", CuerpoVinculo(PacienteId));
        var claims = await ClaimsDelLoginAsync(fabrica.CreateClient(), "paciente", SecretosDePrueba.Claves["paciente"]);

        // Assert
        Assert.Equal(HttpStatusCode.OK, vinculo.StatusCode);
        Assert.Equal(PacienteId, claims["paciente_id"]);
    }

    [Fact]
    public async Task Vincular_responde_200_con_el_usuario_vinculado_en_camelCase()
    {
        // Arrange
        await using var fabrica = new FabricaGateway();

        // Act
        var respuesta = await VincularAsync(fabrica, "paciente", CuerpoVinculo(PacienteId));

        // Assert
        Assert.Equal(HttpStatusCode.OK, respuesta.StatusCode);
        Assert.Equal(
            "{\"usuario\":\"paciente\",\"rol\":\"paciente\",\"pacienteId\":\"" + PacienteId + "\"}",
            await respuesta.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task El_vinculo_se_puede_fijar_por_configuracion()
    {
        // Arrange
        await using var fabrica = new FabricaGateway().ConAjuste("Seguridad:Usuarios:paciente:PacienteId", PacienteId);

        // Act
        var claims = await ClaimsDelLoginAsync(fabrica.CreateClient(), "paciente", SecretosDePrueba.Claves["paciente"]);

        // Assert
        Assert.Equal(PacienteId, claims["paciente_id"]);
    }

    [Fact]
    public async Task El_personal_no_lleva_paciente_id()
    {
        // Arrange
        await using var fabrica = new FabricaGateway().ConAjuste("Seguridad:Usuarios:paciente:PacienteId", PacienteId);

        // Act
        var claims = await ClaimsDelLoginAsync(fabrica.CreateClient(), "nutricionista", SecretosDePrueba.Claves["nutricionista"]);

        // Assert
        Assert.False(claims.ContainsKey("paciente_id"));
    }

    [Fact]
    public async Task Vincular_un_usuario_inexistente_responde_400_USUARIO_NO_ENCONTRADO()
    {
        // Arrange
        await using var fabrica = new FabricaGateway();

        // Act
        var respuesta = await VincularAsync(fabrica, "fantasma", CuerpoVinculo(PacienteId));

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, respuesta.StatusCode);
        Assert.Equal("USUARIO_NO_ENCONTRADO", (await CuerpoDeError.LeerAsync(respuesta))?.Codigo);
    }

    [Theory]
    [InlineData("{\"pacienteId\":\"no-es-guid\"}")]
    [InlineData("{\"pacienteId\":\"00000000-0000-0000-0000-000000000000\"}")]
    [InlineData("{\"pacienteId\":\"\"}")]
    [InlineData("{}")]
    public async Task Vincular_con_un_id_mal_formado_o_vacio_responde_400_ID_INVALIDO(string cuerpo)
    {
        // Arrange
        await using var fabrica = new FabricaGateway();

        // Act
        var respuesta = await VincularAsync(fabrica, "paciente", cuerpo);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, respuesta.StatusCode);
        var error = await CuerpoDeError.LeerAsync(respuesta);
        Assert.Equal("ID_INVALIDO", error?.Codigo);
        Assert.Equal("El identificador 'pacienteId' no tiene un formato válido.", error?.Mensaje);
    }

    [Fact]
    public async Task Vincular_con_un_cuerpo_ilegible_responde_400_SOLICITUD_INVALIDA()
    {
        // Arrange
        await using var fabrica = new FabricaGateway();

        // Act
        var respuesta = await VincularAsync(fabrica, "paciente", "{\"pacienteId\":");

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, respuesta.StatusCode);
        Assert.Equal("SOLICITUD_INVALIDA", (await CuerpoDeError.LeerAsync(respuesta))?.Codigo);
    }

    [Fact]
    public async Task Vincular_un_usuario_que_no_es_paciente_responde_409()
    {
        // Arrange
        await using var fabrica = new FabricaGateway();

        // Act
        var respuesta = await VincularAsync(fabrica, "cocina", CuerpoVinculo(PacienteId));

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, respuesta.StatusCode);
        Assert.Equal("USUARIO_NO_ES_PACIENTE", (await CuerpoDeError.LeerAsync(respuesta))?.Codigo);
    }

    [Fact]
    public async Task Solo_el_admin_puede_vincular()
    {
        // Arrange
        await using var fabrica = new FabricaGateway();

        // Act
        var respuesta = await VincularAsync(fabrica, "paciente", CuerpoVinculo(PacienteId), rol: "nutricionista");

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, respuesta.StatusCode);
    }

    [Fact]
    public async Task Vincular_sin_token_responde_401()
    {
        // Arrange
        await using var fabrica = new FabricaGateway();
        var solicitud = new HttpRequestMessage(HttpMethod.Put, "/auth/usuarios/paciente/paciente")
        {
            Content = Json(CuerpoVinculo(PacienteId)),
        };

        // Act
        var respuesta = await fabrica.CreateClient().SendAsync(solicitud);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, respuesta.StatusCode);
    }

    private sealed record RespuestaLogin(string AccessToken);
}
