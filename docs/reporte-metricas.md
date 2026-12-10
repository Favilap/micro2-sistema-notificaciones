# Reporte de métricas · Sistema de Notificaciones (Tarea 3)

**Objetivo.** Medir la latencia de `POST /api/v1/notificaciones` en el gateway, encontrar su tramo más caro con
las trazas y comprobar con números si un cambio la mejora, sin perder la garantía de entrega.

**Escenario y condiciones comparables.** Sistema completo en `docker compose` (9 contenedores) en el mismo equipo,
el 8 de diciembre de 2026, con unos minutos entre una corrida y la otra. La carga fue la misma las dos veces:
`Medir-Latencia.ps1` envía 200 `POST` seguidos (EMAIL, `BIENVENIDA`, usuario 2, sesión de admin), con 3 llamadas de
calentamiento que no se cuentan, y mide cada solicitud desde el cliente. Solo cambió una variable:
`CACHE_USUARIOS` (0 → 30 s).

**Problema identificado (Jaeger).** En cada solicitud el gateway llama a Usuarios (`GetUser`, que consulta
SQL Server) antes de Plantillas, porque la plantilla necesita el nombre del destinatario. En la traza, `GetUser`
tarda 2,5 ms y `RenderTemplate` 1,0 ms. `GetUser` es la llamada gRPC más larga, la única que va a una base de datos,
y se repite para el mismo usuario en cada notificación. El envío a SQS (4,8 ms) es más largo, pero no se puede
quitar: es lo que garantiza que la notificación quedó guardada antes del 202.

**Cambio realizado por el equipo.** Caché en memoria de usuarios en el gateway
(`Optimizacion:CacheUsuariosSegundos`, en `NotificacionesController.BuscarUsuario`). Mientras la entrada esté
vigente, el span `GetUser` desaparece de la traza y el span de entrada lleva `usuario.cache = acierto`.
Costo aceptado: un usuario desactivado puede seguir recibiendo notificaciones hasta 30 s.

| Latencia de `POST /api/v1/notificaciones` | Antes (sin caché) | Después (caché 30 s) | Diferencia | Cambio |
|---|---:|---:|---:|---:|
| Promedio | 47,7 ms | 42,7 ms | −5,0 ms | −10,5 % |
| **P50** | 39,0 ms | 34,3 ms | −4,7 ms | **−12,1 %** |
| P95 | 95,1 ms | 93,7 ms | −1,4 ms | −1,5 % |
| **P99** | 163,4 ms | 121,4 ms | −42,0 ms | **−25,7 %** |
| Máximo | 218,4 ms | 223,7 ms | +5,3 ms | +2,4 % |
| Errores | 0 / 200 | 0 / 200 | 0 | — |

**Interpretación técnica.** La solicitud típica (P50) baja unos 5 ms, que es lo que costaba la ida a Usuarios y a
SQL Server. La cola lenta (P99) baja 42 ms porque cada solicitud tiene un tramo de red y base de datos menos que
pueda demorarse. El P95 y el máximo casi no cambian, porque ahí pesan el envío a SQS y el arranque en frío de las
conexiones, que la caché no toca. Además se hizo **una sola corrida de cada lado**, así que diferencias de pocos
milisegundos en P95 y máximo están dentro del ruido; las mejoras de P50 y P99 son las que se pueden sostener.

**Contexto de operación (mismas fuentes).** Con `Generar-Carga.ps1` (3 notificaciones por segundo) el tablero
mostró 100 % de éxito en EMAIL y SMS, 0 mensajes en la DLQ y una latencia de entrega (de aceptada a enviada) de
P50 / P95 / P99 = 208 / 308 / 337 ms. Con `Forzar-Alarma.ps1` (SMS fallando el 30 %), el consumo del presupuesto del
SLO de envío llegó a 23,9 (umbral 14,4) y la alarma `Predictiva-SLO-Envio` pasó a `ALARM` a los 35 s, con la DLQ
todavía en 0. Es decir, avisó antes de que se perdiera una sola notificación. Volvió a `OK` 56 s después de quitar
la falla.

**Conclusión.** La caché de usuarios reduce la latencia del gateway en la mediana (−12 %) y sobre todo en la cola
(P99, −26 %), sin errores y sin tocar la garantía de entrega (el 202 sigue esperando a SQS). El siguiente paso
para confirmar P95 y máximo sería repetir varias corridas de cada lado y comparar la distribución.

**Evidencias.** [docs/medidas/antes.json](medidas/antes.json) ·
[docs/medidas/despues.json](medidas/despues.json) ·
[traza en Jaeger](capturas/jaeger-traza.png) · [tablero con carga](capturas/tablero-carga.png) ·
[alarma en ALARM](capturas/tablero-alarma.png) · [describe-alarms ALARM](evidencias/describe-alarms-ALARM.txt) /
[OK](evidencias/describe-alarms-OK.txt) · Detalle y costos en [COSTOS.md](../COSTOS.md).
Para reproducir: `.\Medir-Latencia.ps1 -Etiqueta antes`, luego `$env:CACHE_USUARIOS = "30"; docker compose up -d gateway`
(en `Infrastructure`) y `.\Medir-Latencia.ps1 -Etiqueta despues`.
