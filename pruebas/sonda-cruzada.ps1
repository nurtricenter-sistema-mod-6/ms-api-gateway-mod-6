# Sonda cruzada del estándar de respuestas (D2, D2.1, A5) contra el sistema levantado.
#
# Envía, a través del Gateway, las mismas entradas inválidas a los seis servicios y comprueba
# que todos respondan igual: 400 ID_INVALIDO para un id mal formado, 400 <ENTIDAD>_NO_ENCONTRADO
# para un id inexistente, 403 ACCESO_DENEGADO para un recurso ajeno, 400 SOLICITUD_INVALIDA
# para un cuerpo ilegible, 415 para un Content-Type no soportado y 404 RECURSO_NO_ENCONTRADO
# para un path inexistente. Toda respuesta debe ser JSON {codigo, mensaje} y ninguna un 5xx.
#
# Imprime solo los casos que fallan y un total. No crea datos de negocio: el único cambio es
# el vínculo en memoria del usuario 'paciente' con un id aleatorio (se pierde al reiniciar).
#
# Uso (con el sistema levantado):
#   powershell -ExecutionPolicy Bypass -File pruebas/sonda-cruzada.ps1
param([string]$Gateway = "http://localhost:5000")

$ErrorActionPreference = "Stop"
$script:fallos = 0
. (Join-Path $PSScriptRoot "secretos.ps1")
$script:casos = 0

Add-Type -AssemblyName System.Net.Http
$script:http = New-Object System.Net.Http.HttpClient

# HttpClient y no Invoke-WebRequest: en PowerShell 5.1 este último pierde el cuerpo de algunos
# errores (respuestas con Content-Length de uvicorn), y la sonda necesita leer siempre el cuerpo.
function Enviar([string]$Metodo, [string]$Ruta, [string]$Token, [string]$Cuerpo = $null, [string]$ContentType = "application/json") {
    $solicitud = New-Object System.Net.Http.HttpRequestMessage ([System.Net.Http.HttpMethod]::new($Metodo)), "$Gateway$Ruta"
    if ($Token) { $solicitud.Headers.Authorization = New-Object System.Net.Http.Headers.AuthenticationHeaderValue "Bearer", $Token }
    if ($null -ne $Cuerpo -and $Cuerpo -ne "") {
        $solicitud.Content = New-Object System.Net.Http.StringContent $Cuerpo, ([System.Text.Encoding]::UTF8), $ContentType
    }
    try {
        $r = $script:http.SendAsync($solicitud).GetAwaiter().GetResult()
        $bytes = $r.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
        return @{ Status = [int]$r.StatusCode; Texto = [System.Text.Encoding]::UTF8.GetString($bytes) }
    } catch {
        return @{ Status = 0; Texto = $_.Exception.Message }
    }
}

# Comprueba status, cuerpo {codigo, mensaje} y que el código coincida con el patrón esperado.
function Esperar([string]$Caso, $Respuesta, [int]$Status, [string]$PatronCodigo) {
    $script:casos++
    $cuerpoError = $null
    try { $cuerpoError = $Respuesta.Texto | ConvertFrom-Json } catch { }
    $codigo = if ($cuerpoError) { $cuerpoError.codigo } else { $null }
    $okStatus = $Respuesta.Status -eq $Status
    $okCuerpo = $cuerpoError -and $codigo -and $cuerpoError.mensaje
    $okCodigo = $codigo -match "^($PatronCodigo)$"
    if (-not ($okStatus -and $okCuerpo -and $okCodigo)) {
        $script:fallos++
        $texto = if ($Respuesta.Texto) { $Respuesta.Texto.Substring(0, [Math]::Min(160, $Respuesta.Texto.Length)) } else { "(sin cuerpo)" }
        Write-Host "[FALLA] $Caso -> esperado $Status $PatronCodigo, obtenido $($Respuesta.Status): $texto" -ForegroundColor Red
    }
}

function Login([string]$Usuario, [string]$Password) {
    $r = Enviar POST "/auth/login" $null (@{ usuario = $Usuario; password = $Password } | ConvertTo-Json)
    if ($r.Status -ne 200) { throw "Login de '$Usuario' falló con $($r.Status)" }
    return ($r.Texto | ConvertFrom-Json).accessToken
}

$admin = Login "admin" (Obtener-Clave "admin")
$malFormado = "no-es-un-guid"
$inexistente = [guid]::NewGuid().ToString()

