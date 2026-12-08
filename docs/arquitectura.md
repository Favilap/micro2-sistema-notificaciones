# Arquitectura · Sistema de Notificaciones Inteligente

Un cliente pide «avisar al usuario 2, por correo, que su pedido 1001 salió». El gateway valida, arma el texto y
pone la notificación en una cola; responde **202** sin esperar el envío. Un consumidor la envía por el canal
pedido y registra el resultado en Auditoría. Lo que falla tres veces termina en la DLQ.

```mermaid
flowchart LR
    C([Cliente<br/>Postman · Swagger]) -- "REST + JWT<br/>POST /api/v1/notificaciones" --> G

    subgraph SINC["Síncrono · gRPC (Polly: reintento + circuit breaker + timeout)"]
        G[ApiGateway.BFF<br/>:5000]
        U[UserService.gRPC<br/>:7002<br/>¿existe y está activo?]
        P[PlantillasService.gRPC<br/>:7005<br/>texto según tipo y canal]
        A[AuditoriaService.gRPC<br/>:7006<br/>registro de cada envío]
        G -- GetUser --> U
        G -- RenderTemplate --> P
        G -. "GetDelivery · GetStats" .-> A
    end

    subgraph ASINC["Asíncrono · SQS (LocalStack :4566)"]
        Q[[notificaciones-envios<br/>VisibilityTimeout 10 s]]
        DLQ[[notificaciones-envios-dlq]]
        Q -- "3 recepciones sin borrar<br/>(maxReceiveCount = 3)" --> DLQ
    end

    G -- "SendMessage<br/>NotificacionSolicitada" --> Q
    Q -- "long polling" --> E[EnviosService<br/>consumidor :5003<br/>idempotencia por id]
    E -- "canal EMAIL (simulado)" --> M1((Correo))
    E -- "canal SMS (simulado)" --> M2((SMS))
    E -- RegisterDelivery --> A

    U --- DB1[(UserDB)]
    A --- DB2[(AuditoriaDB)]
```

## Piezas

| Pieza | Puerto | Qué hace | Requisito |
|---|---|---|---|
| ApiGateway.BFF | 5000 | REST público con JWT y Swagger. Valida al destinatario (Usuarios), arma el texto (Plantillas) y publica en SQS. Responde 202 con el id. | R1, R2, R3, R5 |
| UserService.gRPC | 7002 | El del curso, sin cambios: `GetUser` dice si el destinatario existe y está activo. | R2 |
| PlantillasService.gRPC | 7005 | Nuevo. Contrato: [`Contratos/plantillas.proto`](../Contratos/plantillas.proto). | R2 |
| AuditoriaService.gRPC | 7006 | Nuevo. Contrato: [`Contratos/auditoria.proto`](../Contratos/auditoria.proto). Guarda cada envío en SQL Server y calcula las métricas. | R2, R4, R7 |
| Cola `notificaciones-envios` + DLQ | 4566 | SQS en LocalStack. Un mensaje recibido tres veces sin borrarse pasa a la DLQ. | R3, R4 |
| EnviosService (consumidor) | 5003 | Lee la cola, descarta duplicados, envía por correo o SMS (simulados) y registra en Auditoría. | R3, R4 |
| UserService (REST) | 5002 | Solo crea la base UserDB con los usuarios de prueba al arrancar. | — |

## Flujo de una notificación

1. `POST /api/v1/notificaciones` con `{ usuarioId, canal, tipo, variables }` y un JWT válido.
   Sin token → **401**. Datos inválidos → **400**.
2. El gateway llama a **Usuarios** (`GetUser`): si no existe → **404**; si está desactivado → **409**.
3. El gateway llama a **Plantillas** (`RenderTemplate`): si no hay plantilla → **404**; si falta una variable → **400**.
4. El gateway envía `NotificacionSolicitada` a la cola y responde **202** con el `id`. No espera el envío.
5. **EnviosService** recibe el mensaje. Si ese `id` ya se envió (duplicado), lo borra sin enviar.
6. Envía por el canal. Si sale bien, registra **ENVIADA** en Auditoría y borra el mensaje.
7. Si falla, no lo borra: SQS lo entrega otra vez a los 10 s. En el tercer intento fallido registra **FALLIDA**,
   y SQS lo pasa a la **DLQ**.
8. `GET /api/v1/notificaciones/{id}` consulta Auditoría: PENDIENTE, ENVIADA o FALLIDA.

## Resiliencia (R5)

Cada cliente gRPC (gateway → Usuarios, Plantillas y Auditoría; consumidor → Auditoría) pasa por la misma tubería
de Polly del curso: **reintento** (3, backoff exponencial con jitter desde 200 ms), **circuit breaker** (se abre 15 s
si falla el 50 % de al menos 5 llamadas en 30 s) y **timeout** de 1 s por intento. Con Plantillas apagado, el
gateway responde **503 «circuito abierto»** al instante en vez de esperar.
