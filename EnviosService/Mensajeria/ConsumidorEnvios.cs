using System.Diagnostics;
using System.Text.Json;
using Amazon.SQS;
using Amazon.SQS.Model;
using EnviosService.Canales;
using EnviosService.Observabilidad;
using Grpc.Core;
using Notificaciones.Auditoria;

namespace EnviosService.Mensajeria;

// Consumidor de la cola «notificaciones-envios» (R3, R4).
//   recibir (long polling) → ¿duplicado? → enviar por el canal → registrar en Auditoría → BORRAR el mensaje.
// Si el envío falla, el mensaje NO se borra: SQS lo entrega otra vez cuando vence el visibility timeout (10 s).
// En el intento 3 (maxReceiveCount de la cola) se registra FALLIDA en Auditoría y SQS lo pasa a la DLQ.
// Los mensajes de una recepción (hasta 10) se procesan en paralelo: cien solicitudes seguidas se vacían rápido.
// Tarea 3: cada mensaje abre un span «consumidor» HIJO del span del gateway (el traceparent viaja en el mensaje),
// y cada intento, envío y llamada a Auditoría alimenta las métricas de CloudWatch y los dos SLO.
public class ConsumidorEnvios(
    IAmazonSQS sqs,
    IConfiguration config,
    IEnumerable<ICanal> canales,
    ControlDuplicados duplicados,
    AuditService.AuditServiceClient auditoria,
    MetricasCloudWatch metricas,
    ILogger<ConsumidorEnvios> log) : BackgroundService
{
    private readonly bool _propagar = PropagacionTraza.Activa(config);
    private readonly double _umbralAuditoriaMs = config.GetValue("Slo:AuditoriaUmbralMs", 500.0);
    private readonly Dictionary<string, ICanal> _canales = canales.ToDictionary(c => c.Nombre, StringComparer.OrdinalIgnoreCase);
    private readonly int _maxIntentos = config.GetValue("Mensajeria:MaxIntentos", 3);   // = maxReceiveCount de la cola

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        string url = await EsperarCola(config["Mensajeria:ColaEnvios"]!, ct);
        log.LogInformation("Escuchando la cola {Url} (DLQ después de {Max} intentos)", url, _maxIntentos);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var resp = await sqs.ReceiveMessageAsync(new ReceiveMessageRequest
                {
                    QueueUrl = url,
                    MaxNumberOfMessages = 10,
                    WaitTimeSeconds = 20,                                       // long polling
                    MessageSystemAttributeNames = ["ApproximateReceiveCount"],  // en qué intento va
                    MessageAttributeNames = ["All"],                            // Tarea 3: trae el traceparent
                }, ct);
                await Task.WhenAll((resp.Messages ?? []).Select(m => Procesar(url, m, ct)));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex)
            {
                log.LogError("No se pudo leer la cola: {Error}. Reintento en 5 s.", ex.Message);
                await Task.Delay(5000, ct);
            }
        }
    }

    private async Task Procesar(string url, Message m, CancellationToken ct)
    {
        int intento = m.Attributes is not null && m.Attributes.TryGetValue("ApproximateReceiveCount", out var c) ? int.Parse(c) : 1;
        using var span = PropagacionTraza.IniciarConsumo("SQS procesar notificaciones-envios", m, _propagar);
        span?.SetTag("notificacion.intento", intento);

        NotificacionSolicitada? n;
        try { n = JsonSerializer.Deserialize<NotificacionSolicitada>(m.Body); }
        catch (JsonException) { n = null; }
        if (n is null || string.IsNullOrEmpty(n.EventId) || !_canales.TryGetValue(n.Channel ?? "", out var canal))
        {
            // Un mensaje ilegible nunca se va a poder procesar: no se borra, y tras 3 intentos queda en la DLQ.
            log.LogError("Mensaje ilegible o con canal desconocido (intento {Intento}); no se borra: {Cuerpo}", intento, m.Body);
            span?.SetStatus(ActivityStatusCode.Error, "mensaje ilegible");
            return;
        }

        span?.SetTag("notificacion.id", n.EventId);
        span?.SetTag("notificacion.canal", n.Channel);
        span?.SetTag("notificacion.tipo", n.Type);

        try
        {
            // ── R4 · ¿Duplicado? ──────────────────────────────────────────────
            if (duplicados.YaEnviada(n.EventId, out var antes))
            {
                // Ya salió por el canal: si faltó el registro (Auditoría caída), se completa; no se envía otra vez.
                await Registrar(n, DeliveryStatus.Sent, intento, null, antes, ct);
                log.LogWarning("Duplicado: la notificación {Id} ya se envió. Se borra sin enviar.", n.EventId);
                await Borrar(url, m, ct);
                return;
            }
            if (await YaEnviadaEnAuditoria(n.EventId, ct))
            {
                duplicados.Marcar(n.EventId, DateTime.UtcNow);
                log.LogWarning("Duplicado: Auditoría ya tiene ENVIADA la notificación {Id}. Se borra sin enviar.", n.EventId);
                await Borrar(url, m, ct);
                return;
            }

            // ── Envío ──────────────────────────────────────────────────────────
            // SLO 1 (envío): cada intento cuenta; un intento fallido gasta presupuesto aunque el reintento salga bien.
            string nombreCanal = canal.Nombre.ToUpperInvariant();
            metricas.Contar("Intentos");
            metricas.Contar($"Intentos{nombreCanal}");
            try
            {
                using (Telemetria.Actividades.StartActivity($"Canal {nombreCanal} enviar"))
                    await canal.EnviarAsync(n, ct);
            }
            catch (CanalNoDisponibleException ex)
            {
                metricas.Contar("IntentosFallidos");
                metricas.Contar($"IntentosFallidos{nombreCanal}");
                span?.SetStatus(ActivityStatusCode.Error, ex.Message);
                if (intento >= _maxIntentos)
                {
                    metricas.Contar("NotificacionesFallidas");
                    await Registrar(n, DeliveryStatus.Failed, intento, ex.Message, DateTime.UtcNow, ct);
                    log.LogError("Notificación {Id}: intento {Intento} de {Max} falló ({Motivo}). Registrada FALLIDA: va a la DLQ.",
                        n.EventId, intento, _maxIntentos, ex.Message);
                }
                else
                    log.LogWarning("Notificación {Id}: intento {Intento} de {Max} falló ({Motivo}). No se borra: vuelve en 10 s.",
                        n.EventId, intento, _maxIntentos, ex.Message);
                return;
            }

            // Primero se anota en memoria: si Auditoría falla ahora, la próxima entrega NO reenvía el mensaje.
            var enviadaEl = DateTime.UtcNow;
            duplicados.Marcar(n.EventId, enviadaEl);
            metricas.Contar("NotificacionesEnviadas");
            metricas.RegistrarLatencia("LatenciaEntrega",
                (enviadaEl - DateTime.SpecifyKind(n.RequestedAt, DateTimeKind.Utc)).TotalMilliseconds);
            await Registrar(n, DeliveryStatus.Sent, intento, null, enviadaEl, ct);
            await Borrar(url, m, ct);
        }
        catch (RpcException ex)
        {
            span?.SetStatus(ActivityStatusCode.Error, $"Auditoría: {ex.StatusCode}");
            // Auditoría no respondió (después de los reintentos de Polly o con el circuito abierto): no se borra.
            log.LogError("Notificación {Id}: Auditoría no responde ({Codigo}). El mensaje vuelve a la cola.", n.EventId, ex.StatusCode);
        }
    }

    private async Task<bool> YaEnviadaEnAuditoria(string id, CancellationToken ct)
    {
        try
        {
            var r = await MedirAuditoria(() => auditoria.GetDeliveryAsync(new GetDeliveryRequest { NotificationId = id }, cancellationToken: ct).ResponseAsync);
            return r.Status == DeliveryStatus.Sent;
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound) { return false; }
    }

    // SLO 2 (auditoría): cada llamada a Auditoría cuenta; es «mala» si tarda el umbral (500 ms) o más, o si falla.
    // Un NotFound es una respuesta válida (la notificación todavía no está registrada), no una falla.
    private async Task<T> MedirAuditoria<T>(Func<Task<T>> llamada)
    {
        var reloj = Stopwatch.StartNew();
        bool mala = false;
        try { return await llamada(); }
        catch (RpcException ex) when (ex.StatusCode != StatusCode.NotFound) { mala = true; throw; }
        finally
        {
            double ms = reloj.Elapsed.TotalMilliseconds;
            metricas.Contar("Auditorias");
            if (mala || ms >= _umbralAuditoriaMs) metricas.Contar("AuditoriasLentas");
            metricas.RegistrarLatencia("LatenciaAuditoria", ms);
        }
    }

    private async Task Registrar(NotificacionSolicitada n, DeliveryStatus estado, int intento, string? error, DateTime completada,
        CancellationToken ct) =>
        await MedirAuditoria(() => auditoria.RegisterDeliveryAsync(new RegisterDeliveryRequest
        {
            NotificationId = n.EventId,
            UserId = n.UserId,
            Destination = n.Destination,
            Channel = n.Channel,
            Type = n.Type,
            TemplateId = n.TemplateId,
            Status = estado,
            Attempt = intento,
            Error = error ?? "",
            RequestedAt = DateTime.SpecifyKind(n.RequestedAt, DateTimeKind.Utc).ToString("O"),
            CompletedAt = completada.ToString("O"),
        }, cancellationToken: ct).ResponseAsync);

    // Borrar = confirmar a SQS que el mensaje ya se procesó (con el ReceiptHandle de ESTA recepción).
    private Task Borrar(string url, Message m, CancellationToken ct) => sqs.DeleteMessageAsync(url, m.ReceiptHandle, ct);

    // LocalStack crea las colas al arrancar: si el servicio llega antes, espera.
    private async Task<string> EsperarCola(string nombre, CancellationToken ct)
    {
        while (true)
        {
            try { return (await sqs.GetQueueUrlAsync(nombre, ct)).QueueUrl; }
            catch (Exception ex) when (ex is QueueDoesNotExistException or HttpRequestException or Amazon.Runtime.AmazonServiceException)
            {
                log.LogWarning("La cola {Cola} todavía no existe o LocalStack no responde; reintento en 3 s.", nombre);
                await Task.Delay(3000, ct);
            }
        }
    }
}