# Un recurso por servicio: lectura por id, y una creación para los cuerpos inválidos.
$servicios = @(
    @{ Nombre = "pacientes";         PorId = "/pacientes/api/pacientes/{id}";           Crear = "/pacientes/api/pacientes" },
    @{ Nombre = "contratos";         PorId = "/contratos/api/contratos/{id}";           Crear = "/contratos/api/contratos" },
    @{ Nombre = "plan-nutricional";  PorId = "/plan-nutricional/planes/{id}";           Crear = "/plan-nutricional/planes" },
    @{ Nombre = "catering";          PorId = "/catering/calendarios/{id}";              Crear = "/catering/calendarios" },
    @{ Nombre = "produccion";        PorId = "/produccion/api/ordenes/{id}";            Crear = "/produccion/api/ordenes" },
    @{ Nombre = "logistica";         PorId = "/logistica/api/rutas/{id}";               Crear = "/logistica/api/rutas" }
)

foreach ($s in $servicios) {
    $n = $s.Nombre
    Esperar "$n id mal formado" (Enviar GET ($s.PorId -replace "\{id\}", $malFormado) $admin) 400 "ID_INVALIDO"
    Esperar "$n id inexistente" (Enviar GET ($s.PorId -replace "\{id\}", $inexistente) $admin) 400 "[A-Z_]+_NO_ENCONTRAD[OA]"
    Esperar "$n cuerpo ilegible" (Enviar POST $s.Crear $admin '{"pacienteId":') 400 "SOLICITUD_INVALIDA"
    Esperar "$n campo con tipo incorrecto" (Enviar POST $s.Crear $admin '{"pacienteId": []}') 400 "SOLICITUD_INVALIDA|ID_INVALIDO|VALOR_INVALIDO"
    Esperar "$n Content-Type no soportado" (Enviar POST $s.Crear $admin "pacienteId=1" "text/plain") 415 "TIPO_DE_CONTENIDO_NO_SOPORTADO"
    Esperar "$n path inexistente" (Enviar GET "/$n/ruta-que-no-existe/x/y" $admin) 404 "RECURSO_NO_ENCONTRADO"
}

# Gateway: sus propios endpoints con el mismo estándar.
Esperar "gateway sin token" (Enviar GET "/pacientes/api/pacientes" $null) 401 "NO_AUTENTICADO"
Esperar "gateway login ilegible" (Enviar POST "/auth/login" $null '{"usuario":') 400 "SOLICITUD_INVALIDA"
Esperar "gateway login Content-Type" (Enviar POST "/auth/login" $null "usuario=admin" "text/plain") 415 "TIPO_DE_CONTENIDO_NO_SOPORTADO"
Esperar "gateway vínculo id mal formado" (Enviar PUT "/auth/usuarios/paciente/paciente" $admin '{"pacienteId":"x"}') 400 "ID_INVALIDO"
Esperar "gateway vínculo usuario inexistente" (Enviar PUT "/auth/usuarios/fantasma/paciente" $admin "{`"pacienteId`":`"$inexistente`"}") 400 "USUARIO_NO_ENCONTRADO"
Esperar "gateway path inexistente" (Enviar GET "/no-existe" $admin) 404 "RECURSO_NO_ENCONTRADO"

# Recurso ajeno (S4): el paciente vinculado a un id propio lee lo de otro paciente.
$propio = [guid]::NewGuid().ToString()
$ajeno = [guid]::NewGuid().ToString()
$r = Enviar PUT "/auth/usuarios/paciente/paciente" $admin "{`"pacienteId`":`"$propio`"}"
if ($r.Status -ne 200) { throw "Vincular el usuario paciente devolvió $($r.Status): $($r.Texto)" }
$paciente = Login "paciente" (Obtener-Clave "paciente")
foreach ($ruta in "/pacientes/api/pacientes/$ajeno", "/contratos/api/pacientes/$ajeno/facturas",
    "/catering/calendarios/paciente/$ajeno", "/plan-nutricional/planes/paciente/$ajeno") {
    Esperar "recurso ajeno $ruta" (Enviar GET $ruta $paciente) 403 "ACCESO_DENEGADO"
}

Write-Host ""
if ($script:fallos -eq 0) {
    Write-Host "Sonda cruzada: $($script:casos) casos, todos pasaron." -ForegroundColor Green
    exit 0
}
Write-Host "Sonda cruzada: $($script:fallos) de $($script:casos) casos fallaron." -ForegroundColor Red
exit 1
