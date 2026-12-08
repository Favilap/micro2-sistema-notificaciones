namespace EnviosService.Mensajeria;

// Copia del contrato del mensaje que publica el gateway (ApiGateway.BFF/Mensajeria/NotificacionSolicitada.cs).
// Lo que se comparte entre los dos servicios es el JSON: los nombres de las propiedades deben coincidir.
public record NotificacionSolicitada(
    string EventId,
    int UserId,
    string Destination,
    string Channel,
    string Type,
    string TemplateId,
    string Subject,
    string Body,
    DateTime RequestedAt);
