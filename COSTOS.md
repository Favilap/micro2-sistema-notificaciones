# Costos de la observabilidad en AWS (Tarea 3)

Estimación mensual en **us-east-1** para **1 000 000 de notificaciones al mes** (unas 0,4 por segundo), con la misma
instrumentación que corre en LocalStack. Precios consultados el 8 de diciembre de 2026; las fuentes están al final.
Se muestran dos columnas: con la capa gratuita de la cuenta y sin ella (una cuenta que ya la gasta en otros sistemas).

## Supuestos

- **Trazas:** una traza por notificación (las de reintento cuelgan de la misma). Se consultan en la consola menos de
  1 millón de trazas al mes.
- **Métricas:** las que publica el sistema hoy son **23** métricas propias (combinación nombre + dimensión):
  gateway 5 (`NotificacionesAceptadas`, `Errores5xx`, `LatenciaGatewayP50/P95/P99`) y envíos 18 (10 contadores,
  6 percentiles de latencia de entrega y de auditoría, 2 de consumo del presupuesto).
- **PutMetricData:** en AWS real el periodo es 60 s (parámetro `Periodo=60` de la plantilla): 2 servicios × 43 200
  llamadas = 86 400 llamadas al mes.
- **Alarmas:** 2, de resolución estándar (60 s). **Dashboard:** 1.
- **Tablero propio** (`/tablero`): lee 15 métricas con `GetMetricData`. Abierto 8 h por día, 22 días, refrescando
  cada 60 s: 10 560 lecturas × 15 = 158 400 métricas pedidas.
- **SQS:** por notificación, 1 `SendMessage` + 1 `ReceiveMessage` + 1 `DeleteMessage` = 3 solicitudes, más el
  sondeo vacío del consumidor (long polling de 20 s: 129 600 al mes). Total ≈ 3,13 millones. Cada mensaje pesa
  menos de 64 KB (cuenta como una solicitud).
- **SNS:** solo los avisos de las alarmas (unos cientos al mes) al tema `sn-alarmas`, entregados a SQS o a correo.

## Costo mensual

| Concepto | Cantidad al mes | Precio unitario | Con capa gratuita | Sin capa gratuita | Fuente |
|---|---|---|---|---|---|
| X-Ray · trazas registradas | 1 000 000 | USD 5,00 por millón (100 000 gratis) | **4,50** | 5,00 | [1] |
| X-Ray · trazas consultadas | < 1 000 000 | USD 0,50 por millón (1 millón gratis) | 0,00 | 0,50 | [1] |
| CloudWatch · métricas propias | 23 | USD 0,30 por métrica (10 gratis) | **3,90** | 6,90 | [1] [2] |
| CloudWatch · `PutMetricData` | 86 400 llamadas | USD 0,01 por 1 000 (1 millón de llamadas gratis) | 0,00 | 0,86 | [1] |
| CloudWatch · alarmas estándar | 2 | USD 0,10 por alarma (10 gratis) | 0,00 | 0,20 | [1] [2] |
| CloudWatch · dashboard | 1 | USD 3,00 por dashboard (3 gratis) | 0,00 | 3,00 | [2] |
| CloudWatch · `GetMetricData` del tablero | 158 400 métricas | USD 0,01 por 1 000 métricas (sin capa gratuita) | **1,58** | 1,58 | [1] |
| SQS · cola estándar | 3,13 millones | USD 0,40 por millón (1 millón gratis) | **0,85** | 1,25 | [3] |
| SNS · avisos de alarma | < 1 000 | USD 0,50 por millón (1 millón gratis); entrega a SQS sin costo | 0,00 | 0,00 | [4] |
| **Total** | | | **≈ USD 10,83** | **≈ USD 19,29** | |

Lo que más pesa son las **trazas** y las **métricas propias**. Dos observaciones:

- Si el tablero refrescara cada 5 s (como en LocalStack) en vez de cada 60 s, `GetMetricData` subiría a unos
  USD 19 al mes: es la línea que más crece con el uso y la única sin capa gratuita.
- En AWS real CloudWatch calcula los percentiles por sí mismo. Publicar cada latencia una sola vez (con
  `StatisticValues` o el formato EMF) en vez de P50, P95 y P99 por separado ahorraría 6 de las 23 métricas
  (USD 1,80 al mes).

## Muestreo de trazas

Hoy se guarda el **100 %** de las trazas (`Telemetria__Muestreo=1`). Propuesta: **10 %** en producción.

| Muestreo | Trazas al mes | Con capa gratuita | Sin capa gratuita |
|---|---|---|---|
| 100 % | 1 000 000 | USD 4,50 | USD 5,00 |
| **10 %** | 100 000 | **USD 0,00** | **USD 0,50** |
| Ahorro | | USD 4,50 (100 %) | USD 4,50 (90 %) |

