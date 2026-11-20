# chequeos-reglas.ps1 - PostToolUse (Edit|Write), also runnable by hand
# Deterministic grep for rule violations that are easy to recognise. It never blocks.
#   Hook mode: reads the hook JSON from stdin and checks only the edited file.
#   Manual:    powershell -File .claude/hooks/chequeos-reglas.ps1 -Todos
# The gateway is .NET only. The D7 clock rule is off: the gateway has no Domain or Application
# layer, and DateTime.UtcNow only sets the token expiry.
param([switch]$Todos)

$raiz = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path

$reglas = @(
    @{ Regla = 'D2 nunca Parse, siempre TryParse'; Ext = '.cs'
       Patron = '\b(Enum|Guid|int|Int32|long|Int64|decimal|double|DateTime|DateTimeOffset|DateOnly|TimeOnly)\.Parse\b' }
    @{ Regla = 'A5 todo exito es 200 (sin 201/204) y no se usa 422'; Ext = '.cs'
       Patron = '\bStatusCode\(\s*(201|204|422)\s*\)|\b(CreatedAtAction|CreatedAtRoute|Created|NoContent|UnprocessableEntity)\(|Status(201Created|204NoContent|422UnprocessableEntity)' }
)

# Tests, build output and the Claude config are out of scope.
$excluir = '[\\/](tests?|bin|obj|\.claude|pruebas)[\\/]|\.Tests[\\/]|Tests?\.cs$'
$comentario = '^\s*(//|\*|/\*)'

function Test-Archivo([string]$ruta) {
    $ext = [IO.Path]::GetExtension($ruta)
    if ($ext -ne '.cs') { return @() }
    if ($ruta -match $excluir) { return @() }
    if (-not (Test-Path $ruta)) { return @() }
    $hallazgos = @()
    foreach ($r in $reglas) {
        foreach ($m in Select-String -Path $ruta -Pattern $r.Patron) {
            if ($m.Line -match $comentario -or $m.Line -match '`[^`]*\bParse\b[^`]*`') { continue }
            $rel = $ruta.Substring($raiz.Length).TrimStart('\', '/') -replace '\\', '/'
            $hallazgos += "- ${rel}:$($m.LineNumber) [$($r.Regla)] $($m.Line.Trim())"
        }
    }
    return $hallazgos
}

if ($Todos) {
    $archivos = Get-ChildItem -Path $raiz -Recurse -File -Include *.cs |
        Where-Object { $_.FullName -notmatch $excluir }
    $hallazgos = @($archivos | ForEach-Object { Test-Archivo $_.FullName })
    if ($hallazgos.Count -eq 0) { 'Sin hallazgos.' } else { "$($hallazgos.Count) hallazgo(s):"; $hallazgos }
    exit 0
}

try { $entrada = [Console]::In.ReadToEnd() | ConvertFrom-Json } catch { exit 0 }
$ruta = $entrada.tool_input.file_path
if (-not $ruta) { exit 0 }
$hallazgos = @(Test-Archivo ([IO.Path]::GetFullPath($ruta)))
if ($hallazgos.Count -gt 0) {
    @{
        hookSpecificOutput = @{
            hookEventName     = 'PostToolUse'
            additionalContext = "chequeos-reglas: posibles violaciones en el archivo editado (confirmalas contra la regla; si el codigo contradice un documento, aplica el protocolo de incoherencias):`n" + ($hallazgos -join "`n")
        }
    } | ConvertTo-Json -Depth 5
}
exit 0
