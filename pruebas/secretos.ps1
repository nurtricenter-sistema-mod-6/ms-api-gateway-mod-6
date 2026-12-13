# S6 (R-8): las contraseñas de los usuarios demo no están en el repositorio. Este archivo se
# incluye con ". $PSScriptRoot/secretos.ps1" y las toma de la variable de entorno CLAVE_<USUARIO>
# o, si no está, del .env del gateway (lo escribe scripts/generar-env.ps1).
function Obtener-Clave([string]$Usuario) {
    $variable = "CLAVE_" + $Usuario.ToUpperInvariant()
    $valor = [Environment]::GetEnvironmentVariable($variable)
    if ($valor) { return $valor }

    $archivo = Join-Path (Split-Path -Parent $PSScriptRoot) ".env"
    if (Test-Path $archivo) {
        foreach ($linea in Get-Content $archivo -Encoding UTF8) {
            if ($linea -match "^\s*$variable\s*=\s*(.*?)\s*$") { if ($Matches[1]) { return $Matches[1] } }
        }
    }
    throw "Falta $($variable): defínela o ejecuta scripts/generar-env.ps1 para crear $archivo."
}
