# Flujo de la presentación: Defensa Final Módulo 5

Guion para unos **20 minutos** de exposición y demo en vivo. Cada bloque dice qué mostrar, quién lo presenta, qué comando correr y qué decir. Los comandos son de PowerShell y se ejecutan desde `ms-api-gateway/`.

| Bloque | Tiempo | Quién | Requisito que cubre |
|---|---|---|---|
| 0. Preparación (antes de entrar) | — | Todos | — |
| 1. El problema y los 6 contextos | 2 min | Luis | Integración de los microservicios |
| 2. Arquitectura | 3 min | Luis | Gateway, Service Discovery, broker |
| 3. Demo: infraestructura viva | 2 min | Katering | Service Discovery |
| 4. Demo: seguridad | 2 min | Elvis | Seguridad de endpoints |
| 5. Demo: flujo de negocio por eventos | 5 min | Todos (cada uno su servicio) | Comunicación asíncrona por broker |
| 6. Demo: Transactional Outbox | 3 min | Katering | Transactional Outbox |
| 7. Cierre y preguntas | 2 min + preguntas | Todos | — |

---

## 0. Preparación (antes de entrar)

```powershell
cd ms-api-gateway
./scripts/levantar.ps1                    # 17 contenedores (genera los .env si faltan); la primera vez tarda varios minutos
docker ps --format "table {{.Names}}\t{{.Status}}"
```

