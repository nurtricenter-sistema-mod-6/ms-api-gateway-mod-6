using System.Text;
using System.Threading.RateLimiting;
using Consul;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics;
using Yarp.ReverseProxy.Health;
using Yarp.ReverseProxy.Transforms;
using Microsoft.IdentityModel.Tokens;
using MsApiGateway.Configuracion;
using MsApiGateway.Correlacion;
using MsApiGateway.Enrutamiento;
using MsApiGateway.Errores;
using MsApiGateway.Salud;
using MsApiGateway.Seguridad;
using MsApiGateway.ServiceDiscovery;
using RouteConfig = Yarp.ReverseProxy.Configuration.RouteConfig;
using ClusterConfig = Yarp.ReverseProxy.Configuration.ClusterConfig;
using DestinationConfig = Yarp.ReverseProxy.Configuration.DestinationConfig;
using InMemoryConfigProvider = Yarp.ReverseProxy.Configuration.InMemoryConfigProvider;
using IProxyConfigProvider = Yarp.ReverseProxy.Configuration.IProxyConfigProvider;

var builder = WebApplication.CreateBuilder(args);

// La matriz de roles por ruta se carga como configuración (sección MatrizRoles).
builder.Configuration.AddJsonFile("matriz-roles.json", optional: false, reloadOnChange: false);

// --- Service Discovery (Consul) ----------------------------------------------------------
builder.Services.AddSingleton<IConsulClient>(sp => new ConsulClient(c => c.Address = new Uri(
    sp.GetRequiredService<IConfiguration>().GetValue<string>("ServiceDiscovery:ConsulAddress") ?? "http://localhost:8500")));
builder.Services.AddSingleton<IDescubrimientoDeServicios, DescubrimientoConsul>();

// --- Seguridad: el Gateway emite y valida el JWT ---------------------------------------
// Cada ruta proxeada exige los roles de su fila en matriz-roles.json: sin token responde 401 y
// con otro rol 403, sin llegar al servicio. Cada microservicio vuelve a validar el token, el rol
// y la pertenencia (S2-S4).
builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection("Jwt"));
var jwt = builder.Configuration.GetSection("Jwt").Get<JwtOptions>()
    ?? throw new InvalidOperationException("Falta la sección Jwt en appsettings.");
if (string.IsNullOrWhiteSpace(jwt.Secret))
    throw new InvalidOperationException("Falta configurar Jwt:Secret (variable de entorno Jwt__Secret).");

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwt.Issuer,
            ValidAudience = jwt.Audience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Secret)),
            RoleClaimType = "rol",
            NameClaimType = "name",
            ClockSkew = TimeSpan.FromSeconds(30),
        };
    });

var servicios = builder.Configuration.GetSection("Servicios").Get<List<ServicioDestino>>()
    ?? throw new InvalidOperationException("Falta la sección Servicios en appsettings.");
var matriz = builder.Configuration.GetSection("MatrizRoles").Get<List<FilaMatrizRoles>>()
    ?? throw new InvalidOperationException("Falta la sección MatrizRoles (matriz-roles.json).");

// Una política por conjunto de roles de la matriz ("roles:admin,nutricionista", ...).
// S8: un token lleva exactamente un "rol"; un arreglo (["paciente","admin"]) es un token
// malformado y responde 403 como en los demás servicios, nunca se toma el rol más alto.
builder.Services.AddAuthorization(options =>
{
    // S8: autenticación por defecto; los endpoints públicos se declaran AllowAnonymous.
    options.FallbackPolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
    foreach (var roles in ConstructorDeRutas.ConjuntosDeRoles(matriz))
        options.AddPolicy(ConstructorDeRutas.NombreDePolitica(roles), policy => policy
            .RequireRole(roles)
            .RequireAssertion(ctx => ctx.User.FindAll("rol").Count() == 1));
});
builder.Services.AddSingleton<EmisorDeTokens>();
// S6: las contraseñas demo se leen al arrancar; si falta una, el Gateway no arranca.
builder.Services.AddSingleton(ClavesDeUsuarios.Desde(builder.Configuration));
builder.Services.AddSingleton<IRepositorioDeUsuarios, RepositorioDeUsuariosEnMemoria>();

