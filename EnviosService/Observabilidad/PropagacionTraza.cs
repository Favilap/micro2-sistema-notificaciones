// Tarea 3 · Observabilidad · cómo una traza CRUZA la cola (mismo diseño que ECommerceGRPC_Clase6).
// El gateway copia el traceparent en los atributos del mensaje SQS (ApiGateway.BFF/Observabilidad/PropagacionTraza.cs).
// Aquí se lee al consumir: el span de «procesar» queda como HIJO del span que publicó, en la MISMA traza.
// Para que SQS entregue los atributos, ReceiveMessage los pide con MessageAttributeNames = ["All"].
using System.Diagnostics;
using Amazon.SQS.Model;
using OpenTelemetry.Context.Propagation;

namespace EnviosService.Observabilidad;

public static class PropagacionTraza
{
    // ¿Se lee la traza de los mensajes? Por defecto, sí. La demostración la apaga con PROPAGAR=false.
    public static bool Activa(IConfiguration config) =>
        !string.Equals(config["Telemetria:PropagarEnMensajes"], "false", StringComparison.OrdinalIgnoreCase);

    // CONSUMIDOR: abre el span de «procesar el mensaje». Si el mensaje trae traceparent, el span es hijo
    // del span que lo publicó; si no, es la raíz de una traza nueva.
    public static Activity? IniciarConsumo(string nombre, Message m, bool propagar)
    {
        ActivityContext padre = default;
        if (propagar && m.MessageAttributes is { Count: > 0 })
        {
            var contexto = Propagators.DefaultTextMapPropagator.Extract(default, m.MessageAttributes,
                (atributos, clave) => atributos.TryGetValue(clave, out var v) ? [v.StringValue] : []);
            padre = contexto.ActivityContext;
        }
        var span = Telemetria.Actividades.StartActivity(nombre, ActivityKind.Consumer, padre);
        span?.SetTag("messaging.system", "aws_sqs");
        span?.SetTag("messaging.message.id", m.MessageId);
        return span;
    }
}
