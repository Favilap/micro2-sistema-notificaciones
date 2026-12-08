// Tarea 3 · Observabilidad · cómo una traza CRUZA la cola (mismo diseño que ECommerceGRPC_Clase6).
// HTTP y gRPC llevan la traza solos: el encabezado «traceparent» viaja en cada llamada.
// Un mensaje de SQS no es una llamada: si nadie copia el traceparent dentro del mensaje, el consumidor
// empieza una traza NUEVA y en Jaeger la notificación aparece partida en dos.
// Aquí se copia en los atributos del mensaje (MessageAttributes) al publicar; EnviosService lo lee al consumir.
using System.Diagnostics;
using Amazon.SQS.Model;
using OpenTelemetry;
using OpenTelemetry.Context.Propagation;

namespace ApiGateway.BFF.Observabilidad;

public static class PropagacionTraza
{
    // ¿Se copia la traza dentro de los mensajes? Por defecto, sí. La demostración la apaga con PROPAGAR=false.
    public static bool Activa(IConfiguration config) =>
        !string.Equals(config["Telemetria:PropagarEnMensajes"], "false", StringComparison.OrdinalIgnoreCase);

    // PRODUCTOR: escribe traceparent (y tracestate, si hay) en los atributos del mensaje.
    public static void Inyectar(Activity span, Dictionary<string, MessageAttributeValue> atributos) =>
        Propagators.DefaultTextMapPropagator.Inject(new PropagationContext(span.Context, Baggage.Current), atributos,
            (a, clave, valor) => a[clave] = new MessageAttributeValue { DataType = "String", StringValue = valor });
}
