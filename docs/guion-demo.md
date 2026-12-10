# Guion del video (máximo 5 minutos)

El video tiene que mostrar cuatro cosas: **una solicitud de punta a punta**, **un fallo que llega a la DLQ**,
**el circuito abierto** y **el pipeline en verde**. Todo se hace con la colección de Postman (`postman/`), Jaeger,
el tablero y la pestaña Actions de GitHub. No se programa nada en vivo.

## Antes de grabar (10 minutos)

1. Cerrar todo lo que no se va a mostrar (correo, chats, notificaciones de Windows) y subir el tamaño de letra de
   Postman y del navegador (Ctrl + `+`).
2. Levantar el sistema y comprobar que está sano:
   ```powershell
   cd Infrastructure
   docker compose up -d --build
   docker compose ps          # 9 servicios Up; sn-localstack y sn-sqlserver (healthy)
   cd ..
   .\postman\Correr-Postman.ps1   # ensayo completo: debe terminar «SIN FALLAS». Deja datos en el tablero.
   ```
3. En Postman: importar `postman/Notificaciones.postman_collection.json` y `postman/Local.postman_environment.json`,
   elegir el ambiente **Local (docker compose)** y correr la carpeta **01 · Autenticación** (deja el token puesto).
4. Dejar abiertas estas pestañas, en este orden:
   - Postman, con la colección desplegada.
   - http://localhost:16686 (Jaeger, servicio `gateway`).
   - http://localhost:5000/tablero
   - GitHub → repositorio → **Actions** → la última ejecución de `ci` en verde, abierta.
   - Una terminal de PowerShell en la raíz del proyecto (para apagar y encender Plantillas).
5. Grabar con OBS Studio (Fuente: «Captura de pantalla», 1080p) o con la Barra de juegos de Windows (Win + Alt + R).

## Guion

| Tiempo | Pantalla | Qué hacer | Qué decir (resumen) |
|---|---|---|---|
| 0:00–0:25 | README (diagrama) | Mostrar el diagrama de arquitectura | «Es un sistema de notificaciones: recibe la solicitud por REST y la envía de forma asíncrona por EMAIL o SMS sin perder ninguna.» |
| 0:25–1:00 | README (diagrama) | Señalar cada pieza con el mouse | «El gateway valida el JWT y consulta Usuarios y Plantillas por gRPC. Deja el mensaje en SQS y responde 202. EnviosService consume la cola, envía y registra el resultado en Auditoría, también por gRPC. Si un mensaje falla 3 veces, termina en la DLQ.» |
| 1:00–1:50 | Postman | Carpeta **04 · Punta a punta por EMAIL**: enviar «Pedir notificación EMAIL → 202», mostrar el id; luego «Consultar hasta ENVIADA (EMAIL)» | «La solicitud responde 202 al instante, en estado PENDIENTE. Unos milisegundos después ya está ENVIADA, en el intento 1 y con la latencia medida.» |
| 1:50–2:15 | Jaeger | Buscar la traza más reciente de `gateway: POST api/v1/notificaciones` y abrirla | «Es una sola traza que cruza los cinco servicios. Incluso pasa a través de la cola: el span de envíos es hijo del span del gateway.» |
| 2:15–3:10 | Postman | Carpeta **06 · Fallo que llega a la DLQ**: usar *Run folder* (tarda ~40 s; mientras corre, explicar) | «Hacemos caer el canal SMS. La solicitud se acepta igual, porque el cliente no espera al canal. El consumidor lo intenta 3 veces, cada 10 s, y al tercer fallo SQS mueve el mensaje a la DLQ. La notificación queda FALLIDA y la consulta de colas muestra el mensaje en la DLQ. Reparamos el canal, reprocesamos la DLQ y termina ENVIADA: no se perdió.» Al terminar, mostrar los tests en verde y la respuesta de «El mensaje está en la DLQ». |
| 3:10–4:00 | Terminal + Postman | En la terminal: `docker stop sn-plantillas-grpc`. En Postman: *Run folder* **08 · Circuit breaker**. Mostrar la respuesta 503 con `"circuito": "abierto"` y el tiempo en ms | «Apagamos Plantillas. Polly reintenta con backoff exponencial y, con la mitad de las llamadas fallando, abre el circuito. Desde ahí el gateway responde 503 al instante, en pocos milisegundos, sin llamar al servicio caído, y con Retry-After de 15 s. El circuito de Usuarios sigue cerrado: cada servicio tiene el suyo.» |
| 4:00–4:20 | Terminal + Postman | `docker start sn-plantillas-grpc`; *Run folder* **09 · Recuperación** | «Encendemos Plantillas. A los 15 s el circuito queda medio abierto, la llamada de prueba sale bien y se cierra solo.» |
| 4:20–4:45 | GitHub Actions | La ejecución de `ci` en verde, con los jobs abiertos | «El pipeline compila los siete proyectos y corre las pruebas. Después publica la imagen de Plantillas en GHCR y le hace un smoke test con grpcurl. Si algo falla, abre un issue solo. Está en verde.» |
| 4:45–5:00 | Tablero | `http://localhost:5000/tablero` | «Todo queda medido: enviadas, fallidas, éxito por canal, latencia P50, P95 y P99, y las alarmas predictivas de los SLO. Gracias.» |

## Si algo sale mal durante la grabación

| Síntoma | Qué hacer |
|---|---|
| 401 en las solicitudes | El token venció: volver a correr **01 · Autenticación**. |
| 429 «Demasiadas solicitudes» | Se pasó el límite de login (10 por minuto): esperar un minuto. |
| La 08 no llega a «circuito abierto» | Revisar que Plantillas esté apagado (`docker ps`) y volver a correr la carpeta. |
| La 09 no vuelve a 202 | `docker start sn-plantillas-grpc` y esperar 15 s. |
| El SMS sigue fallando | En Postman, «Canal SMS funcionando» (carpeta 00). |

## Al terminar

```powershell
docker start sn-plantillas-grpc                  # por si quedó apagado
cd Infrastructure; docker compose down           # apaga todo SIN borrar los volúmenes (no usar -v)
```

Subir el video (YouTube como «No listado» o Drive con acceso por enlace), verificar que se abre en una ventana de
incógnito y pegar el enlace en Classroom junto con el del repositorio.
