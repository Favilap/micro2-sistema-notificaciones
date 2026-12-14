# Sistema de Notificaciones Inteligente

Proyecto final · *Microservicios Resilientes con .NET Core y AWS (Nivel 2)* · CPIC · 2026

Un servicio que recibe solicitudes de notificación por REST y las envía de forma asíncrona, sin perder ninguna.
Ejemplo: «avisar al usuario 2, por correo, que su pedido 1001 salió».

## Integrantes

| Nombre | Usuario de GitHub | Rol en el proyecto |
|---|---|---|
| Roger Benavides |rogerbenavides69-cell | DevOps  |
| Fabio Ávila Pérez | [Favilap](https://github.com/Favilap) | Líder técnico / Backend Developer |
| Rigoberto Arroyo Alvarado | [rigoarroyo](https://github.com/rigoarroyo) | Backend & Resilience 	 |
| Allan Arce González    |    [Allan-Arce](https://github.com/Allan-Arce)    | QA & Observability     |

## Arquitectura

```mermaid
flowchart LR
    C([Cliente]) -- "REST + JWT" --> G[ApiGateway.BFF :5000]
    G -- "gRPC GetUser" --> U[UserService.gRPC :7002]
    G -- "gRPC RenderTemplate" --> P[PlantillasService.gRPC :7005]
    G -. "gRPC GetDelivery · GetStats" .-> A[AuditoriaService.gRPC :7006]
    G -- "SQS SendMessage" --> Q[[notificaciones-envios]]
    Q -- "3 fallos" --> DLQ[[notificaciones-envios-dlq]]
    Q --> E[EnviosService :5003<br/>consumidor]
    E -- "EMAIL · SMS (simulados)" --> X((Destinatario))
    E -- "gRPC RegisterDelivery" --> A
```

El detalle (cada pieza, el flujo paso a paso y la resiliencia) está en [docs/arquitectura.md](docs/arquitectura.md).
Los contratos comentados están en [Contratos/plantillas.proto](Contratos/plantillas.proto) y
[Contratos/auditoria.proto](Contratos/auditoria.proto). Cada servicio lleva una copia en su carpeta `Protos/`.

| Carpeta | Qué es | Requisitos |
|---|---|---|
| `ApiGateway.BFF` | Gateway REST: JWT, Swagger, validación, publicación en SQS, Polly, health checks, métricas | R1, R2, R3, R5, R7 |
| `UserService.gRPC` | Usuarios del curso (sin cambios de contrato) | R2 |
| `PlantillasService.gRPC` | Plantillas por tipo y canal (nuevo) | R2 |
| `AuditoriaService.gRPC` | Registro de cada envío en SQL Server y cálculo de métricas (nuevo) | R2, R4, R7 |
| `EnviosService` | Consumidor de la cola: canales EMAIL y SMS, idempotencia, DLQ | R3, R4 |
| `UserService` | Usuarios REST del curso: solo crea `UserDB` con los usuarios de prueba | — |
| `Infrastructure` | `docker-compose.yml` y el script que crea la cola y su DLQ en LocalStack | — |

## Cómo levantar el sistema

Necesita Docker Desktop y PowerShell 7. Apague antes cualquier kit del curso, porque usan los mismos puertos.

```powershell
cd Infrastructure
docker compose up -d --build
docker compose ps
```

La primera vez tarda unos minutos. Está listo cuando `docker compose ps` muestra nueve servicios en `Up`,
`sn-localstack` y `sn-sqlserver` dicen `(healthy)`, y `http://localhost:5000/health/ready` responde `Healthy`.

- Swagger: http://localhost:5000/swagger
- Trazas (Jaeger): http://localhost:16686 · Tablero: http://localhost:5000/tablero (ver [Observabilidad](#observabilidad-tarea-3))
- Autoverificación de R1 a R5 (unos 2 minutos): `.\Probar-Proyecto.ps1` desde la raíz. Debe decir `PASA 14/14`.
- Colección de Postman (44 solicitudes con pruebas): `.\postman\Correr-Postman.ps1`. Ver [postman/README.md](postman/README.md).

## Usuarios de prueba

| Correo | Clave | Rol | Id en UserDB |
|---|---|---|---|
| admin@example.com | Admin2026! | Admin | 1 |
| user@example.com | Cliente2026! | Cliente | 2 |

## Endpoints

Todos van por el gateway (`http://localhost:5000`), salvo los de apoyo del consumidor (`:5003`).

| Método y ruta | Qué hace | Respuestas |
|---|---|---|
| `POST /api/auth/login` | Inicia sesión y devuelve el JWT | 200, 401 |
| `POST /api/v1/notificaciones` | Pide una notificación; responde sin esperar el envío | 202, 400, 401, 404, 409, 503 |
| `GET /api/v1/notificaciones/{id}` | Estado: PENDIENTE, ENVIADA o FALLIDA, con intento y latencia | 200, 400, 401 |
| `GET /api/v1/usuarios/{id}` | Un usuario (Admin: cualquiera; Cliente: solo él mismo) | 200, 401, 403, 404 |
| `GET /metricas/notificaciones` | R7: enviadas, fallidas, éxito por canal, latencia promedio, P50, P95 y P99 por tipo | 200 |
| `GET /metricas/resiliencia` | Intentos, reintentos y estado del circuito de cada servicio gRPC | 200 |
| `GET /metricas/protocolos` | Llamadas, errores y latencia por operación REST y gRPC | 200 |
| `GET /health/live` · `/health/ready` | Liveness del gateway · readiness de Usuarios, Plantillas y Auditoría | 200, 503 |
| `GET :5003/enviadas` | Lo que salió por cada canal (simulado) | 200 |
| `GET :5003/colas` | Mensajes en la cola y en la DLQ | 200 |
| `POST :5003/simulacion/canales?canal=SMS&caido=true` | Hace fallar un canal (también `tasaFallo=0.3`) | 200 |
| `POST :5003/dlq/reprocesar` | Devuelve los mensajes de la DLQ a la cola | 200 |

### Ejemplo de punta a punta

```powershell
$token = (Invoke-RestMethod -Method Post http://localhost:5000/api/auth/login -ContentType application/json `
  -Body '{"email":"user@example.com","clave":"Cliente2026!"}').token

$r = Invoke-RestMethod -Method Post http://localhost:5000/api/v1/notificaciones -Headers @{ Authorization = "Bearer $token" } `
  -ContentType application/json `
  -Body '{"usuarioId":2,"canal":"EMAIL","tipo":"PEDIDO_ENVIADO","variables":{"pedido":"1001","dias":"3"}}'
$r          # id, estado PENDIENTE, plantilla PEDIDO_ENVIADO/EMAIL

Invoke-RestMethod "http://localhost:5000/api/v1/notificaciones/$($r.id)" -Headers @{ Authorization = "Bearer $token" }
            # unos 200 ms después: estado ENVIADA, intento 1, latenciaMs
```

### Tipos de notificación

| Tipo | Canales | Variables (además de `nombre`, que pone el gateway) |
|---|---|---|
| `BIENVENIDA` | EMAIL, SMS | — |
| `PEDIDO_ENVIADO` | EMAIL, SMS | `pedido`, `dias` |
| `PAGO_RECHAZADO` | EMAIL, SMS | `pedido` |
| `CODIGO_VERIFICACION` | SMS | `codigo` |

## Cómo se cumple cada requisito

| # | Requisito | Dónde está | Cómo se ve |
|---|---|---|---|
| R1 | POST protegido con JWT y en Swagger | `ApiGateway.BFF/Controllers/NotificacionesController.cs` | Pruebas 1, 2 y 5 de `Probar-Proyecto.ps1` |
| R2 | Usuarios, Plantillas y Auditoría por gRPC | `Contratos/*.proto`, `PlantillasService.gRPC`, `AuditoriaService.gRPC` | Pruebas 3, 4 y 6 |
| R3 | Envío asíncrono por SQS, dos canales | `ApiGateway.BFF/Mensajeria`, `EnviosService/Mensajeria/ConsumidorEnvios.cs`, `EnviosService/Canales` | Pruebas 6, 7 y 8 (cien seguidas) |
| R4 | DLQ (`maxReceiveCount` = 3) e idempotencia por id | `Infrastructure/init/crear-recursos.sh`, `EnviosService/Mensajeria/ControlDuplicados.cs`, `RegisterDelivery` | Pruebas 9, 10 y 11 |
| R5 | Reintento con backoff exponencial y circuit breaker en todas las llamadas gRPC | `*/Resiliencia/ResilienciaGrpc.cs` (gateway y consumidor) | Pruebas 12, 13 y 14 |
| R6 | Pipeline de GitHub Actions que compila, prueba y publica la imagen de Plantillas | `.github/workflows/ci.yml`, `Pruebas/` | Pestaña **Actions** del repositorio: la última ejecución de `ci` en verde |
| R7 | Métricas por canal y tipo, trazas, tablero y alarmas | `AuditGrpcService.GetStats`, `GET /metricas/notificaciones`, `*/Observabilidad/`, `Infrastructure/cloudformation/observabilidad.yml` | Sección [Observabilidad](#observabilidad-tarea-3) y [COSTOS.md](COSTOS.md) |

## Pipeline (R6)

`.github/workflows/ci.yml` corre en cada push a `main`, en cada pull request y con el botón «Run workflow»:

| Job | Qué hace |
|---|---|
| `compilar-y-probar` | Compila los siete proyectos de la solución y corre las pruebas de `Pruebas/` (xUnit): plantillas, armado del texto, errores gRPC, idempotencia y canales simulados |
| `imagen` | Construye la imagen de `PlantillasService.gRPC` y la publica en `ghcr.io/<dueño>/sn-plantillas-grpc` con la etiqueta del commit y `latest` |
| `smoke-test` | Arranca la imagen publicada y la prueba con `grpcurl`: health check `SERVING` y un `RenderTemplate` real |
| `alerta` | Solo si algo falla: abre un issue con el enlace a la ejecución |

Para correr las pruebas en su equipo: `dotnet test Pruebas/SistemaNotificaciones.Pruebas.csproj`.

## Observabilidad (Tarea 3)

```powershell
cd Infrastructure
docker compose up -d --build
```

| Dónde | Qué se ve |
|---|---|
| http://localhost:16686 | **Jaeger**: cada notificación es una sola traza, servicio por servicio (el papel de AWS X-Ray) |
| http://localhost:5000/tablero | **Tablero**: las cinco métricas, el consumo del presupuesto de los dos SLO y el estado de las dos alarmas |
| http://localhost:5003/slo | Los dos SLO y su consumo del presupuesto en este momento |

| Archivo | Qué hace |
|---|---|
| `*/Observabilidad/Telemetria.cs` | OpenTelemetry en gateway, Usuarios, Plantillas, Envíos y Auditoría: spans de entrada y de salida, a Jaeger por OTLP |
| `ApiGateway.BFF/Mensajeria/PublicadorNotificaciones.cs`, `EnviosService/Observabilidad/PropagacionTraza.cs` | Copian el `traceparent` en los atributos del mensaje SQS y lo leen al consumir: la traza **cruza la cola** |
| `*/Observabilidad/MetricasCloudWatch.cs` | Cada 10 s publican contadores y latencias (P50, P95 y P99) con `PutMetricData` |
| `EnviosService/Observabilidad/VentanaSlo.cs` | Consumo del presupuesto de cada SLO en una ventana de 1 minuto |
| `ApiGateway.BFF/Observabilidad/TableroController.cs`, `wwwroot/tablero.html` | El tablero (`/tablero` y `/tablero/datos`) |
| `Infrastructure/cloudformation/observabilidad.yml` | Observabilidad como código: tema SNS `sn-alarmas`, las dos alarmas predictivas y el dashboard de CloudWatch |
| `Generar-Carga.ps1`, `Forzar-Alarma.ps1`, `Medir-Latencia.ps1` | Carga para el tablero, la alarma forzada (paso 5) y la medición antes y después (paso 6) |

### Una notificación, una traza

`POST /api/v1/notificaciones` → **gateway** → Usuarios (gRPC) → Plantillas (gRPC) → `SQS enviar` (span productor) →
**envios** `SQS procesar` (span consumidor, hijo del productor) → Auditoría `GetDelivery` → canal EMAIL o SMS →
Auditoría `RegisterDelivery`. Son cinco servicios en la misma traza; Auditoría también la recibe dos veces.

![Trazas en Jaeger](docs/capturas/jaeger-lista.png)

Cada `gateway: POST api/v1/notificaciones` es una sola traza de 14 spans que pasa por los cinco servicios
(gateway, usuarios, plantillas, envios y auditoria). Las de 11 spans con un error en `envios` son intentos de SMS
que fallaron a propósito durante `Forzar-Alarma.ps1`: el reintento llega como otra recepción del mismo mensaje.

![Una traza abierta](docs/capturas/jaeger-traza.png)

La traza abierta muestra el cruce de la cola: `gateway SQS enviar` → `envios SQS procesar` (hijo del span del
gateway, aunque pasaron ~100 ms en SQS) → `Canal SMS enviar` → borrar el mensaje. En esta captura Jaeger marca
**Incomplete**: las llamadas gRPC (`GetUser`, `RenderTemplate`, `GetDelivery`, `RegisterDelivery`) aparecen sin
padre porque el cliente gRPC abre su propio span (`Grpc.Net.Client.GrpcOut`) y no se exportaba. Ya se corrigió en
`*/Observabilidad/Telemetria.cs` (`AddSource("Grpc.Net.Client")`): cada llamada cuelga ahora de su controlador o
de `SQS procesar`, con el nombre `gRPC /paquete.Servicio/Método`. También se dejaron de registrar los chequeos de
salud gRPC, que aparecían como trazas sueltas de 3 spans.

Para ver la traza partida (sin propagación): `$env:PROPAGAR = "false"; docker compose up -d gateway envios`.

### Tablero con carga

Las cinco métricas: **1** notificaciones aceptadas, **2** enviadas, **3** fallidas (DLQ), **4** tasa de éxito por canal
y **5** latencia de entrega P50 / P95 / P99 (de que el gateway la aceptó a que el canal la envió). Además, la latencia
del gateway P50 / P95 / P99 y el consumo del presupuesto de los dos SLO.
`GET /metricas/notificaciones` da las mismas cifras acumuladas desde Auditoría, con P50, P95 y P99 por tipo.

![Tablero con carga](docs/capturas/tablero-carga.png)

Con carga (`.\Generar-Carga.ps1`, 3 por segundo): 29 aceptadas y 28 enviadas en el periodo, 0 en la DLQ, 100 % de éxito
en EMAIL y SMS, latencia de entrega P50 / P95 / P99 = 208 / 308 / 337 ms, gateway 46 / 111 / 120 ms. Los dos SLO
gastan 0 y 0,3 veces su presupuesto, y las dos alarmas están en `OK`.

### Los dos SLO

| SLO | Métrica | Presupuesto | Por qué ese umbral |
|---|---|---|---|
| **1 · Envío:** el 99 % de los intentos de envío sale bien | `IntentosFallidos / Intentos` (EnviosService) | 1 % | Un intento fallido ya cuesta 10 s de espera (el visibility timeout) aunque el reintento salga bien. 99 % deja margen a un canal externo que falla de vez en cuando, y un 30 % de fallas lo rompe enseguida |
| **2 · Auditoría:** el 95 % de las llamadas a Auditoría responde en menos de 500 ms | `AuditoriasLentas / Auditorias` (lentas o con error) | 5 % | En el equipo Auditoría responde en pocos milisegundos; 500 ms es la mitad del timeout por intento de Polly (1 s). Pasar de ahí avisa antes de que Polly empiece a cortar llamadas |

**Consumo del presupuesto** = (tasa de fallas en la ventana) / (1 − SLO). Se publica cada 10 s como
`ConsumoPresupuestoEnvio` y `ConsumoPresupuestoAuditoria` y se ve en el tablero y en `GET :5003/slo`.
Consumo 1 = el presupuesto dura justo el mes; **14,4** = se acaba en unos dos días. Las dos alarmas suenan con
consumo > 14,4 en dos periodos seguidos: avisan por la **velocidad** del gasto, antes de romper el SLO.
En el proyecto la ventana es 1 minuto y el periodo 10 s para poder verlo en clase; en AWS real serían 1 hora y 60 s.

### Alarma forzada (paso 5)

`.\Forzar-Alarma.ps1` pone el SMS a fallar el 30 %, envía SMS hasta que `Predictiva-SLO-Envio` pasa a `ALARM`
(consumo ≈ 30), quita la falla y sigue hasta que vuelve a `OK`. Guarda `describe-alarms` en `docs/evidencias/`.

![Alarma en ALARM](docs/capturas/tablero-alarma.png)

Con el SMS fallando el 30 %, el consumo del presupuesto del SLO 1 subió a 16,2 (umbral 14,4) y
`Predictiva-SLO-Envio` pasó a `ALARM`, con 0 notificaciones en la DLQ: avisó antes de que se acumularan los fallos.

Salida de `.\Forzar-Alarma.ps1` (8 dic 2026, 3 SMS por segundo):

```text
Estado inicial de Predictiva-SLO-Envio: OK
1 · SMS falla el 30 %. Enviando 3 SMS por segundo hasta que la alarma pase a ALARM…
   7 s · con falla  · alarma OK    · consumo del presupuesto  5,3 · DLQ 0
  22 s · con falla  · alarma OK    · consumo del presupuesto 15,7 · DLQ 0
  28 s · con falla  · alarma OK    · consumo del presupuesto 23,9 · DLQ 0
  35 s · con falla  · alarma ALARM · consumo del presupuesto 23,9 · DLQ 0
2 · Falla quitada. Se sigue enviando hasta que la alarma vuelva a OK…
   7 s · sin falla  · alarma ALARM · consumo del presupuesto 24,2 · DLQ 0
  28 s · sin falla  · alarma ALARM · consumo del presupuesto 12,7 · DLQ 0
  48 s · sin falla  · alarma ALARM · consumo del presupuesto  3,8 · DLQ 0
  56 s · sin falla  · alarma OK    · consumo del presupuesto  3,8 · DLQ 0
```

`describe-alarms` en ALARM ([completo](docs/evidencias/describe-alarms-ALARM.txt)) y de vuelta en OK ([completo](docs/evidencias/describe-alarms-OK.txt)):

```text
|  Estado  |  Motivo             |  Nombre                    |
|  OK      |  Threshold Crossed  |  Predictiva-SLO-Auditoria  |
|  ALARM   |  Threshold Crossed  |  Predictiva-SLO-Envio      |   ← a los 35 s con la falla
|  OK      |  Threshold Crossed  |  Predictiva-SLO-Envio      |   ← 56 s después de quitarla
```

La alarma pasó a `ALARM` a los 35 s, con la DLQ en 0: ninguna notificación había agotado sus 3 intentos. Volvió a
`OK` cuando la ventana de 1 minuto dejó de tener fallas suficientes (consumo < 14,4 en dos periodos).

Al levantar desde cero, las dos alarmas ya existen:
`docker exec sn-localstack awslocal cloudwatch describe-alarms --query "MetricAlarms[].AlarmName"`.

### Qué cambiaría para enviar las trazas a X-Ray

El código no cambia: OpenTelemetry sigue exportando por OTLP. En lugar de Jaeger se pone el **ADOT Collector**
(AWS Distro for OpenTelemetry) con el exportador `awsxray`, y `Telemetria__Otlp` apunta a él. Hace falta además:
el propagador de X-Ray (o dejar W3C `traceparent`, que X-Ray ya acepta), un rol de IAM con `xray:PutTraceSegments`,
y bajar el muestreo (`Telemetria__Muestreo`, ver [COSTOS.md](COSTOS.md)). Las métricas y las alarmas ya usan el SDK
real de CloudWatch: basta quitar `AWS__ServiceURL` y desplegar la plantilla con `Periodo=60`.

## Decisiones de diseño

- **El texto viaja armado en el mensaje.** El gateway llama a Plantillas antes de encolar. Así el consumidor no
  depende de Plantillas, y un error de plantilla (400 o 404) se le dice al cliente en el momento, no después.
- **No se confirma lo que no quedó en la cola.** Si SQS no responde, el gateway devuelve 503, nunca un 202.
- **Idempotencia en dos capas.** El consumidor recuerda en memoria los ids que ya envió, y Auditoría
  (llave primaria `NotificacionId` en SQL Server) los recuerda aunque el consumidor se reinicie.
- **Lo último que falla registra FALLIDA.** En el intento 3, el consumidor registra el fallo en Auditoría y no
  borra el mensaje, así que SQS lo pasa a la DLQ. Al reprocesar la DLQ, Auditoría actualiza el registro a ENVIADA.
- **Arranque en caliente.** Usuarios y Auditoría hacen su primera consulta a la base antes de atender. Si no, esa
  consulta tarda más de 1 s (el timeout por intento de Polly) y la primera solicitud responde 504.

## Pendiente

- [x] R6 · Pipeline de GitHub Actions que compile, pruebe y publique la imagen de al menos un servicio (sesión 5).
- [x] R7 / Tarea 3 · Trazas, tablero, SLO, alarmas, costos y mejora medida (caché de usuarios: P50 −12 %, P99 −26 %, ver [COSTOS.md](COSTOS.md)).
- [x] Colección de Postman: [postman/](postman/README.md).
- [x] Reporte de métricas de una página: [docs/reporte-metricas.md](docs/reporte-metricas.md).
- [ ] Roles de los integrantes (tabla de arriba).
- [ ] Video de 5 minutos como máximo (guion en [docs/guion-demo.md](docs/guion-demo.md)).
