# Prueba de punta a punta de NUR-TRICENTER a través del API Gateway (Módulo 5).
#
# Recorre el flujo completo SOLO por el Gateway (http://localhost:5000). Entre los
# microservicios no hay ninguna llamada HTTP: cada paso espera a que el evento llegue por
# RabbitMQ al servicio que debe reaccionar (Outbox del productor -> exchange
# nurtricenter.events -> cola del consumidor -> inbox).
#
# Uso (con el sistema levantado por scripts/levantar.ps1):
#   Windows (PowerShell 5.1 o 7): powershell -ExecutionPolicy Bypass -File pruebas/flujo-e2e.ps1
#   macOS o Linux (PowerShell 7): pwsh -File pruebas/flujo-e2e.ps1
param(
    [string]$Gateway = "http://localhost:5000",
    [int]$TimeoutSegundos = 90
)

$ErrorActionPreference = "Stop"
$script:fallos = 0
. (Join-Path $PSScriptRoot "secretos.ps1")

# Un solo script para 5.1 (solo Windows) y 7 (cualquier SO). $IsWindows no existe en 5.1.
$esPowerShell7 = $PSVersionTable.PSVersion.Major -ge 7
$esWindows = (-not $esPowerShell7) -or $IsWindows

function Escribir-Paso($texto) { Write-Host ""; Write-Host "== $texto" -ForegroundColor Cyan }
function Ok($texto) { Write-Host "   [OK] $texto" -ForegroundColor Green }
function Falla($texto) { Write-Host "   [FALLA] $texto" -ForegroundColor Red; $script:fallos++ }

# Invoca la API y devuelve @{ Status; Body } sin lanzar en 4xx/5xx.
function Invocar([string]$Metodo, [string]$Ruta, [string]$Token, $Cuerpo, [string]$Base = $Gateway, [hashtable]$Cabeceras = @{}) {
    $headers = @{} + $Cabeceras
    if ($Token) { $headers["Authorization"] = "Bearer $Token" }
    $parametros = @{ Method = $Metodo; Uri = "$Base$Ruta"; Headers = $headers; UseBasicParsing = $true }
    # En 7, un 4xx/5xx lanza HttpResponseException (no WebException): se pide que no lance.
    if ($esPowerShell7) { $parametros["SkipHttpErrorCheck"] = $true }
    if ($null -ne $Cuerpo) {
        $parametros["ContentType"] = "application/json; charset=utf-8"
        $parametros["Body"] = [System.Text.Encoding]::UTF8.GetBytes(($Cuerpo | ConvertTo-Json -Depth 10))
    }
    try {
        $respuesta = Invoke-WebRequest @parametros
        $cuerpo = $null
        if ($respuesta.Content) { try { $cuerpo = $respuesta.Content | ConvertFrom-Json } catch { $cuerpo = $respuesta.Content } }
        return @{ Status = [int]$respuesta.StatusCode; Body = $cuerpo; Headers = $respuesta.Headers }
    } catch [System.Net.WebException] {
        $status = 0
        $texto = $null
        $cabecerasDeError = $null
        if ($_.Exception.Response) {
            $status = [int]$_.Exception.Response.StatusCode
            $cabecerasDeError = $_.Exception.Response.Headers
            $lector = New-Object System.IO.StreamReader($_.Exception.Response.GetResponseStream())
            $texto = $lector.ReadToEnd()
        }
        return @{ Status = $status; Body = $texto; Headers = $cabecerasDeError }
    }
}

# Reintenta la condición hasta que devuelva algo distinto de $null/$false o se agote el tiempo.
function Esperar-Hasta([string]$Descripcion, [scriptblock]$Condicion) {
    $limite = (Get-Date).AddSeconds($TimeoutSegundos)
    while ((Get-Date) -lt $limite) {
        $resultado = & $Condicion
        if ($resultado) { Ok "$Descripcion"; return $resultado }
        Start-Sleep -Seconds 2
    }
    Falla "$Descripcion (no ocurrió en $TimeoutSegundos s)"
    return $null
}

