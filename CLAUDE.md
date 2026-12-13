# ms-api-gateway — Guía de trabajo

API Gateway del sistema Nur-tricenter: la **única entrada pública** de los seis microservicios. Este
repositorio también contiene la infraestructura común del sistema (Consul, RabbitMQ y la red
`nurtricenter_net`) y el compose que levanta el sistema completo. Esta guía es autosuficiente: las
reglas comunes del sistema que aplican al gateway están en la §4.

| Archivo | Qué es |
|---|---|
| `docs/DESIGN.md` | Cómo está hecho el gateway hoy (21 secciones). El código es la verdad cuando lo contradice (G3) |
| `README.md` | Uso, matriz de roles completa, errores y cómo levantar el sistema |
| `documentacion/FLUJO_PRESENTACION.md` | Guion de la demo |
| `INCOHERENCIAS.md` (raíz del monorepo) | Registro global de contradicciones de todos los servicios; se crea con la primera (§6) |

## 1. Qué hace

.NET 8, ASP.NET Core minimal hosting, YARP 2, Consul, JWT HS256, RabbitMQ.Client 6.8.1 (solo para `/health`). Puerto host **5000** (contenedor 8080).

- **Rutas fijas `/<servicio>/**`** que reenvían quitando el prefijo. Los servicios y prefijos salen de la sección `Servicios` de `appsettings.json`:

  | Prefijo | Servicio en Consul | BC |
  |---|---|---|
  | `/pacientes` | `pacientes` | BC1 |
  | `/plan-nutricional` | `ms-plan-nutricional` | BC2 |
  | `/contratos` | `ms-contratos` | BC3 |
  | `/catering` | `ms-catering` | BC4 |
  | `/produccion` | `produccion` | BC5 |
  | `/logistica` | `ms-logistica` | BC6 |

- **Matriz de roles por ruta y método** en `MsApiGateway/matriz-roles.json`, copiada del código de cada servicio. Cada fila es una ruta YARP con sus métodos y la política de sus roles; lo que la matriz no declara cae en la ruta comodín del prefijo, **solo admin**. Sin token responde 401 y con un rol ajeno 403, antes de llegar al servicio. Una fila mal formada impide arrancar.
- **`POST /auth/login`** emite el JWT HS256 (60 min) con los claims `sub`, `name`, `jti`, `rol` y, para el usuario `paciente` vinculado, el claim **`paciente_id`**. El admin vincula en caliente con `PUT /auth/usuarios/{usuario}/paciente` (en memoria) o por configuración (`PACIENTE_DEMO_ID`). Igual para el usuario `repartidor`: `PUT /auth/usuarios/{usuario}/repartidor` agrega el claim **`repartidor_id`** desde su siguiente login. Usuarios demo en memoria, uno por rol.
- **Service Discovery**: un `BackgroundService` mantiene, por servicio, una consulta bloqueante a Consul y actualiza YARP en caliente en cuanto cambian las instancias sanas; YARP además saca del balanceo un destino con fallos de transporte (chequeo pasivo, R-12). El gateway se registra en Consul como `api-gateway`.
- **Correlación (H3)**: `CorrelacionMiddleware`, primero del pipeline, fija `X-Correlation-Id` en la petición reenviada y en la respuesta.
- **Rate limit** por IP y por minuto: `login` 10 (60 en el compose, `LIMITE_LOGIN_POR_MINUTO`; P2) y `general` 300 en las rutas proxeadas (`LimitesDeTasa:{Login|General}:Permitidas`); al superarlo, 429. `/`, `/health` y los vínculos no tienen límite.
- **`GET /health`** comprueba Consul y RabbitMQ; **`GET /`** muestra el mapa de rutas. Ambos anónimos, como el login.
- No tiene lógica de negocio, base de datos, eventos, Outbox ni Inbox.

## 2. Infraestructura que contiene

