using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using MsApiGateway.Enrutamiento;
using MsApiGateway.Tests.Infraestructura;

namespace MsApiGateway.Tests;

// Matriz de roles: el Gateway responde 401 sin token y 403 con un rol fuera de la fila, antes de
// reenviar; con un rol de la fila la solicitud llega al proxy (503 en el test: sin destino).
public sealed class MatrizDeRolesTests : IClassFixture<FabricaGateway>
{
    private static readonly string[] RolesDelSistema = ["admin", "nutricionista", "paciente", "cocina", "repartidor"];
    private static readonly string[] Prefijos = ["/pacientes", "/produccion", "/contratos", "/logistica", "/catering", "/plan-nutricional"];

    private readonly FabricaGateway _fabrica;
    private readonly HttpClient _cliente;

    public MatrizDeRolesTests(FabricaGateway fabrica)
    {
        _fabrica = fabrica;
        _cliente = fabrica.CreateClient();
    }

    public static IReadOnlyList<FilaMatrizRoles> LeerMatriz()
    {
        var texto = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "matriz-roles.json"));
        using var documento = JsonDocument.Parse(texto);
        return documento.RootElement.GetProperty("MatrizRoles")
            .Deserialize<List<FilaMatrizRoles>>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
    }

    private static string RutaConcreta(string plantilla) =>
        Regex.Replace(plantilla, "{[^}]+}", "3f2504e0-4f89-11d3-9a0c-0305e82c3301");

    [Fact]
    public void La_matriz_cubre_los_seis_servicios_con_roles_conocidos()
    {
        // Arrange
        var matriz = LeerMatriz();

        // Act
        var prefijosSinFilas = Prefijos.Where(p => !matriz.Any(f => f.Ruta.StartsWith(p + "/", StringComparison.Ordinal))).ToList();
        var rolesDesconocidos = matriz.SelectMany(f => f.Roles).Except(RolesDelSistema).ToList();

        // Assert
        Assert.Empty(prefijosSinFilas);
        Assert.Empty(rolesDesconocidos);
    }

    [Fact]
    public async Task Cada_fila_sin_token_responde_401()
    {
        // Arrange
        var fallos = new List<string>();

        // Act
        foreach (var fila in LeerMatriz())
        foreach (var metodo in fila.Metodos)
        {
            var respuesta = await _cliente.SendAsync(_fabrica.Solicitud(new HttpMethod(metodo), RutaConcreta(fila.Ruta)));
            if (respuesta.StatusCode != HttpStatusCode.Unauthorized)
                fallos.Add($"{metodo} {fila.Ruta} -> {(int)respuesta.StatusCode}");
        }

        // Assert
        Assert.Empty(fallos);
    }

    [Fact]
    public async Task Cada_fila_con_un_rol_ajeno_responde_403()
    {
        // Arrange
        var fallos = new List<string>();

        // Act
        foreach (var fila in LeerMatriz())
        foreach (var metodo in fila.Metodos)
        foreach (var rol in RolesDelSistema.Except(fila.Roles))
        {
            var token = Tokens.Para(_fabrica, rol);
            var respuesta = await _cliente.SendAsync(_fabrica.Solicitud(new HttpMethod(metodo), RutaConcreta(fila.Ruta), token));
            if (respuesta.StatusCode != HttpStatusCode.Forbidden)
                fallos.Add($"{rol}: {metodo} {fila.Ruta} -> {(int)respuesta.StatusCode}");
        }

        // Assert
        Assert.Empty(fallos);
    }

    [Theory]
    [InlineData("/plan-nutricional/planes")]   // fila admin, nutricionista
    [InlineData("/plan-nutricional/fuera-de-la-matriz")]   // comodín solo admin
    public async Task Un_token_con_varios_roles_responde_403_aunque_uno_sea_admin(string ruta)
    {
        // Arrange
        var token = Tokens.ConRoles(_fabrica, ["paciente", "admin"]);

        // Act
        var respuesta = await _cliente.SendAsync(_fabrica.Solicitud(HttpMethod.Get, ruta, token));

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, respuesta.StatusCode);
        Assert.Equal("ACCESO_DENEGADO", (await CuerpoDeError.LeerAsync(respuesta))?.Codigo);
    }

    [Fact]
    public async Task Cada_fila_con_un_rol_permitido_llega_al_proxy()
    {
        // Arrange
        var fallos = new List<string>();

        // Act
        foreach (var fila in LeerMatriz())
        foreach (var metodo in fila.Metodos)
        foreach (var rol in fila.Roles)
        {
            var token = Tokens.Para(_fabrica, rol);
            var respuesta = await _cliente.SendAsync(_fabrica.Solicitud(new HttpMethod(metodo), RutaConcreta(fila.Ruta), token));
            if (respuesta.StatusCode != HttpStatusCode.ServiceUnavailable)
                fallos.Add($"{rol}: {metodo} {fila.Ruta} -> {(int)respuesta.StatusCode}");
        }

        // Assert
        Assert.Empty(fallos);
    }

    [Theory]
    [InlineData("nutricionista")]
    [InlineData("paciente")]
    [InlineData("cocina")]
    [InlineData("repartidor")]
    public async Task Una_ruta_fuera_de_la_matriz_es_solo_de_admin(string rol)
    {
        // Arrange
        var solicitud = _fabrica.Solicitud(HttpMethod.Put, "/pacientes/api/pacientes/abc", Tokens.Para(_fabrica, rol));

        // Act
        var respuesta = await _cliente.SendAsync(solicitud);

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, respuesta.StatusCode);
    }

    [Theory]
    [InlineData("/pacientes/api/pacientes/abc")]
    [InlineData("/catering/health")]
    [InlineData("/plan-nutricional/planes/abc/dias")]
    public async Task El_admin_llega_al_proxy_por_la_ruta_comodin(string ruta)
    {
        // Arrange
        var solicitud = _fabrica.Solicitud(HttpMethod.Put, ruta, Tokens.Para(_fabrica, "admin"));

        // Act
        var respuesta = await _cliente.SendAsync(solicitud);

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, respuesta.StatusCode);
    }

    [Fact]
    public async Task El_proxy_quita_el_prefijo_del_servicio()
    {
        // Arrange
        var destino = new ManejadorFalso(_ => new HttpResponseMessage(HttpStatusCode.OK));
        await using var fabrica = new FabricaGateway { DestinoFalso = destino };
        fabrica.Descubrimiento.Destinos["pacientes"] = "http://pacientes-falso:8080";
        var cliente = fabrica.CreateClient();
        var solicitud = fabrica.Solicitud(HttpMethod.Get, "/pacientes/api/pacientes/abc", Tokens.Para(fabrica, "paciente"));

        // Act
        var respuesta = await cliente.SendAsync(solicitud);

        // Assert
        Assert.Equal(HttpStatusCode.OK, respuesta.StatusCode);
        Assert.Equal(["/api/pacientes/abc"], destino.RutasRecibidas);
    }
}
