// EnviosService · puerto 5003 · el consumidor de la cola de envíos (R3, R4).
//   Por dentro: un BackgroundService que lee «notificaciones-envios», envía por EMAIL o SMS (simulados)
//               y registra cada resultado en Auditoría (gRPC, con Polly: R5).
//   Por fuera: endpoints REST de apoyo para probar y para el video (no pasan por el gateway):
//     GET  /enviadas                                        → lo que salió por cada canal
//     GET  /colas                                           → mensajes en la cola y en su DLQ
//     GET  /simulacion/canales                              → estado de la simulación
//     POST /simulacion/canales?canal=SMS&caido=true         → ese canal falla siempre (reintentos y DLQ)
//     POST /simulacion/canales?canal=EMAIL&tasaFallo=0.3    → falla el 30 % al azar (tasa de éxito por canal, R7)
//     POST /dlq/reprocesar                                  → devuelve los mensajes de la DLQ a la cola
//     GET  /slo                                             → Tarea 3: los dos SLO y el consumo de su presupuesto
//   Tarea 3: trazas a Jaeger (Observabilidad/Telemetria.cs) y métricas a CloudWatch cada 10 s, con los dos SLO.
using Amazon.CloudWatch;
using Amazon.Runtime;
using Amazon.SQS;
using EnviosService.Canales;
using EnviosService.Mensajeria;
using EnviosService.Observabilidad;
using EnviosService.Resiliencia;
using Notificaciones.Auditoria;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
    .MinimumLevel.Override("System.Net.Http", Serilog.Events.LogEventLevel.Warning)
    // Polly ya se registra con líneas propias (Resiliencia/ResilienciaGrpc.cs): su telemetría repetía cada evento con la traza completa.
    .MinimumLevel.Override("Polly", Serilog.Events.LogEventLevel.Fatal)
    .MinimumLevel.Override("Grpc", Serilog.Events.LogEventLevel.Warning)
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}")
    .CreateLogger();

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog();
var config = builder.Configuration;

// Cliente de SQS apuntando a LocalStack. Con AWS real se quita ServiceURL y se usan credenciales reales.
builder.Services.AddSingleton<IAmazonSQS>(_ => new AmazonSQSClient(
    new BasicAWSCredentials("test", "test"),
    new AmazonSQSConfig { ServiceURL = config["AWS:ServiceURL"], AuthenticationRegion = config["AWS:Region"] }));

// R5 · Auditoría con la misma tubería de Polly que el gateway (reintento + circuit breaker + timeout).
builder.Services.AddSingleton<EventosResiliencia>();
builder.Services.AddGrpcClient<AuditService.AuditServiceClient>(o => o.Address = new Uri(config["GrpcServicios:Auditoria"]!))
    .ConResiliencia("auditoria");

builder.Services.AddSingleton<SimulacionCanales>();
builder.Services.AddSingleton<BandejaSalida>();
builder.Services.AddSingleton<ICanal, CanalCorreo>();
builder.Services.AddSingleton<ICanal, CanalSms>();
builder.Services.AddSingleton<ControlDuplicados>();
builder.Services.AddSingleton<ReprocesadorDlq>();
builder.Services.AddHostedService<ConsumidorEnvios>();

// ── Tarea 3 · Observabilidad ──────────────────────────────────────────────
builder.Services.AgregarTelemetria(config, "envios");
builder.Services.AddSingleton<IAmazonCloudWatch>(_ => new AmazonCloudWatchClient(
    new BasicAWSCredentials("test", "test"),
    new AmazonCloudWatchConfig { ServiceURL = config["AWS:ServiceURL"], AuthenticationRegion = config["AWS:Region"] }));
builder.Services.AddSingleton<MetricasCloudWatch>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<MetricasCloudWatch>());

var app = builder.Build();

