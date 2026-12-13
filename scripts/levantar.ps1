# Levanta el sistema completo NUR-TRICENTER (infraestructura + 6 microservicios).
# Uso:  ./scripts/levantar.ps1            -> levanta todo
#       ./scripts/levantar.ps1 -Bajar     -> detiene y elimina los contenedores
param([switch]$Bajar)

$raiz = Split-Path -Parent $PSScriptRoot
Set-Location $raiz

if ($Bajar) {
    docker compose -f docker-compose.sistema.yml down
    exit $LASTEXITCODE
}

# S6: los compose no tienen secretos por defecto; sin los .env no arrancan.
if (-not (Test-Path (Join-Path $raiz ".env"))) {
    Write-Host "Falta .env: generando los secretos del sistema (scripts/generar-env.ps1)..."
    & (Join-Path $PSScriptRoot "generar-env.ps1")
    if (-not $?) { exit 1 }
}

docker network inspect nurtricenter_net *> $null
if ($LASTEXITCODE -ne 0) {
    Write-Host "Creando la red nurtricenter_net..."
    docker network create nurtricenter_net | Out-Null
}

docker compose -f docker-compose.sistema.yml up -d --build
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host ""
Write-Host "Gateway:   http://localhost:5000"
Write-Host "Consul:    http://localhost:8500/ui"
Write-Host "RabbitMQ:  http://localhost:15672 (usuario y clave: RABBITMQ_USER y RABBITMQ_PASSWORD de .env)"
Write-Host "Usuarios demo: claves CLAVE_<ROL> de .env"
