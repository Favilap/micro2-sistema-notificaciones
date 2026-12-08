using System.Text.Json;
using Amazon.SQS;
using Amazon.SQS.Model;

namespace ApiGateway.BFF.Mensajeria;

// Pone cada notificación en la cola SQS «notificaciones-envios» (R3). No espera el envío: eso lo hace EnviosService.
// Si la cola no responde, lanza la excepción y el controlador responde 503: una notificación que no llegó a la
// cola NUNCA se confirma con 202 (así no se pierde ninguna sin que el cliente lo sepa).
public class PublicadorNotificaciones(IAmazonSQS sqs, IConfiguration config, ILogger<PublicadorNotificaciones> log)
{
    private string? _urlCola;

    public async Task PublicarAsync(NotificacionSolicitada n, CancellationToken ct)
    {
        _urlCola ??= (await sqs.GetQueueUrlAsync(config["Mensajeria:ColaEnvios"], ct)).QueueUrl;

        var resp = await sqs.SendMessageAsync(new SendMessageRequest
        {
            QueueUrl = _urlCola,
            MessageBody = JsonSerializer.Serialize(n),
            MessageAttributes = new Dictionary<string, MessageAttributeValue>
            {
                ["canal"] = new() { DataType = "String", StringValue = n.Channel },
                ["tipo"] = new() { DataType = "String", StringValue = n.Type },
            },
        }, ct);
        log.LogInformation("Notificación {Id} en la cola: {Tipo} por {Canal} al usuario {Usuario} (MessageId {MessageId})",
            n.EventId, n.Type, n.Channel, n.UserId, resp.MessageId);
    }
}
