# ms-api-gateway — Diseño

API Gateway del sistema Nur-tricenter (sin BC propio) · .NET 8, YARP, Consul, JWT HS256 · puerto host 5000 (contenedor 8080).

## Índice

1. [Propósito](#1-propósito)
2. [Ubicación en el sistema](#2-ubicación-en-el-sistema)
3. [Lenguaje ubicuo](#3-lenguaje-ubicuo)
4. [Historias de usuario / casos de uso](#4-historias-de-usuario--casos-de-uso)
5. [Modelo de dominio](#5-modelo-de-dominio)
6. [Invariantes](#6-invariantes)
7. [Máquinas de estado](#7-máquinas-de-estado)
8. [Eventos de dominio y políticas](#8-eventos-de-dominio-y-políticas)
9. [Integración con otros contextos](#9-integración-con-otros-contextos)
10. [Diseño CQRS](#10-diseño-cqrs)
11. [API REST](#11-api-rest)
12. [Flujos principales](#12-flujos-principales)
13. [Catálogo de errores](#13-catálogo-de-errores)
14. [Persistencia](#14-persistencia)
15. [Plan de pruebas](#15-plan-de-pruebas)
16. [Trazabilidad](#16-trazabilidad)
17. [Guía de ejecución](#17-guía-de-ejecución)
18. [Decisiones de diseño](#18-decisiones-de-diseño)
19. [Desviaciones conocidas](#19-desviaciones-conocidas)
20. [Fuera de alcance](#20-fuera-de-alcance)
21. [Integración del Módulo 5](#21-integración-del-módulo-5)

## 1. Propósito

El Gateway es la **única entrada pública** del sistema (S1). Hace cuatro cosas:

1. **Autentica**: emite el JWT en `POST /auth/login` con un catálogo de usuarios demo (uno por rol).
2. **Autoriza por ruta y método**: aplica la matriz de roles (S3) antes de que la solicitud llegue al servicio.
3. **Enruta** `/<prefijo>/**` hacia el microservicio dueño, quitando el prefijo, con destinos resueltos en vivo contra Consul.
4. **Uniformiza los errores propios** al cuerpo `{ "codigo", "mensaje" }` (D2.1), sin tocar los que vienen de un servicio.

No contiene lógica de negocio: ninguna regla del caso de estudio vive aquí (D4).

## 2. Ubicación en el sistema

| Aspecto | Valor |
|---|---|
| BC | Ninguno (infraestructura de entrada). Numeración BC1–BC6 del sistema |
| Rol en el mapa de contexto | Puerta de entrada de los seis servicios; no publica ni consume eventos |
| Upstream | Ninguno de negocio. Depende de Consul (descubrimiento y health) y de RabbitMQ (solo para `/health`) |
| Downstream | Los seis servicios, a través de las rutas fijas de la tabla siguiente |
| Nombre en Consul | `api-gateway` (`ServiceDiscovery:Registro:Nombre`); se registra solo si `Registro:Habilitado=true` (H1) |

Servicios detrás del gateway (sección `Servicios` de `MsApiGateway/appsettings.json`, única fuente de rutas y descubrimiento):

| Nombre en Consul | Prefijo público | BC |
|---|---|---|
| `pacientes` | `/pacientes` | BC1 |
| `ms-plan-nutricional` | `/plan-nutricional` | BC2 |
| `ms-contratos` | `/contratos` | BC3 |
| `ms-catering` | `/catering` | BC4 |
| `produccion` | `/produccion` | BC5 |
| `ms-logistica` | `/logistica` | BC6 |

Este documento solo cubre el gateway; no interviene en el catálogo de eventos del sistema.

## 3. Lenguaje ubicuo

| Término | Significado en el gateway |
|---|---|
| Servicio destino | Entrada de `Servicios`: `Nombre` (el de Consul) y `Prefijo`. Genera `RouteId = <Nombre>-route` y `ClusterId = <Nombre>-cluster` |
| Matriz de roles | Lista de filas `{Ruta, Metodos, Roles}` de `MsApiGateway/matriz-roles.json` |
| Ruta comodín | Ruta `<prefijo>/{**catch-all}` de menor prioridad (`Order = 1000`), solo `admin`, para lo que la matriz no declara |
| Política de roles | Política de autorización `roles:<r1>,<r2>` por conjunto de roles distinto |
| Usuario demo | Cuenta fija en memoria (`UsuariosDemo`), una por rol |
| Vínculo del paciente | Relación en memoria usuario `paciente` → `PacienteId` de BC1; se emite como claim `paciente_id` (S4) |
| Vínculo del repartidor | Relación en memoria usuario `repartidor` → `RepartidorId` de BC6; se emite como claim `repartidor_id` (S4) |
| Rol | Uno de `admin`, `nutricionista`, `paciente`, `cocina`, `repartidor` (`Roles.Todos`) |

## 4. Historias de usuario / casos de uso

| # | Historia | Resultado |
|---|---|---|
| U1 | Como usuario del sistema, quiero iniciar sesión para obtener un token que sirva en todos los servicios | `POST /auth/login` → 200 con `accessToken` |
| U2 | Como admin, quiero vincular el usuario `paciente` con un paciente de BC1 para que sus consultas se limiten a su recurso | `PUT /auth/usuarios/{usuario}/paciente` → 200 |
| U2b | Como admin, quiero vincular el usuario `repartidor` con un repartidor de BC6 para que solo opere sus rutas (S4) | `PUT /auth/usuarios/{usuario}/repartidor` → 200 |
| U3 | Como cliente, quiero llamar a cualquier servicio por una sola URL | `/<prefijo>/<ruta>` se reenvía sin el prefijo |
| U4 | Como sistema, quiero rechazar sin token (401) o con rol ajeno (403) antes de llegar al servicio | Matriz de roles |
| U5 | Como Consul, quiero saber si el gateway está sano | `GET /health` comprueba Consul y RabbitMQ (H2) |
| U6 | Como operador, quiero que un servicio caído deje de recibir tráfico sin reiniciar el gateway | Actualización periódica de destinos desde Consul |

## 5. Modelo de dominio

No aplica: el gateway no tiene agregados ni entidades de negocio. Su modelo es de infraestructura, todo en memoria:

| Elemento | Archivo | Descripción |
|---|---|---|
| `UsuarioDemo(Usuario, Rol)` | `MsApiGateway/Seguridad/UsuariosDemo.cs` | Catálogo fijo de cinco usuarios, sin contraseñas |
| `ClavesDeUsuarios` | `MsApiGateway/Seguridad/ClavesDeUsuarios.cs` | Contraseñas demo leídas de la configuración al arrancar (SHA-256 en memoria, comparación de tiempo constante, S6) |
| `Roles` | `MsApiGateway/Seguridad/UsuariosDemo.cs` | Constantes y conjunto `Todos` de roles válidos |
| `IRepositorioDeUsuarios` / `RepositorioDeUsuariosEnMemoria` | `MsApiGateway/Seguridad/` | `Validar`, `PacienteVinculado`, `VincularPaciente`, `RepartidorVinculado` y `VincularRepartidor` (devuelven `ResultadoVinculo`) sobre un `ConcurrentDictionary<string, Guid>` por tipo de vínculo |
| `EmisorDeTokens` | `MsApiGateway/Seguridad/EmisorDeTokens.cs` | Firma el JWT (HS256) con `sub` y `name` (el usuario), `jti`, `rol` y, con vínculo, `paciente_id` o `repartidor_id` |
| `JwtOptions` | `MsApiGateway/Seguridad/JwtOptions.cs` | `Secret`, `Issuer`, `Audience`, `ExpiracionMinutos` (60 por defecto) |
| `ServicioDestino` | `MsApiGateway/Configuracion/ServicioDestino.cs` | Servicio detrás del gateway |
| `FilaMatrizRoles` | `MsApiGateway/Enrutamiento/FilaMatrizRoles.cs` | Fila de la matriz de roles |

Usuarios demo (`UsuariosDemo.Todos`), uno por rol: `admin`, `nutricionista`, `paciente`, `cocina` y `repartidor`
(usuario = rol). Las contraseñas no están en el código (S6, R-8): `ClavesDeUsuarios.Desde` las lee al arrancar de
`Seguridad:Usuarios:<usuario>:Password` (compose: `CLAVE_<USUARIO>` del `.env`), guarda solo su SHA-256 y compara con
`CryptographicOperations.FixedTimeEquals`. Si falta alguna, el gateway no arranca.

Los vínculos usuario → paciente y usuario → repartidor **se pierden al reiniciar** el gateway. El del paciente se puede fijar por configuración (`Seguridad:Usuarios:paciente:PacienteId`, variable `Seguridad__Usuarios__paciente__PacienteId`, alimentada por `PACIENTE_DEMO_ID` en el compose). El del repartidor solo se fija en caliente: el `RepartidorId` lo genera BC6 al registrarlo.

## 6. Invariantes

No aplica: no hay agregados. Las reglas de arranque y de seguridad del gateway se comprueban así:

| Código | Regla | Dónde se aplica |
|---|---|---|
| S2 | El JWT se valida siempre (issuer, audience, expiración y firma; tolerancia de 30 s) | `MsApiGateway/Program.cs` (`AddJwtBearer`) |
| S6 | `Jwt:Secret`, `RabbitMq:UserName`/`Password` y la contraseña de cada usuario demo son obligatorios y no tienen valor por defecto: sin ellos el gateway no arranca (R-8) | `MsApiGateway/Program.cs`, `MsApiGateway/Seguridad/ClavesDeUsuarios.cs` |
| S3 | Cada fila de la matriz declara métodos, roles conocidos y un prefijo de servicio existente; si no, no arranca | `MsApiGateway/Enrutamiento/ConstructorDeRutas.cs` (`Validar`, `ServicioDe`) |
| S8 | Un token con más de un claim `rol` se responde 403, aunque uno sea `admin` | `MsApiGateway/Program.cs` (`RequireAssertion`) |
| S4 | `paciente_id` solo se emite para el rol `paciente` y `repartidor_id` solo para el rol `repartidor`, con un vínculo no vacío | `MsApiGateway/Seguridad/EmisorDeTokens.cs` |
| Vínculo | Solo un usuario con rol `paciente` admite vínculo de paciente y solo uno con rol `repartidor` admite vínculo de repartidor; un `PacienteId` de configuración inválido o en un usuario que no es paciente impide el arranque | `RepositorioDeUsuariosEnMemoria.cs` |

## 7. Máquinas de estado

No aplica: el gateway no tiene ciclos de vida de negocio.

## 8. Eventos de dominio y políticas

No aplica: el gateway no define eventos de dominio.

## 9. Integración con otros contextos

- **Eventos**: no publica ni consume ninguno (no tiene Outbox, Inbox ni cola) y no aparece en el catálogo de eventos del sistema.
- **RabbitMQ**: solo lo usa `RabbitMqHealthCheck`, que abre y cierra una conexión por comprobación (sección `RabbitMq`).
- **HTTP hacia los servicios**: es proxy, no cliente de negocio. Reenvía método, cuerpo y cabeceras (incluida `Authorization`) y quita el prefijo (`PathRemovePrefix`). Lo que responde un servicio, con o sin cuerpo, se reenvía tal cual (`Program.cs`, transformación de respuesta que desactiva *status code pages* cuando hay `ProxyResponse`).
- **Consul**: `DescubrimientoConsul` consulta `Health.Service(nombre, passingOnly: true)`; la dirección se completa con `http://` si el servicio la registró sin esquema.
- **CORS**: política por defecto abierta (`AllowAnyOrigin/Header/Method`).

## 10. Diseño CQRS

No aplica: no usa MediatR ni separa comandos y consultas. Los cuatro endpoints propios (§11.1) son *minimal APIs* en `MsApiGateway/Program.cs`; el resto es proxy.

## 11. API REST

Autenticación (S2/S8): el gateway define una `FallbackPolicy` con usuario autenticado: todo endpoint sin política exige token, también un path sin endpoint (sin token ⇒ 401 `NO_AUTENTICADO`; con token ⇒ 404 `RECURSO_NO_ENCONTRADO` fuera de los prefijos de los servicios). Dentro de un prefijo, un path o un método que la matriz no declara cae en la ruta comodín solo `admin`: a otro rol le responde 403 `ACCESO_DENEGADO`, y el admin llega al servicio, que responde su 404 o 405 (D2; tests `ErroresTests.Path_inexistente_bajo_un_prefijo_responde_403_ACCESO_DENEGADO_a_un_no_admin` y `MatrizDeRolesTests.Una_ruta_fuera_de_la_matriz_es_solo_de_admin`). Cada ruta proxeada lleva además su política de roles, y los únicos anónimos son `/`, `/health` y `/auth/login`, declarados con `AllowAnonymous()`. `/auth/login` lee el cuerpo a mano (no lo enlaza como parámetro) para que el enrutador no cree su endpoint interno de rechazo 415, que no es anónimo; así responde 415 `TIPO_DE_CONTENIDO_NO_SOPORTADO` y 400 `SOLICITUD_INVALIDA` del catálogo sin pasar por la `FallbackPolicy` (`Program.cs`). Tests: `AutenticacionPorDefectoTests`.

### 11.1 Endpoints propios

| Método | Ruta | Roles | Éxito (200) | Errores |
|---|---|---|---|---|
| GET | `/` | anónimo | `{servicio, descripcion, consulUi, rabbitMqUi, login, rutas[]}` informativo | — |
| GET | `/health` | anónimo | `{estado: DISPONIBLE|NO_DISPONIBLE, componentes[{nombre: consul|broker, estado}]}` (H2) | 503 si Consul o RabbitMQ fallan |
| POST | `/auth/login` | anónimo, límite `login` | `{accessToken, tokenType: "Bearer", expiraEn, usuario, rol, pacienteId, repartidorId}` | 401 `CREDENCIALES_INVALIDAS`; 400 `SOLICITUD_INVALIDA` (JSON ilegible); 415; 429 |
| PUT | `/auth/usuarios/{usuario}/paciente` | `admin` | `{usuario, rol: "paciente", pacienteId}` | 400 `ID_INVALIDO`; 400 `USUARIO_NO_ENCONTRADO`; 409 `USUARIO_NO_ES_PACIENTE`; 400 `SOLICITUD_INVALIDA`; 401; 403 |
| PUT | `/auth/usuarios/{usuario}/repartidor` | `admin` | `{usuario, rol: "repartidor", repartidorId}` | 400 `ID_INVALIDO`; 400 `USUARIO_NO_ENCONTRADO`; 409 `USUARIO_NO_ES_REPARTIDOR`; 400 `SOLICITUD_INVALIDA`; 401; 403 |

Cuerpos de entrada: login `{ "usuario", "password" }`; vínculos `{ "pacienteId": "<guid>" }` y `{ "repartidorId": "<guid>" }`. Un id ausente, mal formado o `Guid.Empty` es `ID_INVALIDO` (`Guid.TryParse`, nunca `Parse`). En el login, `pacienteId` y `repartidorId` valen `null` sin vínculo. El token vence a los `Jwt:ExpiracionMinutos` (60).

### 11.2 Rutas proxeadas

`MsApiGateway/matriz-roles.json` contiene **82 filas**: pacientes 9, plan-nutricional 24, contratos 11, catering 12, produccion 11, logistica 15. Cada fila es una ruta YARP (`<servicio>-matriz-NNN`) con sus métodos y la política de sus roles. Lo que no figura cae en la ruta comodín del prefijo, solo `admin`. Ejemplos representativos (la matriz completa es el archivo JSON, copiado del código de cada servicio, G3):

| Ruta pública | Métodos | Roles |
|---|---|---|
| `/pacientes/api/pacientes/{id}` | GET | admin, nutricionista, paciente |
| `/pacientes/api/pacientes/{id}/entregas` | GET | admin, nutricionista, paciente |
| `/pacientes/api/pacientes/{id}/asignar-nutricionista` | POST | admin |
| `/plan-nutricional/planes/{plan_id}/estado` | PATCH | admin, nutricionista |
| `/contratos/api/pacientes/{pacienteId}/facturas` | GET | admin, paciente |
| `/catering/calendarios/{calendario_id}/entregas/{fecha}/direccion` | PATCH | admin, paciente |
| `/produccion/api/paquetes/{id}` | GET | admin, cocina, repartidor |
| `/logistica/evidencias/{evidenciaId}` | GET | admin, paciente, repartidor |

Reglas del pipeline, en orden: correlación (H3) → manejo de excepciones → *status code pages* → CORS → *rate limiter* → autenticación → autorización → endpoint. El limitador va antes de la autenticación para que una ráfaga sin token también cuente (R-11). La autorización por política corre antes del reenvío: sin token 401, con otro rol 403, sin tocar el servicio. Los servicios vuelven a validar token, rol y pertenencia (S2–S4).

Límites de tasa (`AddRateLimiter`, ventana fija de 1 minuto por IP): `login` 10 y `general` 300 por defecto (`LimitesDeTasa:Login|General:Permitidas`). El compose sube `login` a 60 (`LIMITE_LOGIN_POR_MINUTO`): el e2e hace 8 logins por corrida y con 10 no se puede repetir dentro del mismo minuto (P2). `general` se aplica a todas las rutas proxeadas (filas de la matriz y comodines); `/`, `/health` y los `PUT /auth/usuarios/...` no tienen límite. Al superarlo responde 429.

## 12. Flujos principales

**Login y vínculo del paciente**

```mermaid
sequenceDiagram
  participant A as Admin
  participant P as Paciente
  participant G as Gateway
  A->>G: POST /auth/login (admin)
  G-->>A: 200 accessToken (rol=admin)
  A->>G: PUT /auth/usuarios/paciente/paciente {pacienteId}
  G-->>A: 200 {usuario, rol, pacienteId}
  P->>G: POST /auth/login (paciente)
  G-->>P: 200 accessToken (rol=paciente, paciente_id)
```

**Solicitud proxeada**

```mermaid
sequenceDiagram
  participant C as Cliente
  participant G as Gateway
  participant K as Consul
  participant S as Servicio
  loop por servicio, consulta bloqueante
    G->>K: instancias sanas (index, wait 55 s)
    K-->>G: id → URL, en cuanto cambian (o al vencer la espera)
  end
  C->>G: GET /pacientes/api/pacientes/{id} + Bearer
  G->>G: valida JWT, política de roles, límite general
  G->>S: GET /api/pacientes/{id} (sin prefijo)
  S-->>G: respuesta (se reenvía tal cual)
  G-->>C: respuesta
```

Si el cluster no tiene destinos sanos, YARP responde 503 y el gateway lo completa con `SERVICIO_NO_DISPONIBLE`.

**Ventana de destinos obsoletos (R-12).** Tres capas la acotan:

| Capa | Qué hace | Efecto |
|---|---|---|
| Consulta bloqueante a Consul | `ActualizadorDeDestinosBackgroundService` corre, por servicio, `Health.Service(..., passingOnly, index, wait = 55 s)`: Consul responde en cuanto cambia el estado. YARP se reconfigura solo si cambia el conjunto de destinos | Un servicio que se apaga (y se da de baja) sale del balanceo de inmediato |
| Check de Consul de 5 s (3 s de espera) en los seis servicios | Consul marca crítica una instancia caída en ≤ 8 s | Una caída sin baja sale del balanceo en ≤ ~8 s |
| Health check pasivo de YARP (`TransportFailureRate`, `ServiceDiscovery:ChequeoPasivo`) | Con ≥ 3 solicitudes en 30 s y ≥ 50 % de fallos de transporte, el destino sale del balanceo durante 30 s | Con réplicas, una instancia caída deja de recibir tráfico tras unos pocos fallos, sin esperar a Consul |

Límites: con una sola instancia, el chequeo pasivo no cambia nada (YARP la sigue usando por su política *HealthyOrPanic*), y una solicitud en curso cuando el servicio cae recibe 502 `SERVICIO_NO_DISPONIBLE`, porque YARP no reintenta. Si Consul no responde, el gateway conserva los últimos destinos sanos (YARP y su chequeo pasivo siguen actuando) y reintenta cada `IntervaloSegundos` (R-1). Al volver un Consul reiniciado y vacío, publica 0 destinos hasta que los servicios se re-registren (≤ 10 s más un check). Tests: `DescubrimientoTests`.

## 13. Catálogo de errores

Los errores que produce el propio gateway salen con `{ "codigo", "mensaje" }`. Los genéricos son los del catálogo D2.1 (resumido en [`CLAUDE.md`](../CLAUDE.md)); `RespuestasDeError.PorStatus` (`MsApiGateway/Errores/RespuestasDeError.cs`) los asigna por status cuando la respuesta sale sin cuerpo.

| Status | Código | Origen en el gateway |
|---|---|---|
| 400 | `SOLICITUD_INVALIDA` | Cuerpo ilegible: en el login, `JsonException` o cuerpo nulo (`Program.cs`); en el vínculo, `BadHttpRequestException` (`ManejoDeExcepcionesMiddleware`); o status 400 sin cuerpo |
| 401 | `NO_AUTENTICADO` | Sin token o token inválido |
| 403 | `ACCESO_DENEGADO` | Rol insuficiente o varios claims `rol` |
| 404 | `RECURSO_NO_ENCONTRADO` | Path inexistente |
| 405 | `METODO_NO_PERMITIDO` | Método no admitido |
| 413 | `SOLICITUD_DEMASIADO_GRANDE` | Cuerpo demasiado grande |
| 415 | `TIPO_DE_CONTENIDO_NO_SOPORTADO` | Content-Type no soportado |
| 429 | `DEMASIADAS_SOLICITUDES` | Límite de tasa superado |
| 502 / 503 / 504 | `SERVICIO_NO_DISPONIBLE` | Servicio sin instancias, caído o sin respuesta (YARP) |
| 500 y otros ≥ 500 | `ERROR_INTERNO` | Excepción no controlada (`ManejoDeExcepcionesMiddleware`), con mensaje fijo y sin detalles |

Códigos propios de los endpoints de `/auth`:

| Código | HTTP | Mensaje | Caso |
|---|---|---|---|
| `CREDENCIALES_INVALIDAS` | 401 | Usuario o contraseña incorrectos. | Login con credenciales que no coinciden |
| `ID_INVALIDO` | 400 | El identificador 'pacienteId' (o 'repartidorId') no tiene un formato válido. | `pacienteId` o `repartidorId` ausente, mal formado o vacío |
| `USUARIO_NO_ENCONTRADO` | 400 | No existe el usuario '{usuario}'. | Vincular un usuario que no existe |
| `USUARIO_NO_ES_PACIENTE` | 409 | El usuario '{usuario}' no tiene rol paciente. | Vincular un usuario con otro rol |
| `USUARIO_NO_ES_REPARTIDOR` | 409 | El usuario '{usuario}' no tiene rol repartidor. | Vincular como repartidor un usuario con otro rol |

Una respuesta de error que ya trae cuerpo, o una sin cuerpo que viene de un servicio, no se reescribe.

## 14. Persistencia

No aplica: el gateway no tiene base de datos, Outbox ni Inbox. Todo su estado está en memoria: vínculos usuario → paciente y usuario → repartidor (se pierden al reiniciar), configuración YARP (`InMemoryConfigProvider`, actualizada por `ActualizadorDeDestinosBackgroundService`) y límites de tasa. No guarda fechas de auditoría.

## 15. Plan de pruebas

Proyecto `MsApiGateway.Tests` (xUnit, `WebApplicationFactory` con `FabricaGateway`, que reemplaza Consul, el broker y el destino por dobles):

| Archivo | Cubre |
|---|---|
| `AutenticacionPorDefectoTests.cs` | `FallbackPolicy` autenticada, path sin endpoint y sin token ⇒ 401, `/` y `/health` anónimos |
| `MatrizDeRolesTests.cs` | Cobertura de los seis servicios, 401/403 por fila, token con varios roles, comodín solo admin, quitar prefijo |
| `ErroresTests.cs` | 401, 403, 404, 400, 429, 500, 502/503, pase de errores del servicio sin tocar |
| `VinculoPacienteTests.cs` | Claim `paciente_id`, 200/400/409 del vínculo, solo el admin vincula |
| `VinculoRepartidorTests.cs` | Claim `repartidor_id`, 200/400/409 del vínculo, solo el admin vincula |
| `SecretosTests.cs` | S6 (R-8): sin `Jwt:Secret`, sin las credenciales de RabbitMQ o sin la contraseña de un usuario demo no arranca; las claves del código anterior ya no entran. Los secretos de prueba viven en `Infraestructura/SecretosDePrueba.cs` |
| `SaludTests.cs` | `/health` 200 y 503 por Consul o broker caídos, componentes sin descripciones, comprobaciones reales |
| `CatalogoDeErroresTests.cs` | Códigos y mensajes de `PorStatus`; 415 en el login |
| `CorrelacionTests.cs` | H3: id válido devuelto, generado si falta, reemplazado si es inválido, presente en un 401, el mismo que recibe el servicio y sin duplicar la cabecera |
| `DescubrimientoTests.cs` | R-12: un cambio en Consul llega a YARP sin esperar, sin cambios no se reconstruye, con Consul caído se conservan los destinos, chequeo pasivo |
| `MantenedorDeRegistroTests.cs` | R-1: re-registro si Consul perdió el registro, nada si sigue vigente, no se rinde con Consul caído |

| Capa | Cómo se ejecuta |
|---|---|
| Unitarias y de integración del gateway | `dotnet test` desde `ms-api-gateway/` |
| Punta a punta (sistema levantado) | `powershell -ExecutionPolicy Bypass -File pruebas/flujo-e2e.ps1` (Windows) o `pwsh -File pruebas/flujo-e2e.ps1` (macOS y Linux) |
| Sonda cruzada del estándar de respuestas | `powershell -ExecutionPolicy Bypass -File pruebas/sonda-cruzada.ps1` |
| Colección Postman | `pruebas/postman/NUR-TRICENTER-Defensa.postman_collection.json` con `local.postman_environment.json` (lo escribe `scripts/generar-env.ps1` desde la plantilla `NUR-TRICENTER-Local.postman_environment.json`, sin claves) |

`flujo-e2e.ps1` recorre el flujo completo solo por el gateway (pasos 0 a 10, detallados en el [README](../README.md#pruebas)): incluye la espera del asesoramiento antes del plan, el plan sin asesoramiento → 400 `ASESORAMIENTO_NO_HABILITADO`, el historial de entregas del paciente, la pertenencia (S4) y la correlación (H3). Las claves demo las toma `pruebas/secretos.ps1` de `CLAVE_<USUARIO>` (variable de entorno o `.env`). `sonda-cruzada.ps1` envía las mismas entradas inválidas a los seis servicios y al gateway y comprueba respuestas idénticas (400 `ID_INVALIDO`, `<ENTIDAD>_NO_ENCONTRADO`, 403, `SOLICITUD_INVALIDA`, 415, 404) y que ninguna sea 5xx. La colección Postman tiene las carpetas 00 «Infraestructura viva», 01 «Seguridad», 02 «Flujo de negocio por eventos» (mismo flujo que el e2e), 03 «el paciente modifica su calendario», 04 «incidencia de entrega → día de reposición», 05 «Transactional Outbox» (manual) y 06 «Consultas para mostrar en vivo». Los tests de integración no necesitan Docker: usan dobles de Consul y del destino.

## 16. Trazabilidad

| Regla | Código | Test |
|---|---|---|
| S1 entrada única / enrutamiento por prefijo | `Enrutamiento/ConstructorDeRutas.cs`, `Program.cs` | `MatrizDeRolesTests.El_proxy_quita_el_prefijo_del_servicio` |
| S8 autenticación por defecto | `Program.cs` (`FallbackPolicy`, `AllowAnonymous`) | `AutenticacionPorDefectoTests` |
| S2 / S6 JWT común | `Program.cs`, `Seguridad/JwtOptions.cs` | `ErroresTests.Sin_token_responde_401_NO_AUTENTICADO` |
| S6 sin secretos por defecto (R-8) | `Program.cs`, `Seguridad/ClavesDeUsuarios.cs` | `SecretosTests` (sin `Jwt:Secret`, sin `RabbitMq:UserName`/`Password` o sin una clave demo no arranca; la clave configurada entra y las del código anterior no) |
| S4 claim `paciente_id` | `Seguridad/EmisorDeTokens.cs` | `VinculoPacienteTests.El_admin_vincula_al_paciente_y_el_login_emite_paciente_id` |
| S4 claim `repartidor_id` | `Seguridad/EmisorDeTokens.cs` | `VinculoRepartidorTests.El_admin_vincula_al_repartidor_y_el_login_emite_repartidor_id` |
| S3 matriz de roles | `matriz-roles.json`, `ConstructorDeRutas.cs` | `MatrizDeRolesTests.Cada_fila_sin_token_responde_401`, `Cada_fila_con_un_rol_ajeno_responde_403` |
| S8 varios roles | `Program.cs` (`RequireAssertion`) | `MatrizDeRolesTests.Un_token_con_varios_roles_responde_403_aunque_uno_sea_admin` |
| D2 / D2.1 catálogo de errores | `Errores/RespuestasDeError.cs`, `ManejoDeExcepcionesMiddleware.cs` | `CatalogoDeErroresTests`, `ErroresTests` |
| D2 / A5 `ID_INVALIDO`, 400 por inexistente, 200 con cuerpo | `Program.cs` (vínculo) | `VinculoPacienteTests.Vincular_con_un_id_mal_formado_o_vacio_responde_400_ID_INVALIDO` |
| Límite de tasa de login | `Program.cs` (`AddRateLimiter`) | `ErroresTests.Superar_el_limite_de_login_responde_429_DEMASIADAS_SOLICITUDES` |
| Límite general antes de la autenticación (R-11) | `Program.cs` (`UseRateLimiter` antes de `UseAuthentication`) | `ErroresTests.Superar_el_limite_general_sin_token_responde_429_DEMASIADAS_SOLICITUDES` |
| `X-Correlation-Id` válido o generado, reenviado y devuelto (H3, R-13) | `Correlacion/CorrelacionMiddleware.cs`, `Correlacion/ContextoDeCorrelacion.cs` | `CorrelacionTests` |
| H2 `/health` | `Salud/*.cs` | `SaludTests`, `AutenticacionPorDefectoTests.Los_endpoints_publicos_responden_sin_token` |
| H1 registro en Consul y re-registro (R-1) | `ServiceDiscovery/RegistroGatewayEnConsul.cs`, `ServiceDiscovery/MantenedorDeRegistro.cs` | `MantenedorDeRegistroTests`; el registro real se comprueba en la colección Postman |

## 17. Guía de ejecución

**Variables de entorno** (`.env`, sin versionar; `.env.example` solo trae marcadores y `scripts/generar-env.ps1` lo
genera con valores aleatorios para los 7 repositorios). Los secretos no tienen valor por defecto: el compose usa
`${VAR:?…}` y falla si falta uno (S6, R-8). Compartidas con los seis servicios: `JWT_*` y `RABBITMQ_*`.

| Variable | Valor por defecto | Uso |
|---|---|---|
| `JWT_SECRET` | — (obligatoria, ≥ 32 bytes) | `Jwt__Secret` |
| `JWT_ISSUER` | `nurtricenter-gateway` | `Jwt__Issuer` |
| `JWT_AUDIENCE` | `nurtricenter-api` | `Jwt__Audience` |
| `RABBITMQ_USER` / `RABBITMQ_PASSWORD` | — (obligatorias) | Usuario que crea RabbitMQ; `RabbitMq__UserName`/`RabbitMq__Password` del health check. Sin ellas el gateway no arranca |
| `CLAVE_ADMIN`, `CLAVE_NUTRICIONISTA`, `CLAVE_PACIENTE`, `CLAVE_COCINA`, `CLAVE_REPARTIDOR` | — (obligatorias) | `Seguridad__Usuarios__<usuario>__Password` |
| `PACIENTE_DEMO_ID` | vacío | Vínculo inicial del usuario `paciente` |
| `LIMITE_LOGIN_POR_MINUTO` | `60` | `LimitesDeTasa__Login__Permitidas` (P2; con `10`, el valor del código, se demuestra el 429) |

Otras claves de `appsettings.json`: `ServiceDiscovery:ConsulAddress` (`http://localhost:8500`), `ServiceDiscovery:IntervaloSegundos` (10, espera antes de reintentar si Consul no responde), `ServiceDiscovery:ChequeoPasivo:{VentanaSegundos,MinimoDeSolicitudes,TasaDeFallos,ReactivacionSegundos}` (30, 3, 0.5, 30; R-12), `ServiceDiscovery:Registro:{Habilitado,Nombre,Host,Puerto}` (deshabilitado por defecto; el compose lo activa), `ServiceDiscovery:ReRegistroSegundos` (no está en el archivo: 10 por defecto en `RegistroGatewayEnConsul`; R-1), `Jwt:ExpiracionMinutos` (60), `RabbitMq:*`, `LimitesDeTasa:*`. El compose fija además `ASPNETCORE_ENVIRONMENT=Production`, `ServiceDiscovery__ConsulAddress=http://consul:8500`, `ServiceDiscovery__Registro__Habilitado=true` y `RabbitMq__HostName=rabbitmq`. Para `dotnet run`, `appsettings.Development.json` trae un `Jwt:Secret`, `RabbitMq:UserName`/`Password` (`guest`) y claves demo de solo desarrollo; la imagen no lo incluye (`.dockerignore`).

**Docker Compose**

| Archivo | Contenido |
|---|---|
| `docker-compose.yml` (proyecto `nurtricenter-infra`) | Infraestructura: `consul` (hashicorp/consul 1.20, modo `-dev`, 8500), `rabbitmq` (3.13-management, 5672 y 15672) y `gateway` (imagen `nurtricenter/api-gateway:1.0.0`, `5000:8080`), con `depends_on` por healthcheck. Red externa `nurtricenter_net` |
| `docker-compose.sistema.yml` (proyecto `nurtricenter`) | Usa `include` del anterior y del compose de cada uno de los seis servicios (`katering/`, `elvis/`, `luis/`) |

**Pasos**

```powershell
./scripts/levantar.ps1            # crea nurtricenter_net si falta y levanta todo el sistema
./scripts/levantar.ps1 -Bajar     # detiene y elimina los contenedores
dotnet test                       # pruebas del gateway
dotnet run --project MsApiGateway # local, necesita Consul y RabbitMQ en localhost
```

Compose solo de infraestructura: `docker network create nurtricenter_net` (una vez) y `docker compose up -d --build`. El `Dockerfile` es multietapa (SDK 8.0 para publicar, ASP.NET 8.0 para ejecutar, `EXPOSE 8080`). No hay migraciones.

## 18. Decisiones de diseño

| Decisión | Motivo |
|---|---|
| Rutas generadas desde `matriz-roles.json` | La matriz es configuración revisable, no código; una fila por ruta con métodos y roles |
| Ruta comodín solo `admin` por prefijo | Lo no declarado queda cerrado por defecto |
| Destinos desde Consul en un `BackgroundService` con `InMemoryConfigProvider` | Un servicio caído sale del balanceo sin reiniciar; con varias réplicas YARP balancea |
| Los errores sin cuerpo se completan, los que traen cuerpo se reenvían | El cliente ve un único formato sin que el gateway reescriba errores de negocio (D2) |
| Un token con varios `rol` es 403 | Mismo criterio que los demás servicios (S8); nunca se toma el rol más alto |
| Vínculo del paciente en memoria, fijable por configuración | Suficiente para la defensa; el claim `paciente_id` lo emite el gateway (S4) |
| Vínculo del repartidor solo en caliente | El `RepartidorId` lo genera BC6 al registrarlo; no se conoce al desplegar |
| Rutas fijas `/<servicio>/**`, no generadas desde Consul | Decisión de alcance: Consul solo resuelve destinos |
| La emisión de tokens se queda en el gateway (S7) | Decisión de alcance |
| `/health` abre una conexión nueva al broker | El gateway no mantiene conexión de mensajería |
| Usuarios demo en memoria, HS256 con secreto compartido | En producción vendrían de un Identity Provider |

## 19. Desviaciones conocidas

- **Secretos de la demo en la historia de git.** Commits anteriores a R-8 contienen el secreto JWT, las claves demo y las credenciales de RabbitMQ de entonces. Ya no se usan: los actuales son aleatorios y viven en `.env` sin versionar. La historia no se reescribe.
- **Vínculos usuario → paciente y usuario → repartidor en memoria.** Se pierden al reiniciar el gateway (§5).

## 20. Fuera de alcance

- Identity Provider real, persistencia de usuarios y vínculos, y renovación o revocación de tokens.
- Lógica de negocio, eventos, Outbox, Inbox y base de datos propios.
- Balanceo con políticas propias o reintentos más allá de YARP.
- Arquitectura global del sistema: este repositorio solo documenta el gateway y la infraestructura que levanta.

## 21. Integración del Módulo 5

| Aspecto | Estado en el gateway |
|---|---|
| Broker (`nurtricenter.events`, colas `<servicio>.eventos`, DLX/DLQ, M2–M3) | No aplica: no publica ni consume. Solo comprueba la conexión en `/health` |
| Outbox / Inbox (M4–M5) | No aplica |
| JWT (S2, S6) | Emite y valida con `Jwt:Secret/Issuer/Audience`; mismos valores que los seis servicios (`JWT_SECRET`, `JWT_ISSUER`, `JWT_AUDIENCE`); claim de rol `rol`, `NameClaimType=name`, `MapInboundClaims=false`, tolerancia de reloj de 30 s; claims `paciente_id` y `repartidor_id` (S4) |
| Matriz de roles (S3) | `matriz-roles.json`, 82 filas más ruta comodín solo admin |
| Consul (H1) | Se registra como `api-gateway` con health check `GET /health` cada 10 s (espera de 5 s) y baja automática tras 1 minuto en estado crítico; etiquetas `nurtricenter`, `gateway`. Cada `ReRegistroSegundos` comprueba que el registro siga en el agente y lo rehace si se perdió (R-1) |
| `/health` (H2) | Comprueba Consul (líder elegido, 3 s de espera) y RabbitMQ (conexión, 3 s); cuerpo `{estado, componentes}`; 503 si alguno falla |
| Errores (D2, D2.1, A5) | `RespuestasDeError`; 429 y 502–504 incluidos |
| Reloj (D7) | No aplica: no hay lógica de fechas de negocio. El token usa `DateTime.UtcNow` para su expiración |
