#Requires -Version 7
# Generar-Carga.ps1 · Tarea 3 · pide notificaciones durante un rato para que el tablero, Jaeger y las alarmas tengan datos.
# Uso (PowerShell 7, desde la carpeta del proyecto, con «docker compose up -d --build» ya hecho en Infrastructure):
#     .\Generar-Carga.ps1                              → 3 notificaciones por segundo durante 90 s, mitad EMAIL y mitad SMS
#     .\Generar-Carga.ps1 -Canal SMS -Segundos 60      → solo SMS
#     .\Generar-Carga.ps1 -TasaFalloSms 0.3            → además, el canal SMS falla el 30 % de los intentos
# Al terminar deja los dos canales sin fallas simuladas.
# Límite del gateway: 300 notificaciones por minuto por usuario (5 por segundo). Por eso -PorSegundo llega hasta 5.
param(
    [int]$Segundos = 90,
    [ValidateRange(1, 5)][int]$PorSegundo = 3,
    [ValidateSet("MIX", "EMAIL", "SMS")][string]$Canal = "MIX",
    [double]$TasaFalloSms = 0,
    [string]$Gateway = "http://localhost:5000",
    [string]$Envios = "http://localhost:5003"
)

$login = Invoke-RestMethod -Method Post "$Gateway/api/auth/login" -ContentType "application/json" `
    -Body (@{ email = "user@example.com"; clave = "Cliente2026!" } | ConvertTo-Json)
$h = @{ Authorization = "Bearer $($login.token)" }

$null = Invoke-RestMethod -Method Post "$Envios/simulacion/canales?canal=SMS&tasaFallo=$TasaFalloSms"
Write-Host ("SMS falla el {0:P0} de los intentos. Carga: {1} notificación(es) por segundo durante {2} s, canal {3}." -f `
    $TasaFalloSms, $PorSegundo, $Segundos, $Canal)

# Dos tipos con sus variables (las plantillas las validan: faltar una variable da 400).
$tipos = @(
    @{ tipo = "PEDIDO_ENVIADO"; variables = @{ pedido = "1001"; dias = "3" } },
    @{ tipo = "BIENVENIDA"; variables = @{} }
)

$fin = (Get-Date).AddSeconds($Segundos)
$aceptadas = 0; $rechazadas = 0; $n = 0
try {
    while ((Get-Date) -lt $fin) {
        $vuelta = [Diagnostics.Stopwatch]::StartNew()
        for ($k = 0; $k -lt $PorSegundo; $k++) {
            $n++
            $c = if ($Canal -eq "MIX") { @("EMAIL", "SMS")[$n % 2] } else { $Canal }
            $t = $tipos[$n % $tipos.Count]
            $cuerpo = @{ usuarioId = 2; canal = $c; tipo = $t.tipo; variables = $t.variables } | ConvertTo-Json -Depth 3
            $r = Invoke-WebRequest -Method Post "$Gateway/api/v1/notificaciones" -ContentType "application/json" `
                -Headers $h -Body $cuerpo -SkipHttpErrorCheck
            if ($r.StatusCode -eq 202) { $aceptadas++ } else { $rechazadas++ }
        }
        Write-Host -NoNewline ("`rAceptadas: {0} · rechazadas por el gateway: {1} · quedan {2,3} s " -f `
            $aceptadas, $rechazadas, [int]($fin - (Get-Date)).TotalSeconds)
        $resto = 1000 - $vuelta.ElapsedMilliseconds
        if ($resto -gt 0) { Start-Sleep -Milliseconds $resto }
    }
}
finally {
    $null = Invoke-RestMethod -Method Post "$Envios/simulacion/canales?canal=SMS&tasaFallo=0"
    $null = Invoke-RestMethod -Method Post "$Envios/simulacion/canales?canal=EMAIL&tasaFallo=0"
    Write-Host ""
    Write-Host "Listo. Canales sin fallas simuladas. Tablero: http://localhost:5000/tablero · Jaeger: http://localhost:16686"
}
