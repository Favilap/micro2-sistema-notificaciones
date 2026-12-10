#Requires -Version 7
# Correr-Postman.ps1 · corre la colección completa con Newman (la versión de línea de comandos de Postman).
# Uso (desde la raíz del proyecto, con «docker compose up -d --build» ya hecho en Infrastructure):
#     .\postman\Correr-Postman.ps1
# Tarda cerca de 2 minutos. Las carpetas 08 y 09 necesitan Plantillas apagado y encendido: el script lo hace
# entre una corrida y otra, y SIEMPRE vuelve a encender Plantillas al final, aunque algo falle.
# Requiere Node.js (npx). La primera vez descarga Newman.
param(
    [string]$ContenedorPlantillas = "sn-plantillas-grpc",
    [string]$Resultados = (Join-Path $PSScriptRoot "resultados")
)

$coleccion = Join-Path $PSScriptRoot "Notificaciones.postman_collection.json"
$ambiente  = Join-Path $PSScriptRoot "Local.postman_environment.json"
$ambienteTmp = Join-Path ([IO.Path]::GetTempPath()) "sn-postman-ambiente.json"
New-Item -ItemType Directory -Force $Resultados | Out-Null

[string[]]$newman = if (Get-Command newman -ErrorAction SilentlyContinue) { , "newman" } else { "npx", "-y", "newman@6" }
if (-not (Get-Command $newman[0] -ErrorAction SilentlyContinue)) {
    Write-Host "No se encontró Newman ni npx. Instale Node.js (https://nodejs.org) o «npm install -g newman»." -ForegroundColor Red
    exit 1
}

# Devuelve $true solo si Newman terminó con código 0 y dejó su reporte JUnit.
function Correr([string]$etapa, [string]$ambienteEntrada, [string[]]$carpetas) {
    Write-Host "`n══ $etapa ══" -ForegroundColor Cyan
    $junit = Join-Path $Resultados "$etapa.xml"
    Remove-Item $junit -ErrorAction SilentlyContinue
    $a = [Collections.Generic.List[string]]::new()
    if ($newman.Count -gt 1) { $a.AddRange([string[]]$newman[1..($newman.Count - 1)]) }
    $a.AddRange([string[]]@("run", $coleccion, "-e", $ambienteEntrada, "--export-environment", $ambienteTmp,
              "-r", "cli,junit", "--reporter-junit-export", $junit))
    foreach ($c in $carpetas) { $a.Add("--folder"); $a.Add($c) }
    $global:LASTEXITCODE = 1
    try { & $newman[0] @a | Out-Host } catch { Write-Host $_ -ForegroundColor Red; return $false }
    return ($LASTEXITCODE -eq 0) -and (Test-Path $junit)
}

$fallos = 0
try {
    docker start $ContenedorPlantillas *> $null
    if (-not (Correr "1-funcional" $ambiente @(
        "00 · Preparación", "01 · Autenticación (JWT)", "02 · Usuarios (gateway → UserService.gRPC)",
        "03 · Validaciones y errores", "04 · Punta a punta por EMAIL", "05 · Punta a punta por SMS (segundo canal)",
        "06 · Fallo que llega a la DLQ y reproceso", "07 · Health checks y métricas"))) { $fallos++ }

    if (Test-Path $ambienteTmp) {
        Write-Host "`nDeteniendo Plantillas ($ContenedorPlantillas)…" -ForegroundColor DarkGray
        docker stop $ContenedorPlantillas *> $null
        if (-not (Correr "2-circuito" $ambienteTmp @("08 · Circuit breaker (con Plantillas DETENIDO)"))) { $fallos++ }

        Write-Host "`nEncendiendo Plantillas…" -ForegroundColor DarkGray
        docker start $ContenedorPlantillas *> $null
        if (-not (Correr "3-recuperacion" $ambienteTmp @("09 · Recuperación (con Plantillas ENCENDIDO)"))) { $fallos++ }
    }
    else { $fallos += 2; Write-Host "La etapa 1 no dejó el ambiente: no se corren las etapas 2 y 3." -ForegroundColor Yellow }
}
finally {
    docker start $ContenedorPlantillas *> $null
    Remove-Item $ambienteTmp -ErrorAction SilentlyContinue   # lleva el token: no se deja en disco
}

Write-Host ""
if ($fallos -eq 0) { Write-Host "Colección completa: SIN FALLAS (reportes JUnit en $Resultados)" -ForegroundColor Green }
else { Write-Host "Hubo fallas en $fallos de 3 etapas (ver arriba y $Resultados)" -ForegroundColor Yellow }
exit $fallos