// --- Rate limiting -----------------------------------------------------------------------
// "login" frena ataques de fuerza bruta contra /auth/login; "general" protege a los
// microservicios de ráfagas de un mismo cliente (se aplica por IP). Los límites salen de
// LimitesDeTasa:{Login|General}:Permitidas (por minuto).
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("login", ctx => LimitePorIp(ctx, "Login", 10));
    options.AddPolicy(ConstructorDeRutas.PoliticaGeneral, ctx => LimitePorIp(ctx, "General", 300));
});

builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
    policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));

// --- Salud (H2): Consul y RabbitMQ --------------------------------------------------------
builder.Services.Configure<RabbitMqOptions>(builder.Configuration.GetSection("RabbitMq"));
// S6: las credenciales del broker salen del .env (RabbitMq__UserName / RabbitMq__Password), sin valor por defecto.
foreach (var clave in new[] { "RabbitMq:UserName", "RabbitMq:Password" })
    if (string.IsNullOrWhiteSpace(builder.Configuration[clave]))
        throw new InvalidOperationException($"Falta configurar {clave} (variable de entorno {clave.Replace(":", "__")}).");
builder.Services.AddHealthChecks()
    .AddCheck<ConsulHealthCheck>("consul")
    .AddCheck<RabbitMqHealthCheck>("broker");

// --- Rutas y clusters de YARP --------------------------------------------------------
// Las rutas salen de matriz-roles.json (una por fila) más una ruta comodín solo admin por
// servicio; los destinos de cada cluster los resuelve ActualizadorDeDestinosBackgroundService
// contra Consul.
var rutas = ConstructorDeRutas.Construir(servicios, matriz);

// R-12: health check pasivo en cada cluster; los umbrales de la política TransportFailureRate
// salen de ServiceDiscovery:ChequeoPasivo.
var chequeoPasivo = builder.Configuration.GetSection("ServiceDiscovery:ChequeoPasivo").Get<ChequeoPasivo>() ?? new ChequeoPasivo();
builder.Services.AddSingleton(chequeoPasivo);
builder.Services.Configure<TransportFailureRateHealthPolicyOptions>(opciones =>
{
    opciones.DetectionWindowSize = TimeSpan.FromSeconds(chequeoPasivo.VentanaSegundos);
    opciones.MinimalTotalCountThreshold = chequeoPasivo.MinimoDeSolicitudes;
    opciones.DefaultFailureRateLimit = chequeoPasivo.TasaDeFallos;
});

var clustersIniciales = servicios
    .Select(s => chequeoPasivo.Cluster(s.ClusterId, new Dictionary<string, string>()))
    .ToList();

var proveedorDeConfiguracion = new InMemoryConfigProvider(rutas, clustersIniciales);
builder.Services.AddSingleton(proveedorDeConfiguracion);
builder.Services.AddSingleton<IProxyConfigProvider>(proveedorDeConfiguracion);
builder.Services.AddSingleton<IReadOnlyList<RouteConfig>>(rutas);
builder.Services.AddSingleton<IReadOnlyList<ServicioDestino>>(servicios);
// D2: lo que responde un servicio (con o sin cuerpo) se reenvía tal cual; status code pages
// solo completa los errores que produce el propio Gateway.
builder.Services.AddReverseProxy().AddTransforms(contexto => contexto.AddResponseTransform(transformacion =>
{
    if (transformacion.ProxyResponse is not null
        && transformacion.HttpContext.Features.Get<IStatusCodePagesFeature>() is { } paginas)
        paginas.Enabled = false;
    return ValueTask.CompletedTask;
}));

builder.Services.AddHostedService<ActualizadorDeDestinosBackgroundService>();
builder.Services.AddHostedService<RegistroGatewayEnConsul>();