- [ ] Los 17 contenedores en `Up`, salvo las migraciones de los servicios Python (`catering_migrate` y `plan_nutricional_migrate`), que terminan en `Exited (0)`, como se espera.
- [ ] Consul (http://localhost:8500/ui) muestra 7 servicios en verde.
- [ ] Corrida de ensayo: `powershell -ExecutionPolicy Bypass -File pruebas/flujo-e2e.ps1` (en macOS o Linux, `pwsh -File pruebas/flujo-e2e.ps1`). Debe terminar en «todas las verificaciones pasaron».
- [ ] El login admite 60 intentos por minuto en el compose (`LIMITE_LOGIN_POR_MINUTO`): el ensayo y la demo se pueden encadenar sin esperar. Para mostrar el 429, levantar el gateway con `LIMITE_LOGIN_POR_MINUTO=10`.
- [ ] Colección Postman `pruebas/postman/NUR-TRICENTER-Defensa` importada con el entorno `pruebas/postman/local.postman_environment.json` (lo escribe `scripts/generar-env.ps1`).
- [ ] Pestañas abiertas: Consul UI, RabbitMQ (http://localhost:15672, con `RABBITMQ_USER` / `RABBITMQ_PASSWORD` del `.env`), [`docs/DESIGN.md`](../docs/DESIGN.md) del gateway.

---

## 1. El problema y los 6 contextos (2 min)

**Mostrar:** `UNIVERSIDAD NUR -.docx` (raíz del monorepo), la sección del Context Map.

**Decir:**
- NUR-TRICENTER gestiona pacientes, planes nutricionales, contratos, catering, cocina y reparto.
- Al principio eran 7 contextos. Gestión de Pacientes y Evaluación se **fusionaron**, porque comparten el agregado Paciente. Quedan **6 microservicios**, de 3 integrantes, en 3 stacks distintos: .NET 8, .NET 10 y Python/FastAPI.
- Cada uno tiene **su propia base de datos** (SQL Server o PostgreSQL) y no comparte tablas con nadie.

## 2. Arquitectura (3 min)

**Mostrar:** el diagrama de componentes del sistema (`ARQUITECTURA.md` de la raíz del monorepo) y la tabla de requerimientos de la defensa.

**Decir:**
1. **API Gateway (YARP).** Es la única puerta de entrada. Emite el JWT (`POST /auth/login`) y lo exige en todas las rutas.
2. **Consul.** Cada servicio se registra solo al arrancar, con un health check a `/health`. El Gateway no tiene direcciones fijas: mantiene una consulta bloqueante a Consul y se entera en cuanto cambian las instancias sanas.
3. **RabbitMQ.** Toda la comunicación entre servicios es por eventos, a través del exchange `nurtricenter.events`. **No hay ninguna llamada HTTP entre microservicios.**
4. **Transactional Outbox.** El evento se guarda en la misma transacción que el dato. Un relay lo publica después, así que si el broker se cae, no se pierde nada.
5. **Inbox y DLQ.** Cada consumidor registra el `MessageId` para no procesar dos veces el mismo mensaje. Lo que no cumple el contrato va a la dead-letter queue.

## 3. Demo: infraestructura viva (2 min)

**Consul** (http://localhost:8500/ui):
- 7 servicios en verde: `api-gateway`, `pacientes`, `produccion`, `ms-contratos`, `ms-logistica`, `ms-catering` y `ms-plan-nutricional`.
- Abrir uno y mostrar el **health check** `/health` y la IP del contenedor.

**RabbitMQ** (http://localhost:15672, pestaña *Exchanges* → `nurtricenter.events` → *Bindings*):
- Una cola por servicio (`ms-pacientes.eventos`, `ms-contratos.eventos`, …), cada una enlazada a las routing keys que le interesan.
- Pestaña *Queues*: las seis colas `*.dlq` (una por servicio, M2), vacías.

## 4. Demo: seguridad (2 min)

```powershell
# Sin token: el Gateway responde 401
curl.exe -s -o NUL -w "%{http_code}`n" http://localhost:5000/pacientes/api/pacientes

# Las claves demo no están en el repositorio (S6, R-8): salen del .env del gateway
. ./pruebas/secretos.ps1

# Login: el Gateway emite el JWT con el rol
$admin = (Invoke-RestMethod -Method Post http://localhost:5000/auth/login -ContentType "application/json" `
          -Body (@{ usuario = "admin"; password = (Obtener-Clave "admin") } | ConvertTo-Json)).accessToken
$paciente = (Invoke-RestMethod -Method Post http://localhost:5000/auth/login -ContentType "application/json" `
          -Body (@{ usuario = "paciente"; password = (Obtener-Clave "paciente") } | ConvertTo-Json)).accessToken

# Con token: 200
curl.exe -s -o NUL -w "%{http_code}`n" -H "Authorization: Bearer $admin" http://localhost:5000/pacientes/api/pacientes

# Rol sin permiso: 403 (un paciente no puede crear servicios en el catálogo)
curl.exe -s -o NUL -w "%{http_code}`n" -X POST -H "Authorization: Bearer $paciente" -H "Content-Type: application/json" `
  -d '{\"tipo\":\"EVALUACION\",\"nombre\":\"x\",\"precio\":1,\"moneda\":\"BOB\"}' http://localhost:5000/contratos/api/servicios

# Saltarse el Gateway no sirve: el servicio también valida el JWT -> 401
curl.exe -s -o NUL -w "%{http_code}`n" http://localhost:5144/api/pacientes
```

**Decir:** el token se valida dos veces, en el Gateway (matriz de roles por ruta y método) y en cada servicio. El rol viaja en el claim `rol` y cada servicio decide qué roles admite (admin, nutricionista, paciente, cocina, repartidor). La pertenencia viaja en `paciente_id` y `repartidor_id`, que el Gateway emite cuando el admin vincula el usuario (`PUT /auth/usuarios/{usuario}/paciente` o `.../repartidor`). Opcional: pegar el token en https://jwt.io para mostrar los claims.

En Postman, la carpeta `01 · Seguridad (Bloque 4)` hace lo mismo y agrega un token falsificado (401).

## 5. Demo: flujo de negocio por eventos (5 min)

```powershell
powershell -ExecutionPolicy Bypass -File pruebas/flujo-e2e.ps1   # Windows
pwsh -File pruebas/flujo-e2e.ps1                                # macOS y Linux (PowerShell 7)
```

El script recorre el flujo completo **solo por el Gateway** y, en cada paso, espera a que el evento llegue por RabbitMQ al servicio que debe reaccionar. Es el mismo flujo de la carpeta `02 · Flujo de negocio por eventos (Bloque 5)` de la colección Postman (las peticiones con ⏳ esperan un evento). Mientras corre, cada integrante explica el paso de su servicio:

```mermaid
sequenceDiagram
    autonumber
    participant PAC as Pacientes (Katering)
    participant CON as Contratos (Elvis)
    participant PLA as Plan Nutricional (Luis)
    participant CAT as Catering (Luis)
    participant PRO as Producción (Katering)
    participant LOG as Logística (Elvis)
    PAC->>CON: paciente.registrado
    Note over CON: crea la réplica PacienteConocido y contrata ASESORAMIENTO
    CON->>PLA: servicio.contratado (ASESORAMIENTO)
    Note over PLA: habilita el plan (hasta entonces, 400 ASESORAMIENTO_NO_HABILITADO)
    PLA->>CON: plan_nutricional.creado
    PLA->>CAT: plan_nutricional.creado (lo recuerda)
    Note over CON: contrata CATERING (PENDIENTE_CONFIRMACION)
    CON->>CAT: servicio.contratado (CATERING)
    CON->>PRO: servicio.contratado (contrato, nombre, CI)
    Note over CAT: crea el calendario de 15 días y vincula el plan
    CAT->>CON: calendario.creado (contrato ACTIVO y facturado)
    CAT->>PRO: calendario.creado (dirección de entrega)
    PRO->>LOG: paquetes.listos
    Note over LOG: paquete POR_ASIGNAR → ruta → entrega
    LOG->>PAC: entrega.confirmada (con constancia)
    Note over PAC: historial de entregas del paciente
    PAC->>CON: evaluacion.registrada
    Note over CON: paciente sin catering → factura un control adicional
```

| Paso del script | Quién explica | Qué decir |
|---|---|---|
| 0-2. Consul, seguridad y catálogo | Katering y Elvis | Los 7 servicios están en Consul; las verificaciones del bloque 4; el catálogo con EVALUACION, ASESORAMIENTO y CATERING |
| 3. Paciente registrado | Katering | Pacientes guarda el paciente y, en la misma transacción, la fila de Outbox `paciente.registrado`. Contratos arma su réplica local (nunca consulta a Pacientes por HTTP) y recién entonces acepta contratar el ASESORAMIENTO |
| 4. Plan nutricional | Luis | El plan es el producto del ASESORAMIENTO (I-P8): Plan Nutricional responde 400 `ASESORAMIENTO_NO_HABILITADO` hasta que le llega `servicio.contratado` (ASESORAMIENTO). El script reintenta hasta que el plan se crea |
| 5. Saga de catering | Luis y Elvis | Contratos exige un plan activo para contratar catering (C2) y deriva la vigencia del plan. El contrato nace `PENDIENTE_CONFIRMACION`; `servicio.contratado` hace que Catering cree el calendario y vincule el plan que ya conocía, y `calendario.creado` deja el contrato `ACTIVO` con su factura |
| 6. Paquete listo | Katering | Producción arma el paquete con los datos de su réplica (contrato, CI, dirección) y publica `paquetes.listos` |
| 7. Ruta y entrega | Elvis | Logística registra el paquete y optimiza la ruta. El repartidor sin vínculo recibe 403 (S4); el admin lo vincula y el repartidor inicia la ruta y confirma con foto. `entrega.confirmada` llega a Pacientes, que la muestra `ENTREGADA` en el historial `GET /pacientes/api/pacientes/{id}/entregas`. La evidencia solo se sirve con token (S5) |
| 8. Control adicional | Elvis y Katering | Un segundo paciente sin asesoramiento: crearle un plan responde 400 `ASESORAMIENTO_NO_HABILITADO`. Su evaluación genera, por evento, el cobro de un control adicional |
| 9. Pertenencia | Elvis | El admin vincula el usuario `paciente`: lee su registro, su evolución, sus entregas, facturas, calendario y planes (200) y no los de otro paciente (403) |
| 10. Correlación | Katering | El mismo `X-Correlation-Id` vuelve del Gateway y del servicio; uno inválido se reemplaza |

Para mostrar lo que recibió un servicio y el historial de entregas del paciente (`$id` = id del paciente del flujo):

```powershell
Invoke-RestMethod -Headers @{Authorization="Bearer $admin"} "http://localhost:5000/pacientes/api/integracion/eventos-recibidos?cantidad=5"
Invoke-RestMethod -Headers @{Authorization="Bearer $admin"} "http://localhost:5000/pacientes/api/pacientes/$id/entregas"
```

Las carpetas `03` (el paciente modifica su calendario y ve sus entregas) y `04` (incidencia de entrega → día de reposición) de la colección Postman son extras si sobra tiempo; la `06` reúne consultas para mostrar en vivo.

## 6. Demo: Transactional Outbox (3 min)

La carpeta `05 · Transactional Outbox (Bloque 6) — manual` de la colección Postman hace los pasos 2 y 6 por el Gateway.

```powershell
# 1) Apagar el broker
docker stop rabbitmq

# 2) Registrar un paciente: la API responde 200 aunque RabbitMQ esté caído
$body = '{"nombre":"Outbox","apellido":"Demo","fechaNacimiento":"1990-01-01","email":"outbox@demo.com","direccion":"Av. Demo 1","telefono":"70000009","nutricionistaId":"' + [guid]::NewGuid() + '","nroIdentificacion":"5550001"}'
$id = (Invoke-RestMethod -Method Post -Headers @{Authorization="Bearer $admin"} -ContentType "application/json" `
       -Body $body http://localhost:5000/pacientes/api/pacientes).id

# 3) El evento quedó PENDIENTE en la tabla OutboxMessages (ProcesadoEn y FallidoEn = NULL)
#    (la contraseña de la base sale del .env del servicio; dentro del contenedor está en MSSQL_SA_PASSWORD)
$consulta = "SELECT RoutingKey, OcurridoEn, ProcesadoEn, FallidoEn, Intentos FROM OutboxMessages WHERE Payload LIKE '%$id%'"
docker exec -e CONSULTA="$consulta" nurtricenter-pacientes_db-1 sh -c `
  '/opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -d NurTricenterPacientes -Q "$CONSULTA"'

# 4) Levantar el broker y esperar unos segundos
docker start rabbitmq

# 5) Repetir la consulta del paso 3: ahora ProcesadoEn tiene fecha (el relay lo publicó)
# 6) Contratos lo recibió:
docker exec nurtricenter-contratos_db-1 psql -U postgres -d contratos_db -c "select nombre, nro_identificacion from pacientes_conocidos where paciente_id='$id'"
```

**Decir:** sin Outbox habría que elegir entre guardar y no avisar (si el broker falla) o avisar algo que no se guardó (si la base falla). Con Outbox, el dato y el evento se confirman juntos, y el relay reintenta hasta lograrlo: con el broker caído no cuenta intentos; una fila que falla 10 veces con el broker arriba se aparta (`FallidoEn`) para no bloquear a las demás. Con varias réplicas, cada fila la toma un solo relay (bloqueo de fila que salta las bloqueadas). Del lado consumidor, el inbox evita aplicar dos veces el mismo mensaje, porque la entrega es «al menos una vez».

## 7. Cierre (2 min)

| Requisito | Dónde se vio |
|---|---|
| API Gateway | Bloques 4 y 5: todo entró por `localhost:5000` |
| Service Discovery | Bloque 3: Consul y los health checks |
| Integración de los microservicios | Bloque 5: 6 servicios y 3 stacks en un mismo flujo |
| Seguridad | Bloque 4: 401, 403 y JWT validado en dos niveles |
| Transactional Outbox | Bloque 6: el broker caído no pierde eventos |
| Comunicación asíncrona por broker | Bloques 3 y 5: RabbitMQ, sin HTTP entre servicios |

---

## Preguntas probables

| Pregunta | Respuesta corta |
|---|---|
| ¿Por qué hay HTTP entre el cliente y el servicio si todo es asíncrono? | Es la única comunicación síncrona aceptada: cliente → Gateway → servicio. Entre servicios todo va por RabbitMQ |
| ¿Qué pasa si un servicio está caído cuando se publica un evento? | El mensaje espera en su cola durable. Cuando el servicio vuelve, lo consume |
| ¿Y si el mismo evento llega dos veces? | El inbox (`EventosProcesados`/`eventos_procesados`) detecta el `MessageId` y lo ignora |
| ¿Qué pasa con un mensaje mal formado? | Se rechaza sin reencolar y va a la DLQ `{cola}.dlq` para revisarlo a mano |
| ¿Cómo sabe el Gateway a dónde mandar? | Consulta bloqueante a Consul: se entera en cuanto cambian las instancias sanas. Un check falla cada 5 s como mucho, y con réplicas YARP saca antes la que falla en el transporte (R-12) |
| ¿Por qué cada servicio vuelve a validar el JWT? | Defensa en profundidad: si alguien llega directo al puerto del servicio, igual necesita un token válido |
| ¿Cómo comparten datos sin consultarse? | Con réplicas locales armadas con eventos: Contratos guarda `PacienteConocido`, Producción guarda `PacientesCatering` y Catering guarda el plan vigente |
| ¿Por qué Outbox propio y no MassTransit? | Funciona igual en .NET 8, .NET 10 y Python, y deja visible el patrón: tabla, relay y confirmación |

## Plan B

- **Un contenedor no arranca:** `docker compose -f docker-compose.sistema.yml up -d <servicio>` y revisar `docker logs <contenedor>`.
- **El script devuelve 429 en el login:** es el rate limiting. Esperar 1 minuto.
- **La primera corrida falla entre los pasos 3 y 5:** los consumidores todavía se están conectando a RabbitMQ. Volver a correr el script.
- **Sin tiempo para el script:** mostrar la salida de una corrida previa y hacer en vivo solo los bloques 4 y 6.