| Archivo | Contenido |
|---|---|
| `docker-compose.yml` (proyecto `nurtricenter-infra`) | `consul` (8500), `rabbitmq` (5672 y 15672) y `gateway` (`5000:8080`), en la red externa `nurtricenter_net` |
| `docker-compose.sistema.yml` (proyecto `nurtricenter`) | Incluye el anterior y el compose de cada uno de los seis servicios, que deben estar como carpetas hermanas (estructura en `README.md`) |
| `scripts/generar-env.ps1` | Escribe los 7 `.env` (infraestructura y servicios) con secretos aleatorios y coherentes, más el entorno local de Postman (S6, R-8) |
| `scripts/levantar.ps1` | Crea `nurtricenter_net` si falta y levanta todo (genera los `.env` si faltan); `-Bajar` lo detiene |
| `pruebas/flujo-e2e.ps1`, `pruebas/sonda-cruzada.ps1` | Prueba de punta a punta y sonda del estándar de respuestas; toman las claves demo con `pruebas/secretos.ps1` |
| `pruebas/postman/NUR-TRICENTER-Defensa.postman_collection.json` | Colección de la demo para todo el sistema. Se corre con `local.postman_environment.json` (no versionado, lo escribe `generar-env.ps1`); `NUR-TRICENTER-Local.postman_environment.json` es la plantilla sin claves |

## 3. Comandos

```powershell
dotnet build                     # compila la solución
dotnet test                      # suite del gateway (sin Docker: Consul, broker y destinos son dobles)
powershell -ExecutionPolicy Bypass -File pruebas/flujo-e2e.ps1      # e2e, necesita el sistema levantado
pwsh -File pruebas/flujo-e2e.ps1                                    # lo mismo en macOS y Linux (PowerShell 7)
powershell -ExecutionPolicy Bypass -File pruebas/sonda-cruzada.ps1  # mismo estándar de respuestas en los seis servicios
```

**Notas del gateway**
- Rutas fijas `/<servicio>/**`: no se cambian por rutas automáticas desde Consul (decisión de alcance).
- Para cambiar un permiso se cambia primero el servicio y después su fila de la matriz. `MatrizDeRolesTests` recorre todas las filas.
- `JWT_SECRET`, `JWT_ISSUER` y `JWT_AUDIENCE` son los mismos en el gateway y en los seis servicios (S6). Ningún secreto tiene valor por defecto: `appsettings.json` no trae `Jwt:Secret` ni las claves demo (`Seguridad:Usuarios:<u>:Password`), y los tests los inyectan (`SecretosDePrueba`). Tampoco las credenciales del broker: `RabbitMq:UserName`/`Password` no están en `appsettings.json` ni en `RabbitMqOptions`, y sin ellas el gateway no arranca (`SecretosTests`); `guest`/`guest` solo en `appsettings.Development.json`. `JWT_ISSUER` y `JWT_AUDIENCE` **no son secretos**: tienen valor por defecto (`nurtricenter-gateway`, `nurtricenter-api`) en el compose y en la configuración, deben ser iguales en el gateway y en los seis servicios y el `.env` puede sobrescribirlos.
- `FallbackPolicy` autenticada: todo endpoint sin política exige token; los anónimos se declaran con `AllowAnonymous()`.
- `/auth/login` lee el cuerpo a mano para responder 415 y 400 del catálogo sin pasar por la `FallbackPolicy`.
- Los errores propios salen con el catálogo D2.1; lo que responde un servicio se reenvía tal cual.

## 4. Reglas comunes del sistema (las que aplican al gateway)

**Gobierno.** Un contrato de integración cambia primero en el catálogo, después en el productor y por último en los consumidores (G2). El código es la verdad cuando un documento lo contradice: se corrige uno de los dos (G3).

