using System.ComponentModel.DataAnnotations;

namespace ApiGateway.BFF.Modelos;

// Lo que ve el cliente REST. No es el mensaje gRPC: el gateway transforma uno en otro (Mapeos.cs).
// Las validaciones [Required], [Range]… las revisa [ApiController] antes de entrar a la acción: si fallan, 400.

public record LoginDto(string Email, string Clave);

public record TokenDto(string Token, DateTime ExpiraEn, string Rol);

public record UsuarioDto(int Id, string Email, string NombreCompleto, bool Activo, DateTime CreadoEl);

/// <summary>Solicitud de notificación. Ejemplo: avisar al usuario 2, por correo, que su pedido 1001 salió.</summary>
public class SolicitudNotificacionDto
{
    /// <summary>Destinatario: id del usuario en UserDB. Debe existir y estar activo.</summary>
    /// <example>2</example>
    [Required, Range(1, int.MaxValue, ErrorMessage = "usuarioId debe ser mayor que 0.")]
    public int? UsuarioId { get; init; }

    /// <summary>EMAIL o SMS.</summary>
    /// <example>EMAIL</example>
    [Required, RegularExpression("^(?i)(EMAIL|SMS)$", ErrorMessage = "canal debe ser EMAIL o SMS.")]
    public string Canal { get; init; } = "";

    /// <summary>Tipo de notificación: BIENVENIDA, PEDIDO_ENVIADO, PAGO_RECHAZADO o CODIGO_VERIFICACION (solo SMS).</summary>
    /// <example>PEDIDO_ENVIADO</example>
    [Required, StringLength(50, MinimumLength = 3)]
    public string Tipo { get; init; } = "";

    /// <summary>Valores para la plantilla. «nombre» lo pone el gateway con el nombre del usuario.</summary>
    public Dictionary<string, string>? Variables { get; init; }
}

/// <summary>Respuesta 202: la notificación quedó en la cola. El envío pasa después, sin que el cliente espere.</summary>
public record NotificacionAceptadaDto(string Id, string Estado, string Canal, string Tipo, string Plantilla, string Consultar);

/// <summary>Estado de una notificación: PENDIENTE (en la cola), ENVIADA o FALLIDA (terminó en la DLQ).</summary>
public record EstadoNotificacionDto(
    string Id, string Estado, int? UsuarioId, string? Canal, string? Tipo, string? Plantilla,
    int? Intento, string? Error, DateTime? SolicitadaEl, DateTime? CompletadaEl, double? LatenciaMs);

// R7 · métricas de notificaciones (GET /metricas/notificaciones).
public record MetricasNotificacionesDto(
    long Enviadas, long Fallidas, double TasaExito, List<MetricaCanalDto> PorCanal, List<MetricaTipoDto> PorTipo);

public record MetricaCanalDto(string Canal, long Enviadas, long Fallidas, double TasaExito);

public record MetricaTipoDto(
    string Tipo, long Cantidad, double LatenciaPromedioMs, double LatenciaP50Ms, double LatenciaP95Ms, double LatenciaP99Ms);
