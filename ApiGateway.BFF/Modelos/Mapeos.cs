using System.Globalization;
using Notificaciones.Auditoria;
using ECommerceGRPC.Users;

namespace ApiGateway.BFF.Modelos;

// Transformación de datos en el gateway: mensaje gRPC ⇄ JSON del cliente REST.
public static class Mapeos
{
    // UserReply → UsuarioDto: une nombre y apellido, y convierte el texto ISO 8601 en fecha.
    public static UsuarioDto ADto(UserReply u) => new(
        u.Id,
        u.Email,
        $"{u.Name} {u.LastName}".Trim(),
        u.IsActive,
        Fecha(u.CreatedAt) ?? DateTime.MinValue);

    // «EMAIL» / «sms» → enum del contrato de Plantillas.
    public static Notificaciones.Plantillas.Channel ACanal(string canal) =>
        canal.Trim().ToUpperInvariant() == "SMS" ? Notificaciones.Plantillas.Channel.Sms : Notificaciones.Plantillas.Channel.Email;

    public static EstadoNotificacionDto ADto(DeliveryRecord r) => new(
        r.NotificationId,
        r.Status == DeliveryStatus.Sent ? "ENVIADA" : "FALLIDA",
        r.UserId, r.Channel, r.Type, r.TemplateId, r.Attempt,
        string.IsNullOrEmpty(r.Error) ? null : r.Error,
        Fecha(r.RequestedAt), Fecha(r.CompletedAt), r.LatencyMs);

    public static EstadoNotificacionDto Pendiente(string id) =>
        new(id, "PENDIENTE", null, null, null, null, null, null, null, null, null);

    public static MetricasNotificacionesDto ADto(StatsReply s) => new(
        s.Sent, s.Failed,
        Math.Round((double)s.Sent / Math.Max(1, s.Sent + s.Failed), 4),
        s.ByChannel.Select(c => new MetricaCanalDto(c.Channel, c.Sent, c.Failed, c.SuccessRate)).ToList(),
        s.ByType.Select(t => new MetricaTipoDto(t.Type, t.Count, t.LatencyAvgMs, t.LatencyP50Ms, t.LatencyP95Ms, t.LatencyP99Ms)).ToList());

    private static DateTime? Fecha(string iso) =>
        DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var d) ? d : null;
}
