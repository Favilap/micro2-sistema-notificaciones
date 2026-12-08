#Requires -Version 7
# Probar-Proyecto.ps1 · autoverificación del Sistema de Notificaciones (R1 a R5)
# Uso (PowerShell 7, desde la carpeta del proyecto, con «docker compose up -d --build» ya hecho en Infrastructure):
#     .\Probar-Proyecto.ps1
# Tarda cerca de dos minutos: espera a la DLQ (3 intentos × 10 s) y apaga y enciende Plantillas.
param(
    [string]$Gateway = "http://localhost:5000",
    [string]$Envios = "http://localhost:5003",
    [string]$ContenedorPlantillas = "sn-plantillas-grpc",
    [string]$ContenedorLocalstack = "sn-localstack"
)

$script:pasa = 0
$script:total = 0

function Pedir([string]$metodo, [string]$url, $cuerpo = $null, [string]$token = "") {
    $h = @{}
    if ($token) { $h["Authorization"] = "Bearer $token" }
    $p = @{ Method = $metodo; Uri = $url; Headers = $h; SkipHttpErrorCheck = $true; TimeoutSec = 30 }
    if ($null -ne $cuerpo) { $p.Body = ($cuerpo | ConvertTo-Json -Depth 5); $p.ContentType = "application/json" }
    try { return Invoke-WebRequest @p } catch { return $null }
}

function Prueba([string]$nombre, [string]$req, [bool]$ok) {
    $script:total++
    if ($ok) { $script:pasa++; Write-Host ("PASA   {0}" -f $nombre) -ForegroundColor Green }
    else     { Write-Host ("FALLA  {0}   ({1})" -f $nombre, $req) -ForegroundColor Yellow }
}

function Notificar([string]$token, [int]$usuario, [string]$canal, [string]$tipo, [hashtable]$vars) {
    Pedir POST "$Gateway/api/v1/notificaciones" @{ usuarioId = $usuario; canal = $canal; tipo = $tipo; variables = $vars } $token
}

function Estado([string]$id, [string]$token) {
    $r = Pedir GET "$Gateway/api/v1/notificaciones/$id" $null $token
    if ($r -and $r.StatusCode -eq 200) { return $r.Content | ConvertFrom-Json }
    return $null
}

function EsperarEstado([string]$id, [string]$token, [string]$estado, [int]$segundos) {
    $fin = (Get-Date).AddSeconds($segundos)
    do {
        $e = Estado $id $token
        if ($e -and $e.estado -eq $estado) { return $e }
        Start-Sleep -Seconds 1
    } while ((Get-Date) -lt $fin)
    return $e
}

function Metricas() {
    $r = Pedir GET "$Gateway/metricas/notificaciones"
    if ($r -and $r.StatusCode -eq 200) { return $r.Content | ConvertFrom-Json }
    return $null
}

function Canal([string]$canal, [bool]$caido) { $null = Pedir POST "$Envios/simulacion/canales?canal=$canal&caido=$($caido.ToString().ToLower())" }

# ── Preparación ───────────────────────────────────────────────────────────
docker start $ContenedorPlantillas *> $null
foreach ($u in @("$Gateway/health", "$Envios/health")) {
    $s = Pedir GET $u
    if ($null -eq $s -or $s.StatusCode -ne 200) {
        Write-Host "No responde $u. Revise «docker compose ps» en la carpeta Infrastructure." -ForegroundColor Red
        exit 1
    }
}
$login = Pedir POST "$Gateway/api/auth/login" @{ email = "user@example.com"; clave = "Cliente2026!" }
if (-not $login -or $login.StatusCode -ne 200) { Write-Host "No se pudo iniciar sesión (POST /api/auth/login)." -ForegroundColor Red; exit 1 }
$token = ($login.Content | ConvertFrom-Json).token
Canal EMAIL $false; Canal SMS $false

