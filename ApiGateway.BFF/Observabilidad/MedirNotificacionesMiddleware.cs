// Tarea 3 · Observabilidad · lo que el CLIENTE siente: cuánto tarda POST /api/v1/notificaciones.
// Mide cada solicitud y la entrega a MetricasCloudWatch, que cada 10 s publica LatenciaGatewayP50, P95 y P99.
// Cuenta además las aceptadas (202) y las que terminan en error 5xx.
using System.Diagnostics;

namespace ApiGateway.BFF.Observabilidad;

public class MedirNotificacionesMiddleware(RequestDelegate siguiente, MetricasCloudWatch metricas)
{
    public async Task InvokeAsync(HttpContext http)
    {
        if (http.Request.Method != "POST" || !http.Request.Path.StartsWithSegments("/api/v1/notificaciones"))
        {
            await siguiente(http);
            return;
        }

        var reloj = Stopwatch.StartNew();
        try
        {
            await siguiente(http);
        }
        finally
        {
            reloj.Stop();
            metricas.RegistrarLatencia("LatenciaGateway", reloj.Elapsed.TotalMilliseconds);
            if (http.Response.StatusCode == StatusCodes.Status202Accepted) metricas.Contar("NotificacionesAceptadas");
            if (http.Response.StatusCode >= 500) metricas.Contar("Errores5xx");
        }
    }
}