var app = builder.Build();

// H3: id de correlación antes que todo, así también los errores propios lo devuelven.
app.UseMiddleware<CorrelacionMiddleware>();

// Traduce excepciones a {codigo, mensaje}.
app.UseMiddleware<ManejoDeExcepcionesMiddleware>();

// Los errores que el Gateway responde sin cuerpo (401, 403, 404, 429, 502/503 de YARP)
// salen con {codigo, mensaje}. Una respuesta que ya trae cuerpo (la de un servicio) no se toca.
app.UseStatusCodePages(async contexto =>
{
    var response = contexto.HttpContext.Response;
    var (codigo, mensaje) = RespuestasDeError.PorStatus(response.StatusCode);
    await RespuestasDeError.EscribirAsync(response, response.StatusCode, codigo, mensaje);
});

app.UseCors();
// Antes de la autenticación (R-11): una ráfaga sin token también cuenta para el límite.
// La política de cada endpoint ya está resuelta: WebApplication inserta UseRouting al inicio.
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

// Endpoint informativo de la demo: el Gateway está arriba y cómo reparte las rutas.
app.MapGet("/", (IReadOnlyList<ServicioDestino> destinos) => Results.Ok(new
{
    servicio = "NurTricenter API Gateway",
    descripcion = "Enruta por prefijo hacia cada microservicio; los destinos se resuelven dinámicamente vía Consul (Service Discovery). Cada ruta exige el JWT de POST /auth/login y los roles de matriz-roles.json.",
    consulUi = "http://localhost:8500/ui",
    rabbitMqUi = "http://localhost:15672",
    login = "POST /auth/login { \"usuario\": \"admin\", \"password\": \"<Seguridad__Usuarios__admin__Password>\" }",
    rutas = destinos.Select(d => $"{d.Prefijo}/{{**ruta}} -> {d.Nombre} (resuelto vía Consul)"),
})).AllowAnonymous();

// H2: lo consulta Consul; 503 si Consul o RabbitMQ no responden.
app.MapHealthChecks("/health", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    ResponseWriter = RespuestaSalud.EscribirAsync,
}).AllowAnonymous();

// El cuerpo se lee a mano (no se enlaza como parámetro): así el enrutador no crea su endpoint
// interno de rechazo 415, que no es anónimo y la FallbackPolicy (S8) respondería 401.
app.MapPost("/auth/login", async (HttpRequest request, EmisorDeTokens emisor, IRepositorioDeUsuarios usuarios) =>
{
    if (!request.HasJsonContentType())
    {
        var (codigo415, mensaje415) = RespuestasDeError.PorStatus(StatusCodes.Status415UnsupportedMediaType);
        return RespuestasDeError.Resultado(StatusCodes.Status415UnsupportedMediaType, codigo415, mensaje415);
    }

    SolicitudLogin? solicitud;
    try
    {
        solicitud = await request.ReadFromJsonAsync<SolicitudLogin>();
    }
    catch (System.Text.Json.JsonException)
    {
        solicitud = null;
    }
    if (solicitud is null)
    {
        var (codigo400, mensaje400) = RespuestasDeError.PorStatus(StatusCodes.Status400BadRequest);
        return RespuestasDeError.Resultado(StatusCodes.Status400BadRequest, codigo400, mensaje400);
    }

    var usuario = usuarios.Validar(solicitud.Usuario, solicitud.Password);
    if (usuario is null)
        return RespuestasDeError.Resultado(StatusCodes.Status401Unauthorized, "CREDENCIALES_INVALIDAS", "Usuario o contraseña incorrectos.");

    var pacienteId = usuarios.PacienteVinculado(usuario.Usuario);
    var repartidorId = usuarios.RepartidorVinculado(usuario.Usuario);
    var (token, expiraEn) = emisor.Emitir(usuario, pacienteId, repartidorId);
    return Results.Ok(new { accessToken = token, tokenType = "Bearer", expiraEn, usuario = usuario.Usuario, rol = usuario.Rol, pacienteId, repartidorId });
}).RequireRateLimiting("login").AllowAnonymous();

