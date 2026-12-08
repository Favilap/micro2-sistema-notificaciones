namespace ApiGateway.BFF.Mensajeria;

// El CONTRATO del mensaje que viaja por la cola «notificaciones-envios» (JSON).
// El gateway lo publica; EnviosService tiene su propia copia con los mismos nombres de propiedad.
//   EventId → el id que el cliente recibe con el 202. El consumidor lo usa para no enviar dos veces (R4).
// El texto ya va armado: el consumidor no necesita llamar a Plantillas ni a Usuarios.
public record NotificacionSolicitada(
    string EventId,
    int UserId,
    string Destination,      // correo (EMAIL) o teléfono simulado (SMS)
    string Channel,          // EMAIL o SMS
    string Type,             // PEDIDO_ENVIADO, BIENVENIDA…
    string TemplateId,
    string Subject,
    string Body,
    DateTime RequestedAt);   // UTC: desde aquí se mide la latencia de punta a punta (R7)