function Login([string]$Usuario, [string]$Password) {
    $r = Invocar POST "/auth/login" $null @{ usuario = $Usuario; password = $Password }
    if ($r.Status -ne 200) { throw "Login de '$Usuario' falló con $($r.Status)" }
    return $r.Body.accessToken
}

function Id($cuerpo) { if ($cuerpo -is [string]) { return $cuerpo.Trim('"') } elseif ($cuerpo.id) { return $cuerpo.id } elseif ($cuerpo.rutaId) { return $cuerpo.rutaId } elseif ($cuerpo.repartidorId) { return $cuerpo.repartidorId } else { return $cuerpo } }

$hoy = (Get-Date).ToString("yyyy-MM-dd")

# ----------------------------------------------------------------------------------------
Escribir-Paso "0. Gateway y Service Discovery"
Esperar-Hasta "Gateway responde /health" { (Invocar GET "/health" $null $null).Status -eq 200 } | Out-Null
$consul = Invoke-RestMethod "http://localhost:8500/v1/agent/services"
$nombres = $consul.PSObject.Properties | ForEach-Object { $_.Value.Service } | Sort-Object -Unique
Write-Host "   Servicios registrados en Consul: $($nombres -join ', ')"
foreach ($s in "api-gateway", "pacientes", "produccion", "ms-contratos", "ms-logistica", "ms-catering", "ms-plan-nutricional") {
    if ($nombres -contains $s) { Ok "Consul conoce '$s'" } else { Falla "Consul no conoce '$s'" }
}

# ----------------------------------------------------------------------------------------
Escribir-Paso "1. Seguridad"
$r = Invocar GET "/pacientes/api/pacientes" $null $null
if ($r.Status -eq 401) { Ok "Sin token -> 401 en el Gateway" } else { Falla "Sin token devolvió $($r.Status)" }

$admin = Login "admin" (Obtener-Clave "admin")
$nutri = Login "nutricionista" (Obtener-Clave "nutricionista")
$paciente = Login "paciente" (Obtener-Clave "paciente")
$cocina = Login "cocina" (Obtener-Clave "cocina")
$repartidor = Login "repartidor" (Obtener-Clave "repartidor")
Ok "Login de admin, nutricionista, paciente, cocina y repartidor"

$r = Invocar POST "/contratos/api/servicios" $paciente @{ tipo = "EVALUACION"; nombre = "x"; precio = 1; moneda = "BOB" }
if ($r.Status -eq 403) { Ok "Rol paciente creando catálogo -> 403" } else { Falla "Rol paciente creando catálogo devolvió $($r.Status)" }

# La matriz de roles del Gateway corta antes de llegar al servicio, con {codigo, mensaje} (D2).
$r = Invocar GET "/contratos/api/contratos" $cocina $null
$codigoError = $null
# En 5.1 el 4xx llega por la rama WebException (cuerpo string); en 7, ya convertido a objeto.
if ($r.Body -is [string]) { try { $codigoError = ($r.Body | ConvertFrom-Json).codigo } catch { } }
elseif ($r.Body) { $codigoError = $r.Body.codigo }
if ($r.Status -eq 403 -and $codigoError -eq "ACCESO_DENEGADO") { Ok "Rol cocina en /contratos/api/contratos -> 403 ACCESO_DENEGADO (matriz del Gateway)" }
else { Falla "Rol cocina en /contratos/api/contratos devolvió $($r.Status) $($r.Body)" }

$r = Invocar GET "/api/pacientes" $null $null "http://localhost:5144"
if ($r.Status -eq 401) { Ok "Llamada directa a ms-pacientes sin token -> 401 (no se puede saltar el Gateway)" } else { Falla "Llamada directa sin token devolvió $($r.Status)" }

$r = Invocar POST "/auth/login" $null @{ usuario = "admin"; password = "incorrecta" }
if ($r.Status -eq 401) { Ok "Credenciales incorrectas -> 401" }
elseif ($r.Status -eq 429) { Ok "Credenciales incorrectas -> 429 (rate limiting del login: se superó LIMITE_LOGIN_POR_MINUTO)" }
else { Falla "Credenciales incorrectas devolvió $($r.Status)" }