// Tarea 3 · los dos SLO y su consumo del presupuesto de error (README, sección «Observabilidad»).
//   SLO 1 · envío:     el 99 % de los intentos de envío sale bien          (malo = el canal falló)
//   SLO 2 · auditoría: el 95 % de las llamadas a Auditoría tarda < 500 ms   (malo = lenta o con error)
var sloEnvio = new VentanaSlo(config.GetValue("Slo:Envio", 0.99));
var sloAuditoria = new VentanaSlo(config.GetValue("Slo:Auditoria", 0.95));
var ultimoConsumo = new Dictionary<string, double> { ["envio"] = 0, ["auditoria"] = 0 };
var metricas = app.Services.GetRequiredService<MetricasCloudWatch>();
metricas.Declarar("Intentos", "IntentosFallidos", "IntentosEMAIL", "IntentosFallidosEMAIL", "IntentosSMS", "IntentosFallidosSMS",
    "NotificacionesEnviadas", "NotificacionesFallidas", "Auditorias", "AuditoriasLentas");
metricas.Derivadas = v =>
{
    double envio = sloEnvio.Consumo(v.GetValueOrDefault("IntentosFallidos"), v.GetValueOrDefault("Intentos"));
    double auditoria = sloAuditoria.Consumo(v.GetValueOrDefault("AuditoriasLentas"), v.GetValueOrDefault("Auditorias"));
    lock (ultimoConsumo) { ultimoConsumo["envio"] = envio; ultimoConsumo["auditoria"] = auditoria; }
    return [("ConsumoPresupuestoEnvio", envio), ("ConsumoPresupuestoAuditoria", auditoria)];
};

app.MapGet("/health", () => Results.Ok(new { estado = "ok", servicio = "EnviosService" }));
app.MapGet("/enviadas", (BandejaSalida b) => Results.Ok(b.Todas));
app.MapGet("/colas", async (ReprocesadorDlq dlq, CancellationToken ct) => Results.Ok(await dlq.ContarAsync(ct)));
app.MapGet("/metricas/resiliencia", (EventosResiliencia e) => Results.Ok(e.Resumen()));
app.MapGet("/simulacion/canales", (SimulacionCanales s) => Results.Ok(s.Resumen()));

app.MapPost("/simulacion/canales", (string canal, bool? caido, double? tasaFallo, SimulacionCanales s, ILogger<Program> log) =>
{
    canal = canal.Trim().ToUpperInvariant();
    if (canal is not ("EMAIL" or "SMS")) return Results.BadRequest(new { error = "canal debe ser EMAIL o SMS." });
    if (tasaFallo is < 0 or > 1) return Results.BadRequest(new { error = "tasaFallo va de 0 a 1." });
    s.Fijar(canal, caido ?? false, tasaFallo ?? 0);
    log.LogWarning("Simulación {Canal}: {Estado}", canal,
        caido == true ? "CAÍDO (cada envío falla)" : $"funcionando, falla el {(tasaFallo ?? 0) * 100:0} % al azar");
    return Results.Ok(s.Resumen());
});

app.MapGet("/slo", () =>
{
    lock (ultimoConsumo)
        return Results.Ok(new object[]
        {
            new { slo = "envio", objetivo = sloEnvio.Slo, descripcion = "intentos de envío que salen bien",
                  consumoPresupuesto = Math.Round(ultimoConsumo["envio"], 2), alarmaSi = "> 14.4 dos periodos seguidos" },
            new { slo = "auditoria", objetivo = sloAuditoria.Slo, descripcion = "llamadas a Auditoría en menos de 500 ms",
                  consumoPresupuesto = Math.Round(ultimoConsumo["auditoria"], 2), alarmaSi = "> 14.4 dos periodos seguidos" },
        });
});

app.MapPost("/dlq/reprocesar", async (ReprocesadorDlq dlq, CancellationToken ct) =>
    Results.Ok(new { devueltos = await dlq.ReprocesarAsync(ct) }));

Log.Information("EnviosService escuchando en http://localhost:5003");
app.Run();