try {
    # ── R1 · el endpoint, JWT y validación ───────────────────────────────
    $r = Notificar "" 2 EMAIL PEDIDO_ENVIADO @{ pedido = "1001"; dias = "3" }
    Prueba "1. Sin token, POST /api/v1/notificaciones responde 401" "R1" ($r -and $r.StatusCode -eq 401)

    $r = Notificar $token 2 FAX PEDIDO_ENVIADO @{ pedido = "1001"; dias = "3" }
    Prueba "2. Con un canal inválido responde 400" "R1" ($r -and $r.StatusCode -eq 400)

    $r = Notificar $token 2 EMAIL PEDIDO_ENVIADO @{ pedido = "1001" }
    Prueba "3. Si falta una variable de la plantilla responde 400 (Plantillas)" "R1 y R2" ($r -and $r.StatusCode -eq 400 -and $r.Content -match "dias")

    $r = Notificar $token 9999 EMAIL BIENVENIDA @{}
    Prueba "4. Con un usuario que no existe responde 404 (Usuarios)" "R2" ($r -and $r.StatusCode -eq 404)

    # ── R1 a R3 · de punta a punta ───────────────────────────────────────
    $r = Notificar $token 2 EMAIL PEDIDO_ENVIADO @{ pedido = "1001"; dias = "3" }
    $id = if ($r -and $r.StatusCode -eq 202) { ($r.Content | ConvertFrom-Json).id } else { "" }
    Prueba "5. Una solicitud válida responde 202 con un id" "R1" ($id -ne "")
    $e = if ($id) { EsperarEstado $id $token "ENVIADA" 20 } else { $null }
    Prueba "6. La notificación por EMAIL termina ENVIADA y auditada ($(if ($e) { $e.estado } else { '—' }))" "R2 y R3" ($e -and $e.estado -eq "ENVIADA")

    $r = Notificar $token 1 SMS CODIGO_VERIFICACION @{ codigo = "482913" }
    $id = if ($r -and $r.StatusCode -eq 202) { ($r.Content | ConvertFrom-Json).id } else { "" }
    $e = if ($id) { EsperarEstado $id $token "ENVIADA" 20 } else { $null }
    Prueba "7. La notificación por SMS (segundo canal) termina ENVIADA" "R3" ($e -and $e.estado -eq "ENVIADA")

    # ── R3 · cien seguidas ───────────────────────────────────────────────
    $m0 = Metricas
    $reloj = [Diagnostics.Stopwatch]::StartNew()
    $codigos = 1..100 | ForEach-Object {
        $canal = if ($_ % 2) { "EMAIL" } else { "SMS" }
        $r = Notificar $token 2 $canal PEDIDO_ENVIADO @{ pedido = "$(2000 + $_)"; dias = "2" }
        if ($r) { $r.StatusCode } else { 0 }
    }
    $msAceptar = $reloj.ElapsedMilliseconds
    $aceptadas = @($codigos | Where-Object { $_ -eq 202 }).Count
    $fin = (Get-Date).AddSeconds(60)
    do { Start-Sleep -Seconds 2; $m1 = Metricas } while ($m1 -and $m0 -and ($m1.enviadas - $m0.enviadas) -lt 100 -and (Get-Date) -lt $fin)
    $auditadas = if ($m1 -and $m0) { $m1.enviadas - $m0.enviadas } else { 0 }
    Prueba "8. Cien seguidas: $aceptadas aceptadas en $msAceptar ms y $auditadas auditadas como ENVIADA" "R3" ($aceptadas -eq 100 -and $auditadas -ge 100)

    # ── R4 · idempotencia: el mismo mensaje dos veces en la cola ──────────
    $dup = [guid]::NewGuid().ToString()
    $cuerpo = @{ EventId = $dup; UserId = 2; Destination = "user@example.com"; Channel = "EMAIL"; Type = "BIENVENIDA";
                 TemplateId = "BIENVENIDA/EMAIL"; Subject = "Bienvenido"; Body = "Mensaje duplicado de prueba";
                 RequestedAt = (Get-Date).ToUniversalTime().ToString("o") } | ConvertTo-Json -Compress
    $url = "http://localhost:4566/000000000000/notificaciones-envios"
    1..2 | ForEach-Object { docker exec $ContenedorLocalstack awslocal sqs send-message --queue-url $url --message-body $cuerpo *> $null }
    $e = EsperarEstado $dup $token "ENVIADA" 20
    Start-Sleep -Seconds 3
    $n = @((Pedir GET "$Envios/enviadas").Content | ConvertFrom-Json | Where-Object { $_.id -eq $dup }).Count
    Prueba "9. El mismo evento dos veces en la cola se envía UNA vez ($n)" "R4" ($e -and $e.estado -eq "ENVIADA" -and $n -eq 1)

    # ── R4 · DLQ ─────────────────────────────────────────────────────────
    Canal SMS $true
    $r = Notificar $token 2 SMS BIENVENIDA @{}
    $id = if ($r -and $r.StatusCode -eq 202) { ($r.Content | ConvertFrom-Json).id } else { "" }
    Write-Host "Canal SMS caído: esperando los 3 intentos (unos 30 s)…" -ForegroundColor DarkGray
    $e = if ($id) { EsperarEstado $id $token "FALLIDA" 50 } else { $null }
    $fin = (Get-Date).AddSeconds(20)
    do {
        Start-Sleep -Seconds 2
        $colas = (Pedir GET "$Envios/colas").Content | ConvertFrom-Json
        $enDlq = $colas.'notificaciones-envios-dlq (visibles)'
    } while ($enDlq -lt 1 -and (Get-Date) -lt $fin)
    Prueba "10. Con el SMS caído, la notificación queda FALLIDA (intento $($e.intento)) y su mensaje en la DLQ ($enDlq)" "R4" ($e -and $e.estado -eq "FALLIDA" -and $enDlq -ge 1)

    Canal SMS $false
    $null = Pedir POST "$Envios/dlq/reprocesar"
    $e = if ($id) { EsperarEstado $id $token "ENVIADA" 20 } else { $null }
    Prueba "11. Al reprocesar la DLQ con el SMS de vuelta, la notificación termina ENVIADA" "R4" ($e -and $e.estado -eq "ENVIADA")

    # ── R5 · Plantillas apagado: reintento y circuito ─────────────────────
    Write-Host "Apagando Plantillas ($ContenedorPlantillas)…" -ForegroundColor DarkGray
    docker stop $ContenedorPlantillas *> $null
    $r = Notificar $token 2 EMAIL BIENVENIDA @{}
    Prueba "12. Con Plantillas apagado responde $(if ($r) { $r.StatusCode } else { '—' }) después de reintentar" "R5" ($r -and $r.StatusCode -in 503, 504)

    # Se pide hasta ver un 503 «circuito abierto» RÁPIDO: la solicitud durante la cual el circuito se abre
    # ya gastó un intento de 1 s, así que esa no cuenta; las siguientes no llaman a Plantillas.
    $abierto = $false; $ms = 0
    for ($i = 0; $i -lt 8 -and -not ($abierto -and $ms -lt 500); $i++) {
        $reloj = [Diagnostics.Stopwatch]::StartNew()
        $r = Notificar $token 2 EMAIL BIENVENIDA @{}
        $ms = $reloj.ElapsedMilliseconds
        $abierto = $r -and $r.StatusCode -eq 503 -and $r.Content -match '"circuito"\s*:\s*"abierto"'
    }
    Prueba "13. El circuito se abre: 503 «circuito abierto» en $ms ms" "R5" ($abierto -and $ms -lt 500)

    Write-Host "Encendiendo Plantillas y esperando a que el circuito se cierre (15 s)…" -ForegroundColor DarkGray
    docker start $ContenedorPlantillas *> $null
    $cerro = $false
    $fin = (Get-Date).AddSeconds(45)
    while ((Get-Date) -lt $fin -and -not $cerro) {
        Start-Sleep -Seconds 3
        $r = Notificar $token 2 EMAIL BIENVENIDA @{}
        $cerro = $r -and $r.StatusCode -eq 202
    }
    Prueba "14. Con Plantillas de vuelta, el circuito se cierra y responde 202" "R5" ($abierto -and $cerro)
}
finally {
    Canal EMAIL $false; Canal SMS $false
    docker start $ContenedorPlantillas *> $null
}

Write-Host ""
$color = if ($script:pasa -eq $script:total) { "Green" } else { "Yellow" }
Write-Host ("Resultado: PASA {0}/{1}" -f $script:pasa, $script:total) -ForegroundColor $color
exit ([int]($script:pasa -ne $script:total))