# ----------------------------------------------------------------------------------------
Escribir-Paso "2. Catálogo de servicios (ms-contratos)"
# Idempotente: ms-contratos admite un solo servicio activo por tipo, así que solo se crean los que faltan.
$activos = @((Invocar GET "/contratos/api/servicios" $admin $null).Body | Where-Object { $_.activo } | ForEach-Object { $_.tipo })
foreach ($s in @(
        @{ tipo = "EVALUACION"; nombre = "Evaluación corporal"; precio = 150; moneda = "BOB" },
        @{ tipo = "ASESORAMIENTO"; nombre = "Asesoramiento nutricional"; precio = 300; moneda = "BOB" },
        @{ tipo = "CATERING"; nombre = "Catering 15 días"; precio = 1500; moneda = "BOB" })) {
    if ($activos -contains $s.tipo) { Ok "Servicio $($s.tipo) ya existía"; continue }
    $r = Invocar POST "/contratos/api/servicios" $admin $s
    if ($r.Status -eq 200) { Ok "Servicio $($s.tipo) creado" }
    else { Falla "Crear servicio $($s.tipo) devolvió $($r.Status): $($r.Body)" }
}

# ----------------------------------------------------------------------------------------
Escribir-Paso "3. paciente.registrado: ms-pacientes -> ms-contratos / ms-produccion"
$ci = "{0}" -f (Get-Random -Minimum 1000000 -Maximum 9999999)
$r = Invocar POST "/pacientes/api/pacientes" $admin @{
    nombre = "Ana"; apellido = "Pérez"; fechaNacimiento = "1990-05-15"; email = "ana.$ci@mail.com"
    direccion = "Av. Banzer 123"; telefono = "70000000"; nutricionistaId = [guid]::NewGuid(); nroIdentificacion = $ci
}
if ($r.Status -ne 200) { throw "Registrar paciente devolvió $($r.Status): $($r.Body)" }
$pacienteId = Id $r.Body
Ok "Paciente registrado: $pacienteId (CI $ci)"

# ms-contratos solo contrata para pacientes de su réplica: el ASESORAMIENTO prospera
# cuando llegó paciente.registrado.
Esperar-Hasta "ms-contratos recibió paciente.registrado (contrata ASESORAMIENTO)" {
    $c = Invocar POST "/contratos/api/contratos" $admin @{ pacienteId = $pacienteId; tipoServicio = "ASESORAMIENTO"; fechaInicio = $hoy }
    $c.Status -eq 200
} | Out-Null

# ----------------------------------------------------------------------------------------
Escribir-Paso "4. plan_nutricional.creado: ms-plan-nutricional -> ms-contratos / ms-catering"
function Cuerpo-Plan($paciente) {
    @{
        pacienteId = $paciente; fechaInicio = $hoy; duracionDias = 15
        necesidad = @{ calorias = 2000; proteinas = 120; grasas = 60; carbohidratos = 250 }
        recomendacionTexto = "Plan de prueba E2E"
    }
}
# I-P8 (R-4): el plan es el producto del ASESORAMIENTO; prospera cuando ms-plan-nutricional
# recibió servicio.contratado. Mientras tanto responde 400 ASESORAMIENTO_NO_HABILITADO.
$plan = Esperar-Hasta "ms-plan-nutricional recibió servicio.contratado (ASESORAMIENTO) y creó el plan" {
    $c = Invocar POST "/plan-nutricional/planes" $nutri (Cuerpo-Plan $pacienteId)
    if ($c.Status -eq 200) { $c.Body }
}
if (-not $plan) { throw "No se pudo crear el plan nutricional" }
$planId = $plan.id
Ok "Plan creado: $planId"

