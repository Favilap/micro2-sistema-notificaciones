// Tarea 3 · Observabilidad · el TABLERO del Sistema de Notificaciones (adaptado de ECommerceGRPC_Clase6).
//   GET /tablero        → la página (wwwroot/tablero.html): las cinco métricas, los dos SLO y el estado de las alarmas.
//   GET /tablero/datos  → lo que la página dibuja, leído de CloudWatch (LocalStack) con GetMetricData y DescribeAlarms.
// En AWS real el mismo tablero existe como dashboard de CloudWatch: lo crea Infrastructure/cloudformation/observabilidad.yml.
// LocalStack guarda el dashboard pero no lo dibuja; por eso el gateway sirve esta página con los mismos datos.
using Amazon.CloudWatch;
using Amazon.CloudWatch.Model;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ApiGateway.BFF.Observabilidad;

[ApiController]
[AllowAnonymous]
[ApiExplorerSettings(IgnoreApi = true)]
public class TableroController(IAmazonCloudWatch cloudWatch, IWebHostEnvironment entorno) : ControllerBase
{
    // Series que se leen de CloudWatch: (id, métrica, servicio, estadística).
    private static readonly (string Id, string Metrica, string Servicio, string Estadistica)[] Series =
    [
        ("aceptadas", "NotificacionesAceptadas", "gateway", "Sum"),
        ("enviadas", "NotificacionesEnviadas", "envios", "Sum"),
        ("fallidas", "NotificacionesFallidas", "envios", "Sum"),
        ("intEmail", "IntentosEMAIL", "envios", "Sum"),
        ("failEmail", "IntentosFallidosEMAIL", "envios", "Sum"),
        ("intSms", "IntentosSMS", "envios", "Sum"),
        ("failSms", "IntentosFallidosSMS", "envios", "Sum"),
        ("entregaP50", "LatenciaEntregaP50", "envios", "Maximum"),
        ("entregaP95", "LatenciaEntregaP95", "envios", "Maximum"),
        ("entregaP99", "LatenciaEntregaP99", "envios", "Maximum"),
        ("gatewayP50", "LatenciaGatewayP50", "gateway", "Maximum"),
        ("gatewayP95", "LatenciaGatewayP95", "gateway", "Maximum"),
        ("gatewayP99", "LatenciaGatewayP99", "gateway", "Maximum"),
        ("sloEnvio", "ConsumoPresupuestoEnvio", "envios", "Maximum"),
        ("sloAuditoria", "ConsumoPresupuestoAuditoria", "envios", "Maximum"),
    ];

    // Paneles de la página: (título, unidad, series que dibuja, métrica de su alarma o null).
    // «exitoEmail» y «exitoSms» no vienen de CloudWatch: se calculan aquí con los intentos de cada canal.
    private static readonly (string Titulo, string Unidad, string[] Series, string? Alarma)[] Paneles =
    [
        ("1 · Notificaciones aceptadas (202, cada 10 s)", "", ["aceptadas"], null),
        ("2 · Notificaciones enviadas (cada 10 s)", "", ["enviadas"], null),
        ("3 · Notificaciones fallidas → DLQ (cada 10 s)", "", ["fallidas"], null),
        ("4 · Tasa de éxito por canal (intentos)", "%", ["exitoEmail", "exitoSms"], null),
        ("5 · Latencia de entrega P50 / P95 / P99", "ms", ["entregaP50", "entregaP95", "entregaP99"], null),
        ("Latencia del gateway P50 / P95 / P99 (POST)", "ms", ["gatewayP50", "gatewayP95", "gatewayP99"], null),
        ("SLO 1 · consumo del presupuesto (envío ≥ 99 %)", "×", ["sloEnvio"], "ConsumoPresupuestoEnvio"),
        ("SLO 2 · consumo del presupuesto (auditoría < 500 ms al 95 %)", "×", ["sloAuditoria"], "ConsumoPresupuestoAuditoria"),
    ];

    [HttpGet("/tablero")]
    public IActionResult Pagina() =>
        PhysicalFile(Path.Combine(entorno.ContentRootPath, "wwwroot", "tablero.html"), "text/html; charset=utf-8");

    [HttpGet("/tablero/datos")]
    public async Task<IActionResult> Datos(CancellationToken ct)
    {
        var fin = DateTime.UtcNow;
        var datos = await cloudWatch.GetMetricDataAsync(new GetMetricDataRequest
        {
            MetricDataQueries = Series.Select(s => new MetricDataQuery
            {
                Id = s.Id.ToLowerInvariant(),
                MetricStat = new MetricStat
                {
                    Metric = new Metric
                    {
                        Namespace = MetricasCloudWatch.EspacioNombres, MetricName = s.Metrica,
                        Dimensions = [new Dimension { Name = "Servicio", Value = s.Servicio }],
                    },
                    Period = 10, Stat = s.Estadistica,
                },
            }).ToList(),
            StartTime = fin.AddMinutes(-5), EndTime = fin.AddSeconds(10),
        }, ct);
        var alarmas = await cloudWatch.DescribeAlarmsAsync(new DescribeAlarmsRequest(), ct);

        // Puntos (hora, valor) de cada serie, en orden de tiempo.
        var puntos = Series.ToDictionary(s => s.Id, s =>
        {
            var r = datos.MetricDataResults?.FirstOrDefault(x => x.Id == s.Id.ToLowerInvariant());
            // En el SDK v4 las listas vacías llegan como null.
            return r is null ? [] : (r.Timestamps ?? []).Zip(r.Values ?? [], (t, v) => new Punto(t, v)).OrderBy(p => p.T).ToList();
        });
        puntos["exitoEmail"] = Exito(puntos["intEmail"], puntos["failEmail"]);
        puntos["exitoSms"] = Exito(puntos["intSms"], puntos["failSms"]);

        var listaAlarmas = (alarmas.MetricAlarms ?? []).Select(a => new
        {
            nombre = a.AlarmName, estado = a.StateValue?.Value, motivo = a.StateReason,
            descripcion = a.AlarmDescription, metrica = a.MetricName, umbral = a.Threshold,
            desde = a.StateUpdatedTimestamp,
        }).ToList();

        return Ok(new
        {
            hora = fin,
            paneles = Paneles.Select(p => new
            {
                p.Titulo, p.Unidad,
                umbral = listaAlarmas.FirstOrDefault(a => a.metrica == p.Alarma)?.umbral,
                series = p.Series.Select(id => new { id, puntos = puntos[id].Select(x => new { t = x.T, v = x.V }) }),
            }),
            alarmas = listaAlarmas,
        });
    }

    private record Punto(DateTime T, double V);

    // % de intentos que salieron bien en cada periodo con intentos (los periodos sin intentos no tienen tasa).
    private static List<Punto> Exito(List<Punto> intentos, List<Punto> fallidos)
    {
        var f = fallidos.ToDictionary(p => p.T, p => p.V);
        return intentos.Where(p => p.V > 0)
            .Select(p => new Punto(p.T, Math.Round(100 * (1 - f.GetValueOrDefault(p.T) / p.V), 1))).ToList();
    }
}
