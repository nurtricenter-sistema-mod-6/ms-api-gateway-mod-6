# MsApiGateway

API Gateway (YARP) con Service Discovery en Consul y seguridad JWT. Es parte del proyecto **NurTricenter** (Diplomado de Arquitectura de Microservicios) y de la defensa final del Módulo 5. Este repo también contiene la infraestructura compartida (Consul y RabbitMQ) y el compose que levanta el sistema completo.

- **Diseño del gateway:** [`docs/DESIGN.md`](docs/DESIGN.md)
- **Guía de trabajo y reglas comunes:** [`CLAUDE.md`](CLAUDE.md)
- **Guion de la presentación:** [`documentacion/FLUJO_PRESENTACION.md`](documentacion/FLUJO_PRESENTACION.md)

## Qué hace

- **Enrutamiento por prefijo** hacia los 6 microservicios. Los servicios y sus prefijos salen de la sección `Servicios` de `appsettings.json`; las rutas con sus roles, de [`MsApiGateway/matriz-roles.json`](MsApiGateway/matriz-roles.json). El prefijo se quita antes de reenviar.
- **Service Discovery.** Un `BackgroundService` mantiene una consulta bloqueante a Consul por servicio y actualiza YARP en caliente en cuanto cambian las instancias sanas. Con varias réplicas, balancea entre ellas y saca del balanceo la que falla en el transporte (chequeo pasivo). El Gateway también se registra en Consul (`api-gateway`). Si Consul se reinicia, el Gateway conserva los últimos destinos sanos y cada instancia se vuelve a registrar sola (R-1).
- **Seguridad.**
  - `POST /auth/login` emite un JWT HS256 con el rol en el claim `rol` (y `paciente_id` para el usuario paciente vinculado, `repartidor_id` para el repartidor vinculado), con el issuer y la audience de `Jwt__Issuer` / `Jwt__Audience`.
  - Cada ruta proxeada exige los roles de su fila en la matriz (ver [Matriz de roles](#matriz-de-roles)). Sin token responde **401**, con otro rol **403**, sin llegar al servicio.
  - Cada microservicio vuelve a validar el token, el rol y la pertenencia (claims `paciente_id` y, en logística, `repartidor_id`).
- **Rate limiting.** 10 intentos de login por minuto y por IP (60 en el compose, `LIMITE_LOGIN_POR_MINUTO`, para poder repetir el e2e y la colección Postman), y 300 peticiones por minuto y por IP en las rutas (`LimitesDeTasa:{Login|General}:Permitidas`).
- **`GET /health`** comprueba Consul y RabbitMQ (ver [Salud](#salud-health)) y **`GET /`** muestra el mapa de rutas.

| Ruta de entrada | Servicio en Consul | Repo |
|---|---|---|
| `/pacientes/**` | `pacientes` | `katering/ms-pacientes-evaluacion` |
| `/produccion/**` | `produccion` | `katering/ms-produccion-alimentos` |
| `/contratos/**` | `ms-contratos` | `elvis/ms-contratos-facturacion-modulo2` |
| `/logistica/**` | `ms-logistica` | `elvis/ms-logistica-entrega-modulo4` |
| `/catering/**` | `ms-catering` | `luis/Repo-ms-catering` |
| `/plan-nutricional/**` | `ms-plan-nutricional` | `luis/Repo-ms-plan-nutricional` |

Usuarios demo, uno por rol: `admin`, `nutricionista`, `paciente`, `cocina` y `repartidor`. Sus contraseñas no están
en el repositorio (S6, R-8): salen de `CLAVE_ADMIN`, `CLAVE_NUTRICIONISTA`, `CLAVE_PACIENTE`, `CLAVE_COCINA` y
`CLAVE_REPARTIDOR` del `.env` (variables `Seguridad__Usuarios__<usuario>__Password`). Sin alguna, el gateway no
arranca. En memoria solo queda su SHA-256 y la comparación es de tiempo constante.

## Matriz de roles

La fuente es [`MsApiGateway/matriz-roles.json`](MsApiGateway/matriz-roles.json), copiada del código de cada servicio (los atributos `[Authorize]` de los controladores .NET y las dependencias `proteger(...)` de los routers de Python). Cada fila se convierte en una ruta YARP con sus métodos y la política de sus roles. Lo que no figura en la matriz cae en la ruta comodín del prefijo, **solo admin** (incluye el `/health` de cada servicio). Un test (`MatrizDeRolesTests`) recorre todas las filas: sin token 401, rol ajeno 403, rol permitido llega al proxy.

Abreviaturas: A = admin, N = nutricionista, P = paciente, C = cocina, R = repartidor.

| Prefijo | Método | Ruta (sin prefijo) | Roles |
|---|---|---|---|
| `/pacientes` | GET, POST | `/api/pacientes` | A, N |
| `/pacientes` | GET | `/api/pacientes/{id}`, `/api/pacientes/{id}/evolucion`, `/api/pacientes/{id}/entregas` | A, N, P |
| `/pacientes` | POST | `/api/pacientes/{id}/consulta-inicial`, `/api/pacientes/{id}/evaluaciones` | A, N |
| `/pacientes` | POST | `/api/pacientes/{id}/asignar-nutricionista`, `/api/pacientes/{id}/desactivar` | A |
| `/pacientes` | GET | `/api/integracion/eventos-recibidos` | A |
| `/plan-nutricional` | GET, POST | `/planes` | A, N |
| `/plan-nutricional` | GET | `/planes/{plan_id}`, `/planes/paciente/{paciente_id}` | A, N, P |
| `/plan-nutricional` | POST, PATCH, DELETE | resto de `/planes/**` declarado (desde-plantilla, recomendacion, estado, días, tiempos, recetas) | A, N |
| `/plan-nutricional` | todos | `/catalogo-recetas/**`, `/plantillas/**` declarados | A, N |
| `/contratos` | todos | `/api/contratos/**`, `/api/controles/{id}/pago` | A |
| `/contratos` | GET | `/api/pacientes/{pacienteId}/facturas`, `/api/pacientes/{pacienteId}/controles` | A, P |
| `/contratos` | GET | `/api/servicios` | A, N, P |
| `/contratos` | POST, PUT, DELETE | `/api/servicios`, `/api/servicios/{id}/precio`, `/api/servicios/{id}` | A |
| `/catering` | GET, POST | `/calendarios` | A |
| `/catering` | GET | `/calendarios/entregas/fecha/{fecha}` | A |
| `/catering` | DELETE | `/calendarios/{calendario_id}` | A |
| `/catering` | GET | `/calendarios/verificar-modificacion`, `/calendarios/paciente/{paciente_id}`, `/calendarios/{calendario_id}`, `/calendarios/{calendario_id}/entregas`, `/calendarios/{calendario_id}/direcciones` | A, N, P |
| `/catering` | PATCH | `/calendarios/{calendario_id}/entregas/{fecha}/direccion`, `.../sin-entrega`, `.../direccion-habitual` | A, P |
| `/catering` | POST | `/calendarios/{calendario_id}/direcciones` | A, P |
| `/produccion` | todos | `/api/ordenes/**` declarados, `/api/paquetes` (POST) y `/api/paquetes/{id}/porciones`, `/envasar`, `/entregar` | A, C |
| `/produccion` | GET | `/api/paquetes/{id}` | A, C, R |
| `/produccion` | GET | `/api/integracion/eventos-recibidos` | A |
| `/logistica` | GET | `/api/rutas`, `/api/rutas/{id}`, `/api/rutas/{id}/mapa` | A, R |
| `/logistica` | POST | `/api/rutas/{id}/iniciar`, `/api/rutas/{rutaId}/paradas/{paradaId}/confirmar`, `.../incidencia` | A, R |
| `/logistica` | POST | `/api/rutas`, `/api/rutas/{id}/optimizar`, `/completar`, `/cancelar` | A |
| `/logistica` | GET, POST | `/api/repartidores`; GET `/api/paquetes`, `/api/entregas`, `/api/constancias` | A |
| `/logistica` | GET | `/evidencias/{evidenciaId}` (sin `api/`) | A, P, R |

Para cambiar un permiso se cambia primero el servicio y después su fila (G2); el test de la matriz detecta filas ambiguas o roles desconocidos y el Gateway no arranca con una fila mal formada.

## Vínculo del usuario paciente (claim `paciente_id`)

Con rol `paciente`, los servicios comprueban que el recurso sea suyo comparándolo con el claim `paciente_id` (S4). El Gateway lo emite solo cuando el usuario demo `paciente` está vinculado con un paciente de BC1; sin vínculo no hay claim y los servicios responden 403.

- **Por configuración:** `Seguridad:Usuarios:paciente:PacienteId` (variable `Seguridad__Usuarios__paciente__PacienteId`; en el compose, `PACIENTE_DEMO_ID`). Un valor que no es un GUID válido impide arrancar el Gateway.
- **En caliente (demo):** el admin llama a `PUT /auth/usuarios/{usuario}/paciente` con `{"pacienteId": "<guid>"}`. Responde 200 con `{usuario, rol, pacienteId}`; 400 `ID_INVALIDO` si el id no es un GUID o es vacío; 400 `USUARIO_NO_ENCONTRADO`; 409 `USUARIO_NO_ES_PACIENTE`; 401/403 si no es admin. El vínculo vive en memoria (se pierde al reiniciar) y se aplica desde el siguiente login.

## Vínculo del usuario repartidor (claim `repartidor_id`)

Con rol `repartidor`, logística solo deja iniciar, confirmar, reportar y leer las rutas del repartidor del claim `repartidor_id` (S4). Sin vínculo no hay claim y responde 403.

- **En caliente (demo):** después de registrar al repartidor en logística, el admin llama a `PUT /auth/usuarios/{usuario}/repartidor` con `{"repartidorId": "<guid>"}`.
  - Éxito: 200 con `{usuario, rol, repartidorId}`.
  - Errores: 400 `ID_INVALIDO`, 400 `USUARIO_NO_ENCONTRADO`, 409 `USUARIO_NO_ES_REPARTIDOR`, y 401 o 403 si quien llama no es admin.
  - El vínculo vive en memoria y se aplica desde el siguiente login. No hay vínculo por configuración: el id lo genera logística al registrar al repartidor.

## Errores

Todo lo que responde el propio Gateway lleva `{"codigo": "...", "mensaje": "..."}`, con el código y el mensaje del catálogo genérico D2.1 (D2), y todo éxito es 200 con cuerpo JSON en camelCase (A5). Lo que responde un servicio se reenvía tal cual, con o sin cuerpo.

| Caso | HTTP | `codigo` |
|---|---|---|
| JSON mal formado | 400 | `SOLICITUD_INVALIDA` |
| Sin token o token inválido | 401 | `NO_AUTENTICADO` |
| Usuario o contraseña incorrectos | 401 | `CREDENCIALES_INVALIDAS` |
| Rol fuera de la matriz | 403 | `ACCESO_DENEGADO` |
| Token con más de un `rol` (arreglo JSON, S8) | 403 | `ACCESO_DENEGADO` |
| Ruta inexistente en el Gateway (fuera de los prefijos) | 404 | `RECURSO_NO_ENCONTRADO` |
| Path o método no declarado bajo un prefijo, rol distinto de admin | 403 | `ACCESO_DENEGADO` |
| Cuerpo demasiado grande | 413 | `SOLICITUD_DEMASIADO_GRANDE` |
| Content-Type no soportado | 415 | `TIPO_DE_CONTENIDO_NO_SOPORTADO` |
| Límite de solicitudes superado | 429 | `DEMASIADAS_SOLICITUDES` |
| Servicio sin instancias sanas o que no responde | 503 / 502 | `SERVICIO_NO_DISPONIBLE` |
| Bug del Gateway | 500 | `ERROR_INTERNO` (mensaje fijo) |

## Salud (`/health`)

Comprueba que Consul tenga líder y que se pueda abrir una conexión con RabbitMQ (`RabbitMq__HostName`, `RabbitMq__Port`, `RabbitMq__UserName`, `RabbitMq__Password`). Responde 200 si ambos están bien y 503 si alguno falla, con el detalle por componente:

```json
{ "estado": "NO_DISPONIBLE", "componentes": [ { "nombre": "consul", "estado": "DISPONIBLE" }, { "nombre": "broker", "estado": "NO_DISPONIBLE" } ] }
```

## Secretos y configuración (S6, R-8)

Ningún secreto se versiona ni tiene valor por defecto: `appsettings.json` no trae `Jwt:Secret` y el compose usa
`${VAR:?…}`, así que `docker compose` se niega a arrancar si falta uno. Cada repositorio tiene su `.env` (ignorado por
git) y un `.env.example` solo con marcadores.

| Variable (`.env`) | Uso | Compartida |
|---|---|---|
| `JWT_SECRET` | `Jwt__Secret`, firma del token (≥ 32 bytes; `openssl rand -hex 32`) | Sí, igual en los 7 |
| `JWT_ISSUER` / `JWT_AUDIENCE` | `nurtricenter-gateway` / `nurtricenter-api` | Sí |
| `RABBITMQ_USER` / `RABBITMQ_PASSWORD` | Usuario que crea RabbitMQ al iniciar su volumen; lo usan el gateway (`/health`) y los 6 servicios | Sí |
| `CLAVE_ADMIN` … `CLAVE_REPARTIDOR` | Contraseñas de los usuarios demo | Solo gateway |
| `PACIENTE_DEMO_ID` | Vínculo inicial del usuario `paciente` (opcional) | Solo gateway |
| `LIMITE_LOGIN_POR_MINUTO` | 60 en la demo (P2); con 10 se muestra el 429 | Solo gateway |

`scripts/generar-env.ps1` escribe, con valores aleatorios y coherentes, el `.env` de la infraestructura y el de los
6 servicios (cada uno con la contraseña de su base), más `pruebas/postman/local.postman_environment.json` con las
claves demo. No pisa un `.env` existente salvo con `-Forzar`. PostgreSQL, SQL Server y RabbitMQ fijan la contraseña
al crear su volumen: si se regeneran los secretos, hay que recrear los volúmenes (se pierden los datos de la demo):

```powershell
docker compose -f docker-compose.sistema.yml down -v
docker volume rm catering_postgres_data plan_nutricional_postgres_data   # tienen nombre fijo: down -v no los borra
```

Para `dotnet run` en el equipo, `appsettings.Development.json` trae un secreto y claves demo marcados «solo
desarrollo» (`dev-admin`, …); la imagen Docker no lo incluye (`.dockerignore`) y corre en `Production`.

## Cómo levantarlo

**Requisitos:** Docker (con Compose v2.20 o superior, por `include`), PowerShell 7 (`pwsh`; en Windows sirve también
la 5.1) y, para desarrollar, el SDK de .NET 8.

Se espera que los repositorios estén en esta estructura de carpetas (el compose del sistema los incluye por ruta):

```
integracion/
├── ms-api-gateway/
├── katering/ms-pacientes-evaluacion, katering/ms-produccion-alimentos
├── elvis/ms-contratos-facturacion-modulo2, elvis/ms-logistica-entrega-modulo4
└── luis/Repo-ms-catering, luis/Repo-ms-plan-nutricional
```

**Sistema completo**

```powershell
pwsh -File scripts/generar-env.ps1    # una sola vez: los 7 .env con secretos aleatorios
pwsh -File scripts/levantar.ps1       # crea la red nurtricenter_net y levanta todo (genera los .env si faltan)
pwsh -File scripts/levantar.ps1 -Bajar
```

**Solo la infraestructura** (Consul, RabbitMQ y gateway), para levantar después cada servicio desde su repositorio:

```powershell
docker network create nurtricenter_net   # una vez
docker compose up -d --build             # necesita .env (generar-env.ps1, o copiar .env.example y completarlo)
```

Cada servicio se levanta con `docker compose up -d --build` en su repositorio, con su `.env`: los valores compartidos
de la tabla de arriba se copian del `.env` de este repositorio (ver la sección «Cómo levantarlo» de su README).

**En el equipo (desarrollo):** `dotnet run --project MsApiGateway` (Development, puerto de `launchSettings.json`)
con Consul en `localhost:8500`.

| URL | Qué es |
|---|---|
| http://localhost:5000 | API Gateway |
| http://localhost:8500/ui | Consul |
| http://localhost:15672 | RabbitMQ (`RABBITMQ_USER` / `RABBITMQ_PASSWORD` del `.env`) |

**CI/CD (Módulo 6).** El pipeline inyecta como secretos `JWT_SECRET`, `RABBITMQ_USER`, `RABBITMQ_PASSWORD` y
`CLAVE_*`; `dotnet test` no necesita ninguno (los tests inyectan los suyos) ni Docker.

## Pruebas

```powershell
powershell -ExecutionPolicy Bypass -File pruebas/flujo-e2e.ps1   # Windows
pwsh -File pruebas/flujo-e2e.ps1                                # macOS y Linux (PowerShell 7)
```

El script recorre por el Gateway el flujo completo:

1. Paciente registrado.
2. Contratos.
3. Plan.
4. Calendario de catering.
5. Paquete.
6. Ruta.
7. Entrega confirmada.
8. Control adicional.
9. Pertenencia: el admin vincula el usuario `paciente`, que lee su propio registro (200) y no el de otro paciente (403).

En cada paso verifica que el evento correspondiente llegó por RabbitMQ al servicio que debía reaccionar. También comprueba los 401 y 403 de seguridad (incluido un 403 de la matriz del Gateway) y el registro de los 7 servicios en Consul.

Sonda cruzada del estándar de respuestas (D2, D2.1, A5): envía las mismas entradas inválidas a los seis servicios y al Gateway. Comprueba que un id mal formado dé 400 `ID_INVALIDO`, un id inexistente 400 `*_NO_ENCONTRADO`, un recurso ajeno 403 `ACCESO_DENEGADO`, un cuerpo ilegible 400 `SOLICITUD_INVALIDA`, un Content-Type no soportado 415 y un path inexistente 404, siempre con `{codigo, mensaje}` y sin ningún 5xx. Imprime solo los casos que fallan:

```powershell
powershell -ExecutionPolicy Bypass -File pruebas/sonda-cruzada.ps1
```

El e2e y la sonda toman las claves demo de `CLAVE_<USUARIO>` (variable de entorno o `.env`, `pruebas/secretos.ps1`).

Colección `pruebas/postman/NUR-TRICENTER-Defensa` con newman, con el entorno `local.postman_environment.json` que
escribe `generar-env.ps1` (`NUR-TRICENTER-Local.postman_environment.json` es la plantilla versionada, sin claves). En
Postman se importa ese entorno local. La carpeta `05 · Transactional Outbox` es manual (hay que detener RabbitMQ), así que la corrida automática la deja afuera:

```powershell
cd pruebas/postman
npx -y newman@6 run NUR-TRICENTER-Defensa.postman_collection.json -e local.postman_environment.json `
  --folder "00 · Infraestructura viva (Bloque 3)" --folder "01 · Seguridad (Bloque 4)" `
  --folder "02 · Flujo de negocio por eventos (Bloque 5)" --folder "03 · Extra: el paciente modifica su calendario (Luis)" `
  --folder "04 · Extra: incidencia de entrega → día de reposición (Elvis y Luis)" --folder "06 · Consultas para mostrar en vivo"
```

Tests del Gateway (sin Docker ni Consul: el Service Discovery, el cliente hacia los servicios y las comprobaciones de salud se reemplazan por dobles):

```powershell
dotnet test MsApiGateway.sln
```

## Tecnología

.NET 8, ASP.NET Core (Minimal Hosting), Yarp.ReverseProxy 2, Consul, RabbitMQ.Client 6.8.1 (solo `/health`), Microsoft.AspNetCore.Authentication.JwtBearer y rate limiting de ASP.NET Core. Tests: xUnit y `Microsoft.AspNetCore.Mvc.Testing`.