**Seguridad (S).**
| Id | Regla |
|---|---|
| S1 | El gateway es la única entrada pública; los puertos de los servicios se publican solo en el compose de desarrollo y la demo se hace por `:5000` |
| S2 | Cada servicio vuelve a validar el JWT, con la autenticación activada por defecto |
| S3 | Cada endpoint declara roles explícitos (en el gateway: la matriz) |
| S4 | Con rol `paciente`, el servicio comprueba la pertenencia con el claim `paciente_id`, que emite el gateway; sin él, 403. `sub` es el usuario, no el PacienteId. Con rol `repartidor`, logística la comprueba con el claim `repartidor_id` |
| S5 | Evidencias y archivos siempre detrás de autenticación |
| S6 | Secreto, issuer y audience salen de `JWT_SECRET`, `JWT_ISSUER`, `JWT_AUDIENCE` en todos, con el secreto sin valor por defecto: los secretos salen del `.env` (no versionado; `.env.example` con marcadores) junto con las credenciales de RabbitMQ y de la base, y el servicio o el compose no arrancan si falta uno (R-8). `JWT_ISSUER` y `JWT_AUDIENCE` **no son secretos**: tienen valor por defecto (`nurtricenter-gateway`, `nurtricenter-api`) en el compose y en la configuración, deben ser iguales en el gateway y en los seis servicios y el `.env` puede sobrescribirlos. Las claves demo salen de `CLAVE_<ROL>`; `scripts/generar-env.ps1` escribe los 7 `.env` |
| S7 | La emisión de tokens se mantiene en el gateway como decisión de alcance |
| S8 | Autenticación por defecto (`FallbackPolicy`); en el gateway solo `/`, `/health` y `/auth/login` son anónimos. Un token con más de un `rol` no tiene ningún rol: 403 `ACCESO_DENEGADO` |

**Descubrimiento y salud (H).**
- **H1**: cada servicio se registra en Consul con el nombre que usa el gateway (cada instancia lo comprueba periódicamente y lo rehace si Consul lo perdió, R-1) y un check HTTP sobre `/health`.
- **H2**: `/health` es anónimo, responde 200 o 503 con `{"estado":"DISPONIBLE"|"NO_DISPONIBLE","componentes":[{"nombre":…,"estado":…}]}`, sin descripciones. En el gateway los componentes son `consul` y `broker`.
- **H3** (DEBERÍA, implementada): el gateway acepta `X-Correlation-Id` si cumple `^[A-Za-z0-9._-]{1,64}$` o genera uno (nunca rechaza), lo reenvía al servicio, lo devuelve en toda respuesta (errores incluidos) y lo pone en el scope de los logs. Cada servicio lo guarda en el outbox y lo publica como propiedad AMQP `correlation_id`; los consumidores lo heredan.

**Respuestas (A5).** Todo éxito es **200 con cuerpo JSON** en camelCase, nunca 201 ni 204; no se usa 422.

**Errores (D2, D2.1).** Todo error responde `{ "codigo": "...", "mensaje": "..." }` con mensaje en español; nunca el texto de una excepción. Con entrada externa, siempre `TryParse` (la configuración que se lee al arrancar puede fallar rápido).

| Caso | HTTP | `codigo` |
|---|---|---|
| Cuerpo ilegible | 400 | `SOLICITUD_INVALIDA` |
| Id mal formado o vacío | 400 | `ID_INVALIDO` |
| Id bien formado que no existe | 400 | `<ENTIDAD>_NO_ENCONTRADO` |
| Sin token o token inválido | 401 | `NO_AUTENTICADO` |
| Rol insuficiente, varios `rol` o recurso ajeno | 403 | `ACCESO_DENEGADO` |
| Path inexistente (fuera de los prefijos) | 404 | `RECURSO_NO_ENCONTRADO` |
| Método no permitido | 405 | `METODO_NO_PERMITIDO` |
| Cuerpo demasiado grande / Content-Type no soportado | 413 / 415 | `SOLICITUD_DEMASIADO_GRANDE` / `TIPO_DE_CONTENIDO_NO_SOPORTADO` |
| Límite de solicitudes (gateway) | 429 | `DEMASIADAS_SOLICITUDES` |
| Servicio, base o broker inalcanzable | 503 (502/504 de YARP en el gateway) | `SERVICIO_NO_DISPONIBLE` |
| Bug real | 500 | `ERROR_INTERNO`, mensaje fijo |

