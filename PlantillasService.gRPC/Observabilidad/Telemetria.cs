// Tarea 3 · Observabilidad · TRAZAS con OpenTelemetry (mismo diseño que ECommerceGRPC_Clase6).
// Cada servicio registra «spans» (tramos con inicio, fin y atributos) y los envía a Jaeger por OTLP (jaeger:4317).
// Jaeger los junta por traceId y dibuja la cascada de una notificación: el mismo papel que cumple AWS X-Ray.
// Para enviarlos a X-Ray en AWS real no se toca este código: se pone un ADOT Collector (AWS Distro for
// OpenTelemetry) en lugar de Jaeger y se cambia solo la dirección de Telemetria:Otlp.
// Sin Telemetria:Otlp (pruebas, CI) no se registra nada: el servicio funciona igual.
using System.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace PlantillasService.gRPC.Observabilidad;

public static class Telemetria
{
    // Fuente de los spans propios (los que no crean ASP.NET Core ni HttpClient: publicar y consumir en SQS).
    public const string Fuente = "SistemaNotificaciones";
    public static readonly ActivitySource Actividades = new(Fuente);

    public static IServiceCollection AgregarTelemetria(this IServiceCollection services, IConfiguration config, string servicio)
    {
        var otlp = config["Telemetria:Otlp"];
        if (string.IsNullOrWhiteSpace(otlp)) return services;

        // Porcentaje de trazas que se guardan (COSTOS.md): 1 = todas. Se decide en la raíz y lo heredan los demás.
        double muestreo = config.GetValue("Telemetria:Muestreo", 1.0);

        services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(servicio))          // el nombre que muestra Jaeger
            .WithTracing(t => t
                .AddSource(Fuente)
                // El span que abre el cliente gRPC por cada llamada (Grpc.Net.Client.GrpcOut). Sin esta línea se crea
                // pero no se exporta, y en Jaeger las llamadas gRPC quedan sueltas («Incomplete», sin padre).
                .AddSource("Grpc.Net.Client")
                .AddProcessor(new NombreLlamadaGrpc())
                // Una llamada de SALIDA que no cuelga de ninguna solicitud (el sondeo de la cola cada 20 s, el envío
                // de métricas cada 10 s) no se registra: sería ruido. Lo demás sigue la decisión de su span padre.
                .SetSampler(new ParentBasedSampler(new SinSalidasSueltas(muestreo)))
                // Spans de ENTRADA: cada solicitud REST o gRPC que recibe este servicio (menos /health).
                // Los chequeos de salud (REST /health y gRPC grpc.health.v1.Health) no se registran: son ruido.
                .AddAspNetCoreInstrumentation(o => o.Filter = ctx =>
                    !ctx.Request.Path.StartsWithSegments("/health") && !ctx.Request.Path.StartsWithSegments(SaludGrpc))
                // Spans de SALIDA: cada llamada HTTP o gRPC que hace este servicio (gRPC y SQS van por HttpClient).
                .AddHttpClientInstrumentation(o =>
                {
                    o.FilterHttpRequestMessage = req => req.RequestUri?.AbsolutePath.StartsWith(SaludGrpc) != true;
                    // Nombre legible: «→ /usuarios.UserService/GetUser» o «→ localstack» (SQS, CloudWatch).
                    o.EnrichWithHttpRequestMessage = (span, req) => span.DisplayName =
                        req.RequestUri is { AbsolutePath: not "/" } u ? $"→ {u.AbsolutePath}" : $"→ {req.RequestUri?.Host}";
                })
                .AddOtlpExporter(o => o.Endpoint = new Uri(otlp)));
        return services;
    }

    private const string SaludGrpc = "/grpc.health.v1.Health";

    // Le pone al span del cliente gRPC el nombre del método («gRPC /users.v1.UserService/GetUser»).
    private sealed class NombreLlamadaGrpc : BaseProcessor<Activity>
    {
        public override void OnEnd(Activity a)
        {
            if (a.OperationName == "Grpc.Net.Client.GrpcOut" && a.GetTagItem("grpc.method") is string metodo)
                a.DisplayName = $"gRPC {metodo}";
        }
    }

    // Muestreador de las trazas que EMPIEZAN aquí: descarta las que empiezan con una llamada de salida (Client)
    // y, de las demás, guarda la fracción «muestreo» (por traceId: la misma decisión en todos los servicios).
    private sealed class SinSalidasSueltas(double muestreo) : Sampler
    {
        private readonly TraceIdRatioBasedSampler _proporcion = new(Math.Clamp(muestreo, 0, 1));

        public override SamplingResult ShouldSample(in SamplingParameters p) =>
            p.Kind == ActivityKind.Client ? new SamplingResult(SamplingDecision.Drop) : _proporcion.ShouldSample(p);
    }
}