// El admin vincula el usuario paciente con su paciente de BC1 (en memoria). Desde el
// siguiente login, su token lleva el claim paciente_id (S4).
app.MapPut("/auth/usuarios/{usuario}/paciente", (string usuario, SolicitudVinculoPaciente solicitud, IRepositorioDeUsuarios usuarios) =>
{
    // D2: un id mal formado o vacío es 400 ID_INVALIDO, igual que en los servicios.
    if (!Guid.TryParse(solicitud.PacienteId, out var pacienteId) || pacienteId == Guid.Empty)
        return RespuestasDeError.Resultado(StatusCodes.Status400BadRequest, "ID_INVALIDO", "El identificador 'pacienteId' no tiene un formato válido.");

    // D2, A5: un recurso inexistente es 400, y el éxito es 200 con el vínculo resultante.
    return usuarios.VincularPaciente(usuario, pacienteId) switch
    {
        ResultadoVinculo.UsuarioInexistente => RespuestasDeError.Resultado(StatusCodes.Status400BadRequest, "USUARIO_NO_ENCONTRADO", $"No existe el usuario '{usuario}'."),
        ResultadoVinculo.UsuarioNoEsPaciente => RespuestasDeError.Resultado(StatusCodes.Status409Conflict, "USUARIO_NO_ES_PACIENTE", $"El usuario '{usuario}' no tiene rol paciente."),
        _ => Results.Ok(new { usuario, rol = Roles.Paciente, pacienteId }),
    };
}).RequireAuthorization(ConstructorDeRutas.NombreDePolitica(new[] { Roles.Admin }));

// S4: el admin vincula el usuario repartidor con su repartidor de BC6 (en memoria). Desde el
// siguiente login, su token lleva el claim repartidor_id y logística le deja operar solo sus rutas.
app.MapPut("/auth/usuarios/{usuario}/repartidor", (string usuario, SolicitudVinculoRepartidor solicitud, IRepositorioDeUsuarios usuarios) =>
{
    if (!Guid.TryParse(solicitud.RepartidorId, out var repartidorId) || repartidorId == Guid.Empty)
        return RespuestasDeError.Resultado(StatusCodes.Status400BadRequest, "ID_INVALIDO", "El identificador 'repartidorId' no tiene un formato válido.");

    return usuarios.VincularRepartidor(usuario, repartidorId) switch
    {
        ResultadoVinculo.UsuarioInexistente => RespuestasDeError.Resultado(StatusCodes.Status400BadRequest, "USUARIO_NO_ENCONTRADO", $"No existe el usuario '{usuario}'."),
        ResultadoVinculo.UsuarioNoEsRepartidor => RespuestasDeError.Resultado(StatusCodes.Status409Conflict, "USUARIO_NO_ES_REPARTIDOR", $"El usuario '{usuario}' no tiene rol repartidor."),
        _ => Results.Ok(new { usuario, rol = Roles.Repartidor, repartidorId }),
    };
}).RequireAuthorization(ConstructorDeRutas.NombreDePolitica(new[] { Roles.Admin }));

app.MapReverseProxy();

app.Run();

static RateLimitPartition<string> LimitePorIp(HttpContext contexto, string politica, int porDefecto)
{
    var permitidas = contexto.RequestServices.GetRequiredService<IConfiguration>()
        .GetValue($"LimitesDeTasa:{politica}:Permitidas", porDefecto);
    return RateLimitPartition.GetFixedWindowLimiter(
        contexto.Connection.RemoteIpAddress?.ToString() ?? "anonimo",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = permitidas, Window = TimeSpan.FromMinutes(1) });
}

public sealed record SolicitudLogin(string Usuario, string Password);

public sealed record SolicitudVinculoPaciente(string? PacienteId);

public sealed record SolicitudVinculoRepartidor(string? RepartidorId);

public partial class Program { }
