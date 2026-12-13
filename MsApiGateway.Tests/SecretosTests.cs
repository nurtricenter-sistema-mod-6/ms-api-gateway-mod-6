using System.Net;
using System.Text;
using MsApiGateway.Tests.Infraestructura;

namespace MsApiGateway.Tests;

// S6 (R-8): el Gateway no trae secretos en el código ni en appsettings.json. Sin el secreto
// del JWT, sin las credenciales del broker o sin la contraseña de un usuario demo no arranca,
// y las claves de antes ya no entran.
public sealed class SecretosTests
{
    private static StringContent Login(string usuario, string password) =>
        new("{\"usuario\":\"" + usuario + "\",\"password\":\"" + password + "\"}", Encoding.UTF8, "application/json");

    [Fact]
    public async Task Sin_Jwt_Secret_el_gateway_no_arranca()
    {
        // Arrange
        await using var fabrica = new FabricaGateway().SinAjuste("Jwt:Secret");

        // Act
        var error = Record.Exception(() => fabrica.CreateClient());

        // Assert
        Assert.NotNull(error);
        Assert.Contains("Jwt:Secret", error!.ToString());
    }

    [Theory]
    [InlineData("RabbitMq:UserName")]
    [InlineData("RabbitMq:Password")]
    public async Task Sin_credenciales_de_RabbitMq_el_gateway_no_arranca(string ajuste)
    {
        // Arrange
        await using var fabrica = new FabricaGateway().SinAjuste(ajuste);

        // Act
        var error = Record.Exception(() => fabrica.CreateClient());

        // Assert
        Assert.NotNull(error);
        Assert.Contains(ajuste, error!.ToString());
    }

    [Fact]
    public async Task Sin_la_contrasena_de_un_usuario_demo_el_gateway_no_arranca()
    {
        // Arrange
        await using var fabrica = new FabricaGateway().SinAjuste("Seguridad:Usuarios:cocina:Password");

        // Act
        var error = Record.Exception(() => fabrica.CreateClient());

        // Assert
        Assert.NotNull(error);
        Assert.Contains("Seguridad:Usuarios:cocina:Password", error!.ToString());
    }

    [Fact]
    public async Task La_contrasena_configurada_permite_el_login()
    {
        // Arrange
        await using var fabrica = new FabricaGateway();

        // Act
        var respuesta = await fabrica.CreateClient().PostAsync("/auth/login", Login("cocina", SecretosDePrueba.Claves["cocina"]));

        // Assert
        Assert.Equal(HttpStatusCode.OK, respuesta.StatusCode);
    }

    [Theory]
    [InlineData("admin", "admin123")]
    [InlineData("paciente", "paciente123")]
    public async Task La_contrasena_que_antes_estaba_en_el_codigo_ya_no_entra(string usuario, string anterior)
    {
        // Arrange
        await using var fabrica = new FabricaGateway();

        // Act
        var respuesta = await fabrica.CreateClient().PostAsync("/auth/login", Login(usuario, anterior));

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, respuesta.StatusCode);
    }
}