# ----------------------------------------------------------------------------------------
Escribir-Paso "5. Saga de catering: servicio.contratado -> calendario.creado -> contrato confirmado"
$contratoCatering = Esperar-Hasta "ms-contratos recibió plan_nutricional.creado (contrata CATERING)" {
    $c = Invocar POST "/contratos/api/contratos" $admin @{ pacienteId = $pacienteId; tipoServicio = "CATERING" }
    if ($c.Status -eq 200) { $c.Body }
}
if ($contratoCatering) {
    if ($null -eq $contratoCatering.facturaId) { Ok "El catering nace PENDIENTE_CONFIRMACION, sin factura" }
    else { Falla "El catering nació con factura $($contratoCatering.facturaId)" }
    Esperar-Hasta "ms-contratos confirmó el catering al recibir calendario.creado (ACTIVO con factura)" {
        $c = Invocar GET "/contratos/api/contratos/$($contratoCatering.contratoId)" $admin $null
        $c.Status -eq 200 -and $c.Body.estado -eq "ACTIVO" -and $null -ne $c.Body.factura
    } | Out-Null
}

$calendario = Esperar-Hasta "ms-catering creó el calendario de entregas" {
    $c = Invocar GET "/catering/calendarios/paciente/$pacienteId" $admin $null
    if ($c.Status -eq 200) { $c.Body }
}
if ($calendario) {
    Write-Host "   Calendario $($calendario.id): $($calendario.fechaInicio) a $($calendario.fechaFin), $($calendario.totalDias) días"
    Esperar-Hasta "ms-catering vinculó el plan nutricional al calendario" {
        $c = Invocar GET "/catering/calendarios/paciente/$pacienteId" $admin $null
        $c.Status -eq 200 -and $c.Body.planNutricionalId -eq $planId
    } | Out-Null
}

# ----------------------------------------------------------------------------------------
Escribir-Paso "6. paquetes.listos: ms-produccion -> ms-logistica"
$recetaId = [guid]::NewGuid()
$r = Invocar POST "/produccion/api/ordenes" $cocina @{
    encargadoCocinaId = [guid]::NewGuid(); loteProduccion = "LOTE-E2E"; fecha = $hoy
    items = @(@{ recetaId = $recetaId; cantidadRequerida = 1 })
}
if ($r.Status -ne 200) { throw "Generar orden devolvió $($r.Status): $($r.Body)" }
$ordenId = Id $r.Body
$r = Invocar POST "/produccion/api/paquetes" $cocina @{
    pacienteId = $pacienteId; ordenId = $ordenId; fecha = $hoy
    nombrePaciente = "Ana Pérez"; direccionEntrega = "Av. Banzer 123"; numeroId = $ci
}
if ($r.Status -ne 200) { throw "Armar paquete devolvió $($r.Status): $($r.Body)" }
$paqueteId = Id $r.Body
$r = Invocar POST "/produccion/api/paquetes/$paqueteId/porciones" $cocina @{ recetaId = $recetaId; cantidad = 250 }
$porcionId = @($r.Body.porciones)[-1].id  # A5: la porción se agrega y se devuelve el paquete completo
Invocar POST "/produccion/api/paquetes/$paqueteId/porciones/$porcionId/envasar" $cocina $null | Out-Null
$r = Invocar POST "/produccion/api/paquetes/$paqueteId/entregar" $cocina $null
if ($r.Status -eq 200) { Ok "Paquete $paqueteId entregado a logística" } else { Falla "Entregar paquete devolvió $($r.Status): $($r.Body)" }

Esperar-Hasta "ms-logistica registró el paquete (POR_ASIGNAR)" {
    $c = Invocar GET "/logistica/api/paquetes?fecha=$hoy" $admin $null
    $c.Status -eq 200 -and (@($c.Body) | Where-Object { $_.paqueteId -eq $paqueteId })
} | Out-Null

