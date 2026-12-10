# Colección de Postman

| Archivo | Qué es |
|---|---|
| `Notificaciones.postman_collection.json` | 44 solicitudes en 10 carpetas, cada una con sus pruebas (assertions) |
| `Local.postman_environment.json` | Ambiente `Local (docker compose)`: URLs y los usuarios de demostración del README |
| `Correr-Postman.ps1` | Corre toda la colección con Newman, apagando y encendiendo Plantillas cuando hace falta |

Todas las rutas son las reales del gateway (`http://localhost:5000`) y de EnviosService (`http://localhost:5003`).
Los errores intencionales (401, 400, 403, 404, 503…) **pasan** la prueba cuando el sistema responde con el código
correcto. En los procesos asíncronos no basta con el 202: la colección consulta el estado hasta el resultado final,
con una espera acotada (por ejemplo, hasta 35 consultas cada 2 s para la DLQ).

| Carpeta | Qué prueba |
|---|---|
| 00 · Preparación | Gateway y EnviosService vivos; los dos canales funcionando |
| 01 · Autenticación (JWT) | Clave incorrecta → 401; login de Cliente y Admin (guarda `token` y `tokenAdmin`) |
| 02 · Usuarios | Cliente ve su usuario (200), no el de otro (403); usuario inexistente (404); sin token (401) |
| 03 · Validaciones y errores | Sin token, canal inválido, variable faltante, usuario y tipo inexistentes, id inválido |
| 04 · Punta a punta por EMAIL | 202 → consulta hasta **ENVIADA** en el intento 1 → el mensaje salió una sola vez por el canal |
| 05 · Punta a punta por SMS | Código de verificación por el segundo canal hasta **ENVIADA** |
| 06 · DLQ y reproceso | SMS caído → **FALLIDA** en el intento 3 → mensaje en la **DLQ** → canal reparado → reprocesar → **ENVIADA** |
| 07 · Health checks y métricas | `/health/live`, `/health/ready`, `/metricas/*`, `/tablero/datos`, `:5003/slo` |
| 08 · Circuit breaker | *Con Plantillas detenido:* 503/504 tras reintentar → 503 **circuito abierto** en < 500 ms con `Retry-After: 15`; readiness Unhealthy |
| 09 · Recuperación | *Con Plantillas encendido:* el circuito se cierra solo y la notificación termina ENVIADA |

## Correr todo con Newman (recomendado)

Requiere el sistema arriba (`cd Infrastructure; docker compose up -d --build`), PowerShell 7 y Node.js
(la primera vez `npx` descarga Newman). Desde la raíz del proyecto:

```powershell
.\postman\Correr-Postman.ps1
```

Tarda poco más de 1 minuto y termina con `Colección completa: SIN FALLAS`. Los reportes JUnit quedan en
`postman/resultados/`. Siempre vuelve a encender Plantillas al terminar, aunque algo falle.

**Evidencia:** [resultados/ejecucion-newman.txt](resultados/ejecucion-newman.txt), del 9 de diciembre de 2026 (Newman 6.2.3, Docker 29.8.0, sistema recién levantado con `docker compose up -d --build`). Tuvo **0 fallas** en las 3 etapas: 66 solicitudes ejecutadas (con las consultas repetidas) y 94 aserciones. La notificación llegó FALLIDA en el intento 3 con el mensaje en la DLQ, y el circuito abierto respondió en milisegundos con `Retry-After: 15`.

## Correr en Postman (interfaz)

1. *Import* → los dos archivos `.json` → elegir el ambiente **Local (docker compose)** arriba a la derecha.
2. *Run collection* con las carpetas **00 a 07** marcadas.
3. `docker stop sn-plantillas-grpc` → *Run* de la carpeta **08**.
4. `docker start sn-plantillas-grpc` → *Run* de la carpeta **09**.

Las consultas repetidas («Consultar hasta…», «Repetir hasta…») usan `pm.execution.setNextRequest` con el id de la
propia solicitud, así que funcionan con *Run* (Collection Runner) y no con el botón *Send* de una sola solicitud.
