using System.Net;
using System.Net.Http.Json;
using System.Text;
using MsApiGateway.Tests.Infraestructura;

namespace MsApiGateway.Tests;

// S4 (repartidor): the repartidor user carries the repartidor_id claim only once the admin links
// it to its repartidor of BC6 with PUT /auth/usuarios/{usuario}/repartidor (in memory).
public sealed class VinculoRepartidorTests
{
    private const string RepartidorId = "3c1d2e4f-5a6b-4c7d-8e9f-0a1b2c3d4e5f";

    private static StringContent Json(string texto) => new(texto, Encoding.UTF8, "application/json");

    private static string CuerpoVinculo(string repartidorId) => "{\"repartidorId\":\"" + repartidorId + "\"}";

    private static async Task<IReadOnlyDictionary<string, string>> ClaimsDelLoginAsync(HttpClient cliente, string usuario, string password)
    {
        var respuesta = await cliente.PostAsync("/auth/login", Json("{\"usuario\":\"" + usuario + "\",\"password\":\"" + password + "\"}"));
        respuesta.EnsureSuccessStatusCode();
        var cuerpo = await respuesta.Content.ReadFromJsonAsync<RespuestaLogin>();
        return Tokens.Claims(cuerpo!.AccessToken);
    }

    private static Task<HttpResponseMessage> VincularAsync(FabricaGateway fabrica, string usuario, string cuerpo, string rol = "admin")
    {
        var solicitud = fabrica.Solicitud(HttpMethod.Put, $"/auth/usuarios/{usuario}/repartidor", Tokens.Para(fabrica, rol));
        solicitud.Content = Json(cuerpo);
        return fabrica.CreateClient().SendAsync(solicitud);
    }

    [Fact]
    public async Task Sin_vinculo_el_token_del_repartidor_no_lleva_repartidor_id()
    {
        // Arrange
        await using var fabrica = new FabricaGateway();

        // Act
        var claims = await ClaimsDelLoginAsync(fabrica.CreateClient(), "repartidor", SecretosDePrueba.Claves["repartidor"]);

        // Assert
        Assert.Equal("repartidor", claims["rol"]);
        Assert.False(claims.ContainsKey("repartidor_id"));
    }

    [Fact]
    public async Task El_admin_vincula_al_repartidor_y_el_login_emite_repartidor_id()
    {
        // Arrange
        await using var fabrica = new FabricaGateway();

        // Act
        var vinculo = await VincularAsync(fabrica, "repartidor", CuerpoVinculo(RepartidorId));
        var claims = await ClaimsDelLoginAsync(fabrica.CreateClient(), "repartidor", SecretosDePrueba.Claves["repartidor"]);

        // Assert
        Assert.Equal(HttpStatusCode.OK, vinculo.StatusCode);
        Assert.Equal(RepartidorId, claims["repartidor_id"]);
        Assert.False(claims.ContainsKey("paciente_id"));
    }

    [Fact]
    public async Task Vincular_responde_200_con_el_usuario_vinculado_en_camelCase()
    {
        // Arrange
        await using var fabrica = new FabricaGateway();

        // Act
        var respuesta = await VincularAsync(fabrica, "repartidor", CuerpoVinculo(RepartidorId));

        // Assert
        Assert.Equal(HttpStatusCode.OK, respuesta.StatusCode);
        Assert.Equal(
            "{\"usuario\":\"repartidor\",\"rol\":\"repartidor\",\"repartidorId\":\"" + RepartidorId + "\"}",
            await respuesta.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Vincular_un_usuario_que_no_es_repartidor_responde_409_USUARIO_NO_ES_REPARTIDOR()
    {
        // Arrange
        await using var fabrica = new FabricaGateway();

        // Act
        var respuesta = await VincularAsync(fabrica, "paciente", CuerpoVinculo(RepartidorId));

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, respuesta.StatusCode);
        Assert.Equal("USUARIO_NO_ES_REPARTIDOR", (await CuerpoDeError.LeerAsync(respuesta))?.Codigo);
    }

    [Fact]
    public async Task Vincular_un_usuario_inexistente_responde_400_USUARIO_NO_ENCONTRADO()
    {
        // Arrange
        await using var fabrica = new FabricaGateway();

        // Act
        var respuesta = await VincularAsync(fabrica, "fantasma", CuerpoVinculo(RepartidorId));

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, respuesta.StatusCode);
        Assert.Equal("USUARIO_NO_ENCONTRADO", (await CuerpoDeError.LeerAsync(respuesta))?.Codigo);
    }

    [Theory]
    [InlineData("{\"repartidorId\":\"no-es-guid\"}")]
    [InlineData("{\"repartidorId\":\"00000000-0000-0000-0000-000000000000\"}")]
    [InlineData("{}")]
    public async Task Vincular_con_un_id_mal_formado_o_vacio_responde_400_ID_INVALIDO(string cuerpo)
    {
        // Arrange
        await using var fabrica = new FabricaGateway();

        // Act
        var respuesta = await VincularAsync(fabrica, "repartidor", cuerpo);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, respuesta.StatusCode);
        var error = await CuerpoDeError.LeerAsync(respuesta);
        Assert.Equal("ID_INVALIDO", error?.Codigo);
        Assert.Equal("El identificador 'repartidorId' no tiene un formato válido.", error?.Mensaje);
    }

    [Fact]
    public async Task Solo_el_admin_puede_vincular()
    {
        // Arrange
        await using var fabrica = new FabricaGateway();

        // Act
        var respuesta = await VincularAsync(fabrica, "repartidor", CuerpoVinculo(RepartidorId), rol: "repartidor");

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, respuesta.StatusCode);
    }

    private sealed record RespuestaLogin(string AccessToken);
}