# ----------------------------------------------------------------------------------------
Escribir-Paso "7. entrega.confirmada: ms-logistica -> ms-pacientes"
$r = Invocar POST "/logistica/api/repartidores" $admin @{
    nombre = "Repartidor E2E"; telefono = "70100001"; tipoVehiculo = "MOTO"; placa = "E2E-$ci"; capacidadPaquetes = 10
}
$repartidorId = Id $r.Body
$r = Invocar POST "/logistica/api/rutas" $admin @{ fecha = $hoy; repartidorId = $repartidorId; paqueteIds = @($paqueteId) }
if ($r.Status -ne 200) { throw "Crear ruta devolvió $($r.Status): $($r.Body)" }
$rutaId = Id $r.Body
Invocar POST "/logistica/api/rutas/$rutaId/optimizar" $admin @{
    calle = "Depósito Central"; zona = "Centro"; ciudad = "Santa Cruz"; referencia = $null; latitud = -17.78; longitud = -63.18
} | Out-Null
# S4 (repartidor): sin vínculo, el token del repartidor no lleva repartidor_id y logística le niega la ruta.
$r = Invocar POST "/logistica/api/rutas/$rutaId/iniciar" $repartidor $null
if ($r.Status -eq 403) { Ok "Repartidor sin vínculo iniciando la ruta -> 403 (S4)" } else { Falla "Repartidor sin vínculo devolvió $($r.Status)" }
$r = Invocar PUT "/auth/usuarios/repartidor/repartidor" $admin @{ repartidorId = $repartidorId }
if ($r.Status -eq 200) { Ok "Admin vincula el usuario repartidor con su repartidor de logística" } else { Falla "Vincular repartidor devolvió $($r.Status)" }
$repartidor = Login "repartidor" (Obtener-Clave "repartidor")
$r = Invocar POST "/logistica/api/rutas/$rutaId/iniciar" $repartidor $null
if ($r.Status -ne 200) { throw "Iniciar ruta con el repartidor vinculado devolvió $($r.Status): $($r.Body)" }
$ruta = (Invocar GET "/logistica/api/rutas/$rutaId" $repartidor $null).Body
$paradaId = $ruta.paradas[0].paradaId
Ok "Ruta $rutaId en camino (parada $paradaId); evento ruta.optimizada publicado"