Dentro de un prefijo, un path o método que la matriz no declara cae en la ruta comodín: 403 a quien no es admin. Los mensajes exactos están en `RespuestasDeError.cs` y en `docs/DESIGN.md` §13.

**Reloj (D7).** El «hoy» del negocio se calcula en `America/La_Paz` con un reloj inyectable; el gateway no tiene lógica de fechas (solo la expiración del token).

**Tests (K4).** AAA, un comportamiento por test, aserciones con `Assert` de xUnit (nunca FluentAssertions).

## 5. Cómo trabajamos

- **Plan antes de código.** Todo cambio no trivial se propone como plan (spec, tareas, verificación) y se espera la aprobación del usuario.
- **Test primero.** Para cada regla: test en rojo observado, implementación, test en verde. Se informan RED y GREEN.
- **La documentación se actualiza con el código**: `docs/DESIGN.md`, `README.md` y esta guía cuando el cambio los toca.
- **Cuando cambia un endpoint o un permiso**, se actualizan la matriz (`MsApiGateway/matriz-roles.json` y la tabla del `README.md`), la colección Postman `NUR-TRICENTER-Defensa` y, si corresponde, `pruebas/flujo-e2e.ps1` y el guion `documentacion/FLUJO_PRESENTACION.md`.
- **Al cerrar un bloque**: `dotnet build` y `dotnet test`. Se informa el resultado real, incluido lo que no se pudo probar.
- **Commits** solo cuando el usuario lo pide: Conventional Commits en español, en imperativo y sin punto final (`fix(gateway): responder 403 al comodín para quien no es admin`), sin atribución de IA.
- **Nunca** `git push`, `git reset --hard`, `git clean`, `docker compose down -v` ni borrar volúmenes o datos.

## 6. Protocolo de incoherencias — parada obligatoria

Si dos fuentes se contradicen (esta guía, `docs/DESIGN.md`, `README.md` o el código):

1. No la resuelvas por tu cuenta ni elijas la opción que te parezca mejor.
2. No escribas código que dependa del punto en disputa; si podés avanzar con otra parte, seguí y dejalo aislado.
3. Registrala con `/incoherencia <descripción>`: agrega la entrada `INC-<n>` con estado `ABIERTA` en el `INCOHERENCIAS.md` global de la raíz del monorepo `api-integracion` (fuera del monorepo, el de la raíz de este repositorio), y crea el archivo con su plantilla si es la primera.
4. Empezá la respuesta con `⚠ INC-<n>`, con las opciones y tu recomendación.
5. Solo el usuario decide. Con su decisión, se anota en la entrada y pasa a `RESUELTA`.

**Detección (`.claude/`; `settings.json` invoca los hooks con `powershell.exe`):**

| Mecanismo | Cuándo corre | Qué hace |
|---|---|---|
| `hooks/incoherencias-abiertas.ps1` | Al abrir sesión | Lista las entradas `ABIERTA` de `INCOHERENCIAS.md`, si existe |
| `hooks/chequeos-reglas.ps1` | Después de cada `Edit`/`Write` | Grep sin IA de `Parse` en lugar de `TryParse` (D2) y de 201/204/422 (A5) en el `.cs` editado. Avisa y no bloquea. Con `-Todos` revisa el repositorio |
| `/verificar-coherencia` | Cuando se pide | Corre el grep y el agente `auditor-coherencia` (solo lectura), que compara rutas, matriz de roles, emisión del JWT, errores y `/health` entre esta guía, `docs/DESIGN.md` y el código. Muestra las candidatas y solo registra las que el usuario confirma |
