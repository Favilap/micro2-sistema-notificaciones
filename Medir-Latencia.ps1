#Requires -Version 7
# Medir-Latencia.ps1 · Tarea 3, paso 6 · ¿cuánto tarda POST /api/v1/notificaciones? Mide P50, P95 y P99.
# Envía N notificaciones seguidas (EMAIL, BIENVENIDA, al usuario 2), mide cada una desde el cliente y muestra los
# percentiles y un histograma. Con -Etiqueta guarda el resultado en docs/medidas/<etiqueta>.json para COSTOS.md.
# Uso (PowerShell 7, desde la carpeta del proyecto):
#     .\Medir-Latencia.ps1 -Etiqueta antes             → 200 solicitudes, sin caché de usuarios
#     (en Infrastructure: $env:CACHE_USUARIOS = "30"; docker compose up -d gateway)
#     .\Medir-Latencia.ps1 -Etiqueta despues           → la misma carga, con la caché
param(
    [ValidateRange(10, 290)][int]$Veces = 200,      # el gateway acepta 300 por minuto por usuario
    [string]$Etiqueta = "",
    [string]$Gateway = "http://localhost:5000"
)

# Se mide con el usuario admin: así una carga de Generar-Carga.ps1 (usuario cliente) no gasta su límite.
$login = Invoke-RestMethod -Method Post "$Gateway/api/auth/login" -ContentType "application/json" `
    -Body (@{ email = "admin@example.com"; clave = "Admin2026!" } | ConvertTo-Json)
$h = @{ Authorization = "Bearer $($login.token)" }
$cuerpo = @{ usuarioId = 2; canal = "EMAIL"; tipo = "BIENVENIDA"; variables = @{} } | ConvertTo-Json -Depth 3

# Calentamiento: las primeras llamadas abren las conexiones y no se cuentan.
1..3 | ForEach-Object {
    $null = Invoke-WebRequest -Method Post "$Gateway/api/v1/notificaciones" -ContentType "application/json" -Headers $h -Body $cuerpo -SkipHttpErrorCheck
}

$ms = [System.Collections.Generic.List[double]]::new()
$errores = 0
for ($i = 1; $i -le $Veces; $i++) {
    $reloj = [Diagnostics.Stopwatch]::StartNew()
    $r = Invoke-WebRequest -Method Post "$Gateway/api/v1/notificaciones" -ContentType "application/json" `
        -Headers $h -Body $cuerpo -SkipHttpErrorCheck
    $reloj.Stop()
    if ($r.StatusCode -ne 202) { $errores++ }
    $ms.Add($reloj.Elapsed.TotalMilliseconds)
    if ($i % 20 -eq 0) { Write-Host -NoNewline "." }
}
Write-Host ""

$orden = $ms | Sort-Object
function Percentil([int]$p) { $orden[[Math]::Max(0, [Math]::Ceiling($p / 100 * $orden.Count) - 1)] }
$p50 = Percentil 50; $p95 = Percentil 95; $p99 = Percentil 99
$prom = ($ms | Measure-Object -Average).Average

Write-Host ("Solicitudes: {0} · errores: {1}" -f $Veces, $errores)
Write-Host ("Promedio: {0,7:N1} ms" -f $prom)
Write-Host ("P50:      {0,7:N1} ms   (la mitad tarda menos que esto)" -f $p50) -ForegroundColor Green
Write-Host ("P95:      {0,7:N1} ms" -f $p95) -ForegroundColor Yellow
Write-Host ("P99:      {0,7:N1} ms   (lo que sufre 1 de cada 100 clientes)" -f $p99) -ForegroundColor Red
Write-Host ("Máximo:   {0,7:N1} ms" -f $orden[-1])
Write-Host ""
Write-Host "Histograma (cada # = 1 solicitud, hasta 60):"
$tramos = @(10, 20, 30, 50, 75, 100, 200, 500, [double]::MaxValue)
$desde = 0
foreach ($hasta in $tramos) {
    $n = @($ms | Where-Object { $_ -ge $desde -and $_ -lt $hasta }).Count
    $etq = if ($hasta -eq [double]::MaxValue) { "{0,5}+    ms" -f $desde } else { "{0,5}-{1,-4} ms" -f $desde, $hasta }
    if ($n -gt 0) { Write-Host ("  {0} {1,3} {2}" -f $etq, $n, ('#' * [Math]::Min($n, 60))) }
    $desde = $hasta
}

if ($Etiqueta) {
    $carpeta = Join-Path $PSScriptRoot "docs/medidas"
    New-Item -ItemType Directory -Force $carpeta | Out-Null
    $archivo = Join-Path $carpeta "$Etiqueta.json"
    [ordered]@{
        etiqueta = $Etiqueta; fecha = (Get-Date).ToString("s"); solicitudes = $Veces; errores = $errores
        promedioMs = [Math]::Round($prom, 1); p50Ms = [Math]::Round($p50, 1); p95Ms = [Math]::Round($p95, 1)
        p99Ms = [Math]::Round($p99, 1); maximoMs = [Math]::Round($orden[-1], 1)
    } | ConvertTo-Json | Set-Content -Encoding utf8 $archivo
    Write-Host "Guardado en $archivo"
}