# Constancia: PNG de 1x1 (la evidencia es obligatoria, RN-16).
$png = Join-Path ([IO.Path]::GetTempPath()) "constancia-e2e.png"
[IO.File]::WriteAllBytes($png, [Convert]::FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="))
# En Windows, `curl` es un alias de Invoke-WebRequest en 5.1: se llama a curl.exe.
$curl = if ($esWindows) { "curl.exe" } else { "curl" }
$nulo = if ($esWindows) { "NUL" } else { "/dev/null" }
$codigo = & $curl -s -o $nulo -w "%{http_code}" -X POST "$Gateway/logistica/api/rutas/$rutaId/paradas/$paradaId/confirmar" `
    -H "Authorization: Bearer $repartidor" -F "Tipo=FOTO" -F "ReceptorNombre=Ana Pérez" -F "Archivo=@$png;type=image/png"
if ($codigo -eq "200") { Ok "Entrega confirmada con constancia" } else { Falla "Confirmar entrega devolvió $codigo" }

# R-4: la entrega queda en el historial del paciente (read model de ms-pacientes).
Esperar-Hasta "ms-pacientes registró la entrega en el historial del paciente (ENTREGADA)" {
    $c = Invocar GET "/pacientes/api/pacientes/$pacienteId/entregas" $admin $null
    $c.Status -eq 200 -and (@($c.Body.entregas) | Where-Object { $_.paqueteId -eq $paqueteId -and $_.resultado -eq "ENTREGADA" })
} | Out-Null

$entregaConfirmada = Esperar-Hasta "ms-pacientes recibió entrega.confirmada (inbox EventosProcesados)" {
    $c = Invocar GET "/pacientes/api/integracion/eventos-recibidos?cantidad=50" $admin $null
    if ($c.Status -eq 200) { @($c.Body) | Where-Object { $_.routingKey -eq "entrega.confirmada" -and $_.payload.paqueteId -eq $paqueteId } | Select-Object -First 1 }
}

# S5: la evidencia vive en la base de logística y solo se sirve con token.
$urlEvidencia = $entregaConfirmada.payload.constancia.urlEvidencia
if ($urlEvidencia) {
    $r = Invocar GET "/logistica$urlEvidencia" $null $null
    if ($r.Status -eq 401) { Ok "Evidencia sin token -> 401" } else { Falla "Evidencia sin token devolvió $($r.Status)" }
    $r = Invocar GET "/logistica$urlEvidencia" $repartidor $null
    if ($r.Status -eq 200) { Ok "Evidencia con token de repartidor -> 200" } else { Falla "Evidencia con token devolvió $($r.Status)" }
} else { Falla "entrega.confirmada no trae constancia.urlEvidencia" }

# ----------------------------------------------------------------------------------------
Escribir-Paso "8. evaluacion.registrada: ms-pacientes -> ms-contratos (control adicional, RN-06)"
$r = Invocar POST "/pacientes/api/pacientes" $admin @{
    nombre = "Luis"; apellido = "Rojas"; fechaNacimiento = "1985-01-20"; email = "luis.$ci@mail.com"
    direccion = "Calle Libertad 456"; telefono = "70000001"; nutricionistaId = [guid]::NewGuid(); nroIdentificacion = "9$ci"
}
$pacienteSinCatering = Id $r.Body
Esperar-Hasta "ms-contratos conoce al segundo paciente" {
    (Invocar POST "/contratos/api/contratos" $admin @{ pacienteId = $pacienteSinCatering; tipoServicio = "EVALUACION"; fechaInicio = $hoy }).Status -eq 200
} | Out-Null
# I-P8 (R-4): sin ASESORAMIENTO contratado no hay plan nutricional.
$r = Invocar POST "/plan-nutricional/planes" $nutri (Cuerpo-Plan $pacienteSinCatering)
if ($r.Status -eq 400 -and $r.Body.codigo -eq "ASESORAMIENTO_NO_HABILITADO") { Ok "Plan sin asesoramiento contratado -> 400 ASESORAMIENTO_NO_HABILITADO" } else { Falla "Plan sin asesoramiento devolvió $($r.Status): $($r.Body)" }
# La evaluación exige antes la consulta inicial (409 CONSULTA_INICIAL_REQUERIDA).
$r = Invocar POST "/pacientes/api/pacientes/$pacienteSinCatering/consulta-inicial" $nutri @{
    fecha = $hoy; peso = 72; altura = 1.75; habitosAlimenticios = "Come fuera de casa"; antecedentesClinicos = "Ninguno"; necesidadesEspecificas = "Bajar de peso"
}
if ($r.Status -eq 200) { Ok "Consulta inicial registrada" } else { Falla "Registrar consulta inicial devolvió $($r.Status): $($r.Body)" }
$r = Invocar POST "/pacientes/api/pacientes/$pacienteSinCatering/evaluaciones" $nutri @{
    fecha = $hoy; peso = 70.5; cintura = 80; cadera = 95; imc = 23.1; observaciones = "Control E2E"; adherencia = "Alta"; planId = [guid]::NewGuid()
}
if ($r.Status -eq 200) { Ok "Evaluación registrada" } else { Falla "Registrar evaluación devolvió $($r.Status): $($r.Body)" }
Esperar-Hasta "ms-contratos generó y facturó el control adicional" {
    $c = Invocar GET "/contratos/api/pacientes/$pacienteSinCatering/controles" $admin $null
    $c.Status -eq 200 -and @($c.Body).Count -ge 1
} | Out-Null

# ----------------------------------------------------------------------------------------
Escribir-Paso "9. Pertenencia del paciente (claim paciente_id, S4)"
$r = Invocar PUT "/auth/usuarios/paciente/paciente" $nutri @{ pacienteId = $pacienteId }
if ($r.Status -eq 403) { Ok "Solo el admin vincula usuarios: nutricionista -> 403" } else { Falla "Vincular como nutricionista devolvió $($r.Status)" }
$r = Invocar PUT "/auth/usuarios/paciente/paciente" $admin @{ pacienteId = $pacienteId }
if ($r.Status -eq 200 -and $r.Body.pacienteId -eq $pacienteId) { Ok "Admin vinculó el usuario 'paciente' con $pacienteId" } else { Falla "Vincular paciente devolvió $($r.Status): $($r.Body)" }

# El vínculo se aplica desde el siguiente login: el token nuevo lleva paciente_id.
$pacienteVinculado = Login "paciente" (Obtener-Clave "paciente")
$r = Invocar GET "/pacientes/api/pacientes/$pacienteId" $pacienteVinculado $null
if ($r.Status -eq 200) { Ok "El paciente lee su propio registro -> 200" } else { Falla "El paciente leyendo su registro devolvió $($r.Status): $($r.Body)" }
$r = Invocar GET "/pacientes/api/pacientes/$pacienteId/evolucion" $pacienteVinculado $null
if ($r.Status -eq 200) { Ok "El paciente lee su evolución -> 200" } else { Falla "El paciente leyendo su evolución devolvió $($r.Status): $($r.Body)" }
$r = Invocar GET "/pacientes/api/pacientes/$pacienteSinCatering" $pacienteVinculado $null
if ($r.Status -eq 403) { Ok "El paciente leyendo a otro paciente -> 403" } else { Falla "El paciente leyendo a otro paciente devolvió $($r.Status)" }
$r = Invocar GET "/pacientes/api/pacientes" $pacienteVinculado $null
if ($r.Status -eq 403) { Ok "El paciente listando pacientes -> 403 (matriz del Gateway)" } else { Falla "El paciente listando pacientes devolvió $($r.Status)" }

# La misma pertenencia en cada servicio que el paciente puede leer (S4).
foreach ($caso in @(
        @{ Nombre = "sus entregas (ms-pacientes)"; Propia = "/pacientes/api/pacientes/$pacienteId/entregas"; Ajena = "/pacientes/api/pacientes/$pacienteSinCatering/entregas" },
        @{ Nombre = "sus facturas (ms-contratos)"; Propia = "/contratos/api/pacientes/$pacienteId/facturas"; Ajena = "/contratos/api/pacientes/$pacienteSinCatering/facturas" },
        @{ Nombre = "su calendario (ms-catering)"; Propia = "/catering/calendarios/paciente/$pacienteId"; Ajena = "/catering/calendarios/paciente/$pacienteSinCatering" },
        @{ Nombre = "sus planes (ms-plan-nutricional)"; Propia = "/plan-nutricional/planes/paciente/$pacienteId"; Ajena = "/plan-nutricional/planes/paciente/$pacienteSinCatering" })) {
    $r = Invocar GET $caso.Propia $pacienteVinculado $null
    if ($r.Status -eq 200) { Ok "El paciente lee $($caso.Nombre) -> 200" } else { Falla "El paciente leyendo $($caso.Nombre) devolvió $($r.Status): $($r.Body)" }
    $r = Invocar GET $caso.Ajena $pacienteVinculado $null
    if ($r.Status -eq 403) { Ok "El paciente leyendo lo de otro paciente en $($caso.Nombre) -> 403" } else { Falla "Lo ajeno en $($caso.Nombre) devolvió $($r.Status)" }
}

# ----------------------------------------------------------------------------------------
Escribir-Paso "10. Correlación (H3): X-Correlation-Id de punta a punta"
# En 7 el valor de una cabecera es string[]; en 5.1, string. @(...)[0] sirve para ambos.
$correlacion = "e2e-" + [guid]::NewGuid().ToString("N").Substring(0, 12)
$r = Invocar GET "/catering/calendarios/paciente/$pacienteId" $admin $null $Gateway @{ "X-Correlation-Id" = $correlacion }
if (@($r.Headers["X-Correlation-Id"])[0] -eq $correlacion) { Ok "El gateway y ms-catering devuelven el mismo X-Correlation-Id" }
else { Falla "La respuesta no trae X-Correlation-Id = $correlacion" }
$r = Invocar GET "/catering/calendarios" $null $null $Gateway @{ "X-Correlation-Id" = "con espacios" }
if ($r.Status -eq 401 -and @($r.Headers["X-Correlation-Id"])[0] -match '^[A-Za-z0-9._-]{1,64}$') { Ok "Un id inválido se reemplaza, también en un 401" }
else { Falla "Un id inválido no se reemplazó (status $($r.Status))" }

# ----------------------------------------------------------------------------------------
Write-Host ""
if ($script:fallos -eq 0) {
    Write-Host "Flujo E2E completo: todas las verificaciones pasaron." -ForegroundColor Green
    exit 0
}
Write-Host "Flujo E2E con $script:fallos verificación(es) fallida(s)." -ForegroundColor Red
exit 1
