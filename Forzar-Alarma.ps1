#Requires -Version 7
# Forzar-Alarma.ps1 · Tarea 3, paso 5 · fuerza un problema y muestra cómo la alarma predictiva pasa a ALARM y vuelve a OK.
#   1. El canal SMS falla el 30 % de los intentos y se envían SMS a ritmo constante.
#   2. Cada 5 s se mira la alarma Predictiva-SLO-Envio: en cuanto pasa a ALARM se guarda la salida de describe-alarms
#      (y cuántos mensajes hay en la DLQ: la alarma avisa antes de que se acumulen los fallos).
#   3. Se quita la falla y se sigue enviando hasta que la alarma vuelve a OK.
# La salida queda en docs/evidencias/describe-alarms-ALARM.txt y describe-alarms-OK.txt (para el README).
# Uso (PowerShell 7, desde la carpeta del proyecto): .\Forzar-Alarma.ps1
param(
    [double]$TasaFallo = 0.3,
    [int]$PorSegundo = 3,
    [int]$EsperaMaxima = 180,
    [string]$Alarma = "Predictiva-SLO-Envio",
    [string]$Gateway = "http://localhost:5000",
    [string]$Envios = "http://localhost:5003",
    [string]$ContenedorLocalstack = "sn-localstack"
)

$login = Invoke-RestMethod -Method Post "$Gateway/api/auth/login" -ContentType "application/json" `
    -Body (@{ email = "user@example.com"; clave = "Cliente2026!" } | ConvertTo-Json)
$h = @{ Authorization = "Bearer $($login.token)" }
$cuerpo = @{ usuarioId = 2; canal = "SMS"; tipo = "PEDIDO_ENVIADO"; variables = @{ pedido = "1001"; dias = "3" } } | ConvertTo-Json -Depth 3
$carpeta = Join-Path $PSScriptRoot "docs/evidencias"
New-Item -ItemType Directory -Force $carpeta | Out-Null

function EstadoAlarma() {
    (docker exec $ContenedorLocalstack awslocal cloudwatch describe-alarms --alarm-names $Alarma `
        --query "MetricAlarms[0].StateValue" --output text 2>$null).Trim()
}
function GuardarAlarmas([string]$nombre) {
    $salida = docker exec $ContenedorLocalstack awslocal cloudwatch describe-alarms `
        --query "MetricAlarms[].{Nombre:AlarmName,Estado:StateValue,Motivo:StateReason,Desde:StateUpdatedTimestamp}" --output table
    $salida | Set-Content -Encoding utf8 (Join-Path $carpeta $nombre)
    $salida | Write-Host
}
function EnviarUnSegundo() {
    $vuelta = [Diagnostics.Stopwatch]::StartNew()
    for ($k = 0; $k -lt $PorSegundo; $k++) {
        $null = Invoke-WebRequest -Method Post "$Gateway/api/v1/notificaciones" -ContentType "application/json" `
            -Headers $h -Body $cuerpo -SkipHttpErrorCheck
    }
    $resto = 1000 - $vuelta.ElapsedMilliseconds
    if ($resto -gt 0) { Start-Sleep -Milliseconds $resto }
}
function Esperar([string]$estado, [string]$fase) {
    $inicio = Get-Date
    while (((Get-Date) - $inicio).TotalSeconds -lt $EsperaMaxima) {
        1..5 | ForEach-Object { EnviarUnSegundo }
        $e = EstadoAlarma
        $slo = (Invoke-RestMethod "$Envios/slo") | Where-Object slo -eq "envio"
        $dlq = (Invoke-RestMethod "$Envios/colas")
        Write-Host ("{0,4:N0} s · {1} · alarma {2,-17} · consumo del presupuesto {3,6:N1} · DLQ {4}" -f `
            ((Get-Date) - $inicio).TotalSeconds, $fase, $e, $slo.consumoPresupuesto, ($dlq | ConvertTo-Json -Compress))
        if ($e -eq $estado) { return $true }
    }
    return $false
}

Write-Host "Estado inicial de $Alarma`: $(EstadoAlarma)"
try {
    $null = Invoke-RestMethod -Method Post "$Envios/simulacion/canales?canal=SMS&tasaFallo=$TasaFallo"
    Write-Host ("1 · SMS falla el {0:P0}. Enviando {1} SMS por segundo hasta que la alarma pase a ALARM…" -f $TasaFallo, $PorSegundo) -ForegroundColor Yellow
    if (Esperar "ALARM" "con falla ") { GuardarAlarmas "describe-alarms-ALARM.txt" }
    else { Write-Host "La alarma no pasó a ALARM en $EsperaMaxima s." -ForegroundColor Red }
}
finally {
    $null = Invoke-RestMethod -Method Post "$Envios/simulacion/canales?canal=SMS&tasaFallo=0"
}
Write-Host "2 · Falla quitada. Se sigue enviando hasta que la alarma vuelva a OK…" -ForegroundColor Green
if (Esperar "OK" "sin falla ") { GuardarAlarmas "describe-alarms-OK.txt" }
else { Write-Host "La alarma no volvió a OK en $EsperaMaxima s." -ForegroundColor Red }
Write-Host "Salidas en $carpeta. Avisos que recibió el tema SNS: docker exec $ContenedorLocalstack awslocal sqs receive-message --queue-url http://localhost:4566/000000000000/sn-alarmas-buzon --max-number-of-messages 10"