Por qué 10 %: con 1 millón al mes quedan unas 3 300 trazas por día, de sobra para ver dónde se va el tiempo y
para que el P95 de las trazas sea representativo. Las **métricas no se muestrean**: el tablero, los SLO y las alarmas
siguen contando el 100 % de las notificaciones. El riesgo es perder la traza de un error raro; para eso, en AWS
real se haría el muestreo en el ADOT Collector por cola (*tail sampling*), guardando siempre las trazas con error.

Cómo se prueba en el equipo: `$env:MUESTREO = "0.1"; docker compose up -d` (en `Infrastructure`). La decisión la
toma el gateway (la raíz) con el `traceId` y los demás servicios la heredan, así que nunca queda una traza a medias.

## Optimización medida (paso 6)

**Lentitud vista en Jaeger:** en cada `POST /api/v1/notificaciones` el gateway llama primero a Usuarios
(`GetUser`), que consulta SQL Server, y solo después a Plantillas, porque la plantilla necesita el nombre del
usuario. En la [traza abierta](docs/capturas/jaeger-traza.png) `GetUser` tarda 2,5 ms y `RenderTemplate` 1,0 ms:
es la llamada gRPC más larga y la única que toca una base de datos, y se repite para el mismo usuario en cada
notificación. (El tramo más largo del gateway es el envío a SQS, 4,8 ms, pero ese no se puede quitar: es la
garantía de que la notificación quedó guardada antes del 202.)

**Cambio:** una caché en memoria de usuarios en el gateway (`Optimizacion:CacheUsuariosSegundos`, interruptor
`CACHE_USUARIOS` del compose). Con 30 s, la llamada a Usuarios se salta mientras dure la entrada; en Jaeger el span
`→ /…UserService/GetUser` desaparece y el span de entrada lleva `usuario.cache = acierto`.
Precio: un usuario desactivado puede recibir notificaciones hasta 30 s más.

**Medición:** la misma carga antes y después: `Medir-Latencia.ps1` (200 `POST` seguidos, EMAIL, `BIENVENIDA`).

```powershell
.\Medir-Latencia.ps1 -Etiqueta antes                 # sin caché (por defecto)
cd Infrastructure; $env:CACHE_USUARIOS = "30"; docker compose up -d gateway; cd ..
.\Medir-Latencia.ps1 -Etiqueta despues               # con caché de 30 s
```

| Latencia de `POST /api/v1/notificaciones` | Antes (sin caché) | Después (caché 30 s) | Cambio |
|---|---|---|---|
| Promedio | 47,7 ms | 42,7 ms | −10,5 % |
| P50 | 39,0 ms | 34,3 ms | **−12,1 %** |
| P95 | 95,1 ms | 93,7 ms | −1,5 % |
| P99 | 163,4 ms | 121,4 ms | **−25,7 %** |
| Máximo | 218,4 ms | 223,7 ms | +2,4 % |
| Errores | 0 de 200 | 0 de 200 | |

Medido el 8 de diciembre de 2026 en el mismo equipo, con 200 `POST` cada vez
([antes.json](docs/medidas/antes.json), [despues.json](docs/medidas/despues.json)).

**Lectura:** la caché quita unos 5 ms de la solicitud típica (P50), que es lo que costaba ir a Usuarios y a SQL
Server, y recorta la cola lenta (P99, −42 ms): sin la llamada a Usuarios hay un tramo menos que puede tardar.
El P95 y el máximo casi no cambian; ahí pesan la cola SQS y el arranque en frío de las conexiones, que la caché no
toca. Es una sola corrida de cada lado: diferencias de pocos milisegundos en el P95 y el máximo están dentro del ruido.

## Fuentes

1. Amazon CloudWatch, precios (incluye X-Ray y la capa gratuita): https://aws.amazon.com/cloudwatch/pricing/
2. Dash0, «How AWS CloudWatch pricing works» (dashboards USD 3, alarmas USD 0,10 / 0,30, métricas por tramo), actualizado el 28 sep 2026: https://www.dash0.com/knowledge/how-aws-cloudwatch-pricing-works-metrics-logs-dashboards-more
3. Amazon SQS, precios (capa gratuita y regla de 64 KB): https://aws.amazon.com/sqs/pricing/ · tarifa de cola estándar USD 0,40 por millón: https://cloudburn.io/blog/amazon-sqs-pricing
4. Amazon SNS, precios (entrega a SQS sin costo por notificación): https://aws.amazon.com/sns/pricing/ · tarifa de publicación USD 0,50 por millón y 1 millón gratis: https://www.cloudzero.com/blog/aws-sns-pricing

Nota: la página oficial de CloudWatch muestra para las llamadas a la API tanto «USD 0,01 por millón» como, en sus
ejemplos, «USD 0,01 por 1 000». Aquí se usa la cifra más alta (USD 0,01 por 1 000) para no subestimar.
