using System.Globalization;
using AuditoriaService.gRPC.Data;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Notificaciones.Auditoria;

namespace AuditoriaService.gRPC.Services;

// Implementación de Protos/auditoria.proto.
public class AuditGrpcService(AuditoriaDbContext db, ILogger<AuditGrpcService> log) : AuditService.AuditServiceBase
{
    private const string Enviada = "ENVIADA", Fallida = "FALLIDA";

    public override async Task<RegisterDeliveryReply> RegisterDelivery(RegisterDeliveryRequest r, ServerCallContext context)
    {
        if (string.IsNullOrWhiteSpace(r.NotificationId) || string.IsNullOrWhiteSpace(r.Channel)
            || r.Status == DeliveryStatus.Unspecified)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "notification_id, channel y status son obligatorios."));

        var ct = context.CancellationToken;
        var estado = r.Status == DeliveryStatus.Sent ? Enviada : Fallida;
        var previo = await db.Envios.FindAsync([r.NotificationId], ct);

        // Ya estaba ENVIADA: un duplicado no cambia nada.
        if (previo?.Estado == Enviada)
        {
            log.LogWarning("Notificación {Id}: ya estaba registrada como ENVIADA (duplicado).", r.NotificationId);
            return new RegisterDeliveryReply { AlreadyRegistered = true };
        }

        var solicitada = Fecha(r.RequestedAt);
        var completada = Fecha(r.CompletedAt);
        var envio = previo ?? new Envio { NotificacionId = r.NotificationId };
        envio.UsuarioId = r.UserId;
        envio.Destino = r.Destination;
        envio.Canal = r.Channel.ToUpperInvariant();
        envio.Tipo = r.Type.ToUpperInvariant();
        envio.PlantillaId = r.TemplateId;
        envio.Estado = estado;                          // una FALLIDA puede pasar a ENVIADA al reprocesar la DLQ
        envio.Intento = r.Attempt;
        envio.Error = estado == Fallida ? r.Error : null;
        envio.SolicitadaEl = solicitada;
        envio.CompletadaEl = completada;
        envio.LatenciaMs = Math.Max(0, (completada - solicitada).TotalMilliseconds);
        if (previo is null) db.Envios.Add(envio);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException) when (previo is null)
        {
            // Dos registros del mismo id al mismo tiempo: la llave primaria deja pasar solo uno.
            log.LogWarning("Notificación {Id}: otro registro llegó primero (duplicado concurrente).", r.NotificationId);
            return new RegisterDeliveryReply { AlreadyRegistered = true };
        }

        log.LogInformation("Notificación {Id}: {Estado} por {Canal} en el intento {Intento} ({Latencia:0} ms)",
            r.NotificationId, estado, envio.Canal, r.Attempt, envio.LatenciaMs);
        return new RegisterDeliveryReply();
    }

    public override async Task<DeliveryRecord> GetDelivery(GetDeliveryRequest request, ServerCallContext context)
    {
        var e = await db.Envios.AsNoTracking()
            .FirstOrDefaultAsync(x => x.NotificacionId == request.NotificationId, context.CancellationToken)
            ?? throw new RpcException(new Status(StatusCode.NotFound,
                $"La notificación {request.NotificationId} no tiene registro todavía."));
        return ARegistro(e);
    }

    public override async Task ListDeliveries(ListDeliveriesRequest r, IServerStreamWriter<DeliveryRecord> responseStream,
        ServerCallContext context)
    {
        var q = db.Envios.AsNoTracking();
        if (r.UserId > 0) q = q.Where(x => x.UsuarioId == r.UserId);
        if (!string.IsNullOrWhiteSpace(r.Channel)) q = q.Where(x => x.Canal == r.Channel.ToUpper());
        if (r.Status != DeliveryStatus.Unspecified)
        {
            var estado = r.Status == DeliveryStatus.Sent ? Enviada : Fallida;
            q = q.Where(x => x.Estado == estado);
        }
        var limite = r.Limit is > 0 and <= 1000 ? r.Limit : 100;

        await foreach (var e in q.OrderByDescending(x => x.CompletadaEl).Take(limite).AsAsyncEnumerable()
                           .WithCancellation(context.CancellationToken))
            await responseStream.WriteAsync(ARegistro(e));
    }

    // R7 · Se calcula en memoria: para el volumen del curso (miles de filas) alcanza y deja ver la fórmula del P95.
    public override async Task<StatsReply> GetStats(GetStatsRequest request, ServerCallContext context)
    {
        var filas = await db.Envios.AsNoTracking()
            .Select(x => new { x.Canal, x.Tipo, x.Estado, x.LatenciaMs })
            .ToListAsync(context.CancellationToken);

        var reply = new StatsReply
        {
            Sent = filas.Count(f => f.Estado == Enviada),
            Failed = filas.Count(f => f.Estado == Fallida),
        };
        foreach (var g in filas.GroupBy(f => f.Canal).OrderBy(g => g.Key))
        {
            long enviadas = g.Count(f => f.Estado == Enviada), fallidas = g.Count(f => f.Estado == Fallida);
            reply.ByChannel.Add(new ChannelStats
            {
                Channel = g.Key, Sent = enviadas, Failed = fallidas,
                SuccessRate = Math.Round((double)enviadas / Math.Max(1, enviadas + fallidas), 4),
            });
        }
        // La latencia solo tiene sentido para las enviadas: una fallida no llegó.
        foreach (var g in filas.Where(f => f.Estado == Enviada).GroupBy(f => f.Tipo).OrderBy(g => g.Key))
        {
            var lat = g.Select(f => f.LatenciaMs).Order().ToList();
            reply.ByType.Add(new TypeStats
            {
                Type = g.Key, Count = lat.Count,
                LatencyAvgMs = Math.Round(lat.Average(), 1),
                LatencyP50Ms = Math.Round(Percentil(lat, 0.50), 1),
                LatencyP95Ms = Math.Round(Percentil(lat, 0.95), 1),
                LatencyP99Ms = Math.Round(Percentil(lat, 0.99), 1),
            });
        }
        return reply;
    }

    // Percentil por el método «nearest rank»: el valor en la posición ceil(p · n) de la lista ordenada.
    private static double Percentil(List<double> ordenada, double p) =>
        ordenada.Count == 0 ? 0 : ordenada[Math.Clamp((int)Math.Ceiling(p * ordenada.Count) - 1, 0, ordenada.Count - 1)];

    private static DateTime Fecha(string iso) =>
        DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d)
            ? d : DateTime.UtcNow;

    private static DeliveryRecord ARegistro(Envio e) => new()
    {
        NotificationId = e.NotificacionId,
        UserId = e.UsuarioId,
        Destination = e.Destino,
        Channel = e.Canal,
        Type = e.Tipo,
        TemplateId = e.PlantillaId,
        Status = e.Estado == Enviada ? DeliveryStatus.Sent : DeliveryStatus.Failed,
        Attempt = e.Intento,
        Error = e.Error ?? "",
        RequestedAt = DateTime.SpecifyKind(e.SolicitadaEl, DateTimeKind.Utc).ToString("O"),
        CompletedAt = DateTime.SpecifyKind(e.CompletadaEl, DateTimeKind.Utc).ToString("O"),
        LatencyMs = Math.Round(e.LatenciaMs, 1),
    };
}
