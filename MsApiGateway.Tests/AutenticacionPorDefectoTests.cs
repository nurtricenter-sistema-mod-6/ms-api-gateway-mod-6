using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MsApiGateway.Tests.Infraestructura;

namespace MsApiGateway.Tests;

// S8 (INC-6): el Gateway exige autenticacion por defecto con una FallbackPolicy, igual que los
// servicios; solo /, /health y /auth/login son anonimos de forma explicita.
public sealed class AutenticacionPorDefectoTests : IClassFixture<FabricaGateway>
{
    private readonly FabricaGateway _fabrica;
    private readonly HttpClient _cliente;

    public AutenticacionPorDefectoTests(FabricaGateway fabrica)
    {
        _fabrica = fabrica;
        _cliente = fabrica.CreateClient();
    }

    [Fact]
    public void La_politica_por_defecto_exige_un_usuario_autenticado()
    {
        // Act
        var opciones = _fabrica.Services.GetRequiredService<IOptions<AuthorizationOptions>>().Value;

        // Assert
        Assert.NotNull(opciones.FallbackPolicy);
        Assert.Contains(opciones.FallbackPolicy!.Requirements,
            r => r is Microsoft.AspNetCore.Authorization.Infrastructure.DenyAnonymousAuthorizationRequirement);
    }

    [Fact]
    public async Task Un_path_sin_endpoint_y_sin_token_responde_401_NO_AUTENTICADO()
    {
        // Act
        var respuesta = await _cliente.GetAsync("/no-existe");

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, respuesta.StatusCode);
        Assert.Equal("NO_AUTENTICADO", (await CuerpoDeError.LeerAsync(respuesta))?.Codigo);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/health")]
    public async Task Los_endpoints_publicos_responden_sin_token(string ruta)
    {
        // Act
        var respuesta = await _cliente.GetAsync(ruta);

        // Assert
        Assert.Equal(HttpStatusCode.OK, respuesta.StatusCode);
    }
}
