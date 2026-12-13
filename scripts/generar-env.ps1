# Genera el .env de la infraestructura y de los 6 microservicios con secretos aleatorios (S6, R-8).
#
# Ningún secreto se versiona: cada compose los lee de su .env y falla si falta uno. Este script
# los crea una sola vez y coherentes entre sí: el JWT y las credenciales de RabbitMQ son las
# mismas en los 7 archivos; cada base tiene su propia contraseña. También escribe el entorno de
# Postman con las claves demo (pruebas/postman/local.postman_environment.json).
#
# Uso (PowerShell 5.1 en Windows o 7 en cualquier SO):
#   pwsh -File scripts/generar-env.ps1            -> crea los .env que falten
#   pwsh -File scripts/generar-env.ps1 -Forzar    -> los regenera todos
#
# Ojo: PostgreSQL, SQL Server y RabbitMQ fijan la contraseña al crear su volumen. Con -Forzar hay
# que recrear los volúmenes: docker compose -f docker-compose.sistema.yml down -v (borra los datos).
param([switch]$Forzar)

$ErrorActionPreference = "Stop"
$gateway = Split-Path -Parent $PSScriptRoot
$raiz = Split-Path -Parent $gateway

# Alfanumérico: válido dentro de una URL amqp:// o postgresql://, de una cadena de conexión y
# de la política de complejidad de SQL Server (mayúscula, minúscula y dígito).
function Nueva-Clave([int]$Largo = 32) {
    $alfabeto = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789".ToCharArray()
    $generador = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    do {
        $bytes = New-Object byte[] $Largo
        $generador.GetBytes($bytes)
        $clave = -join ($bytes | ForEach-Object { $alfabeto[$_ % $alfabeto.Length] })
    } until ($clave -cmatch "[A-Z]" -and $clave -cmatch "[a-z]" -and $clave -match "[0-9]")
    return $clave
}

function Nuevo-Hex([int]$Bytes = 32) {
    $buffer = New-Object byte[] $Bytes
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($buffer)
    return -join ($buffer | ForEach-Object { $_.ToString("x2") })
}

# Si ya hay un .env del gateway y no se fuerza, se reutilizan sus compartidos: así un servicio
# nuevo (o un .env borrado) recibe los mismos valores que el resto.
function Leer-Env([string]$Archivo) {
    $valores = @{}
    if (Test-Path $Archivo) {
        foreach ($linea in Get-Content $Archivo -Encoding UTF8) {
            if ($linea -match "^\s*([A-Z_][A-Z0-9_]*)\s*=\s*(.*?)\s*$") { $valores[$Matches[1]] = $Matches[2] }
        }
    }
    return $valores
}

$previo = if ($Forzar) { @{} } else { Leer-Env (Join-Path $gateway ".env") }
function Valor([string]$Clave, [scriptblock]$Generar) {
    if ($previo.ContainsKey($Clave) -and $previo[$Clave]) { return $previo[$Clave] }
    return & $Generar
}

$compartidos = [ordered]@{
    JWT_SECRET        = Valor "JWT_SECRET" { Nuevo-Hex 32 }
    JWT_ISSUER        = "nurtricenter-gateway"
    JWT_AUDIENCE      = "nurtricenter-api"
    RABBITMQ_USER     = Valor "RABBITMQ_USER" { "nurtricenter" }
    RABBITMQ_PASSWORD = Valor "RABBITMQ_PASSWORD" { Nueva-Clave 32 }
}

function Escribir-Env([string]$Carpeta, [string]$Titulo, [System.Collections.Specialized.OrderedDictionary]$Propios) {
    $archivo = Join-Path $raiz (Join-Path $Carpeta ".env")
    if ((Test-Path $archivo) -and -not $Forzar) {
        Write-Host "   = $Carpeta/.env ya existe (se conserva; -Forzar para regenerarlo)"
        return
    }
    $lineas = @(
        "# $Titulo. Generado por ms-api-gateway/scripts/generar-env.ps1 el $(Get-Date -Format 'yyyy-MM-dd HH:mm').",
        "# No se versiona (S6). Compartidos: iguales en los 7 .env del sistema.")
    foreach ($par in $compartidos.GetEnumerator()) { $lineas += "$($par.Key)=$($par.Value)" }
    $lineas += "# Propios de este servicio."
    foreach ($par in $Propios.GetEnumerator()) { $lineas += "$($par.Key)=$($par.Value)" }
    # UTF-8 sin BOM: lo leen docker compose y pydantic-settings.
    [System.IO.File]::WriteAllLines($archivo, [string[]]$lineas, (New-Object System.Text.UTF8Encoding $false))
    Write-Host "   + $Carpeta/.env"
}

$claves = [ordered]@{}
foreach ($usuario in "admin", "nutricionista", "paciente", "cocina", "repartidor") {
    $nombre = "CLAVE_" + $usuario.ToUpperInvariant()
    $claves[$nombre] = Valor $nombre { Nueva-Clave 16 }
}

Write-Host "Generando los .env del sistema (secretos aleatorios)..."

$propiosGateway = [ordered]@{}
foreach ($par in $claves.GetEnumerator()) { $propiosGateway[$par.Key] = $par.Value }
$propiosGateway["PACIENTE_DEMO_ID"] = ""
$propiosGateway["LIMITE_LOGIN_POR_MINUTO"] = "60"
Escribir-Env "ms-api-gateway" "Infraestructura (Consul, RabbitMQ y gateway)" $propiosGateway

Escribir-Env "katering/ms-pacientes-evaluacion" "BC1 Pacientes y evaluación" ([ordered]@{ PACIENTES_DB_PASSWORD = Nueva-Clave 32 })
Escribir-Env "katering/ms-produccion-alimentos" "BC5 Producción de alimentos" ([ordered]@{ PRODUCCION_DB_PASSWORD = Nueva-Clave 32 })
Escribir-Env "elvis/ms-contratos-facturacion-modulo2" "BC3 Contratos y facturación" ([ordered]@{ CONTRATOS_DB_PASSWORD = Nueva-Clave 32 })
Escribir-Env "elvis/ms-logistica-entrega-modulo4" "BC6 Logística de entrega" ([ordered]@{ LOGISTICA_DB_PASSWORD = Nueva-Clave 32 })

# Los Python leen el mismo .env al correr en el host (pydantic-settings): DATABASE_URL apunta al
# puerto publicado de su base. En Docker, el compose fija DATABASE_URL hacia el contenedor.
$claveCatering = Nueva-Clave 32
Escribir-Env "luis/Repo-ms-catering" "BC4 Catering" ([ordered]@{
    CATERING_DB_PASSWORD = $claveCatering
    DATABASE_URL         = "postgresql+asyncpg://postgres:$claveCatering@localhost:5433/db_catering"
    APP_ENV              = "development"
    LOG_LEVEL            = "INFO"
})
$clavePlan = Nueva-Clave 32
Escribir-Env "luis/Repo-ms-plan-nutricional" "BC2 Plan nutricional" ([ordered]@{
    PLAN_NUTRICIONAL_DB_PASSWORD = $clavePlan
    DATABASE_URL                 = "postgresql+asyncpg://postgres:$clavePlan@localhost:5434/db_plan_nutricional"
    APP_ENV                      = "development"
    LOG_LEVEL                    = "INFO"
})

# Entorno de Postman con las claves demo y el usuario de RabbitMQ (no se versiona).
$plantilla = Join-Path $gateway "pruebas/postman/NUR-TRICENTER-Local.postman_environment.json"
$destino = Join-Path $gateway "pruebas/postman/local.postman_environment.json"
$entorno = Get-Content $plantilla -Raw -Encoding UTF8 | ConvertFrom-Json
$entorno.name = "NUR-TRICENTER Local"
$valoresGateway = Leer-Env (Join-Path $gateway ".env")
foreach ($v in $entorno.values) {
    switch -Regex ($v.key) {
        "^rabbitmq_usuario$" { $v.value = $valoresGateway["RABBITMQ_USER"] }
        "^rabbitmq_password$" { $v.value = $valoresGateway["RABBITMQ_PASSWORD"] }
        "^clave_(.+)$" { $v.value = $valoresGateway["CLAVE_" + $Matches[1].ToUpperInvariant()] }
    }
}
[System.IO.File]::WriteAllText($destino, ($entorno | ConvertTo-Json -Depth 5), (New-Object System.Text.UTF8Encoding $false))
Write-Host "   + ms-api-gateway/pruebas/postman/local.postman_environment.json"

Write-Host ""
Write-Host "Listo. Si las bases o RabbitMQ ya tenían volumen con otras contraseñas:"
Write-Host "   docker compose -f docker-compose.sistema.yml down -v   (borra los datos)"
