using ApiGateway.BFF.Mensajeria;
using ApiGateway.BFF.Modelos;
using ECommerceGRPC.Users;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Caching.Memory;
using Notificaciones.Auditoria;
using Notificaciones.Plantillas;

namespace ApiGateway.BFF.Controllers;

// R1 · El punto de entrada del sistema. Síncrono hasta la cola, asíncrono después:
//   1. Usuarios   (gRPC) ¿existe y está activo el destinatario?
//   2. Plantillas (gRPC) el texto según el tipo y el canal
//   3. SQS               la notificación queda en «notificaciones-envios» → 202 con el id
// Los errores gRPC (NotFound, InvalidArgument, Unavailable, circuito abierto…) los traduce RpcExceptionHandler.
// Tarea 3 · paso 6: con Optimizacion:CacheUsuariosSegundos > 0 el usuario se guarda en memoria esos segundos y la
// llamada 1 (Usuarios → SQL Server) se salta mientras dure. Con 0 (por defecto) se consulta siempre.
[ApiController]
[Route("api/v1/notificaciones")]
[Authorize]
public class NotificacionesController(
    UserService.UserServiceClient usuarios,
    PlantillaService.PlantillaServiceClient plantillas,
    AuditService.AuditServiceClient auditoria,
    PublicadorNotificaciones publicador,
    IMemoryCache cache,
    IConfiguration config,
    ILogger<NotificacionesController> log) : ControllerBase
{
    /// <summary>Pide una notificación. Responde 202 con el id sin esperar el envío.</summary>
    /// <remarks>
    /// Ejemplo: <c>{ "usuarioId": 2, "canal": "EMAIL", "tipo": "PEDIDO_ENVIADO", "variables": { "pedido": "1001", "dias": "3" } }</c>.
    /// 400 si faltan datos o variables de la plantilla · 404 si el usuario o la plantilla no existen ·
    /// 409 si el usuario está desactivado · 503 si un servicio interno o la cola no responden.
    /// </remarks>
    [HttpPost]
    [EnableRateLimiting("notificaciones")]
    [ProducesResponseType<NotificacionAceptadaDto>(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<NotificacionAceptadaDto>> Crear(SolicitudNotificacionDto dto, CancellationToken ct)
    {
        var canal = dto.Canal.Trim().ToUpperInvariant();
        var tipo = dto.Tipo.Trim().ToUpperInvariant();

        // 1 · Usuarios: NotFound viaja como RpcException → 404.
        var usuario = await BuscarUsuario(dto.UsuarioId!.Value, ct);
        if (!usuario.IsActive)
            return Conflict(new ProblemDetails
            {
                Status = 409, Title = "El destinatario está desactivado.",
                Detail = $"El usuario {usuario.Id} existe pero está desactivado: no se le envían notificaciones.",
            });

        // 2 · Plantillas: el nombre lo pone el gateway; el cliente puede sobrescribirlo.
        var req = new RenderTemplateRequest { Type = tipo, Channel = Mapeos.ACanal(canal) };
        req.Variables.Add("nombre", usuario.Name);
        foreach (var (k, v) in dto.Variables ?? []) req.Variables[k] = v;
        var texto = await plantillas.RenderTemplateAsync(req, cancellationToken: ct);

        // 3 · La cola. Si SQS no responde, 503: no se confirma lo que no quedó guardado.
        var n = new NotificacionSolicitada(
            EventId: Guid.NewGuid().ToString(),
            UserId: usuario.Id,
            Destination: canal == "SMS" ? TelefonoSimulado(usuario.Id) : usuario.Email,
            Channel: canal,
            Type: tipo,
            TemplateId: texto.TemplateId,
            Subject: texto.Subject,
            Body: texto.Body,
            RequestedAt: DateTime.UtcNow);
        try
        {
            await publicador.PublicarAsync(n, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("La cola de envíos no respondió: {Error}", ex.Message);
            return StatusCode(503, new ProblemDetails
            {
                Status = 503, Title = "La cola de envíos no responde.",
                Detail = "La notificación NO quedó registrada. Vuelva a intentar en unos segundos.",
            });
        }

        return Accepted($"/api/v1/notificaciones/{n.EventId}", new NotificacionAceptadaDto(
            n.EventId, "PENDIENTE", canal, tipo, texto.TemplateId, $"GET /api/v1/notificaciones/{n.EventId}"));
    }

    /// <summary>Estado de una notificación: PENDIENTE, ENVIADA o FALLIDA, con el intento y la latencia.</summary>
    [HttpGet("{id}")]
    [EnableRateLimiting("consultas")]
    [ProducesResponseType<EstadoNotificacionDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<EstadoNotificacionDto>> Estado(string id, CancellationToken ct)
    {
        if (!Guid.TryParse(id, out _))
            return BadRequest(new ProblemDetails { Status = 400, Title = "El id no es válido.", Detail = "Use el id que devolvió el 202." });
        try
        {
            var r = await auditoria.GetDeliveryAsync(new GetDeliveryRequest { NotificationId = id }, cancellationToken: ct);
            return Ok(Mapeos.ADto(r));
        }
        catch (RpcException ex) when (ex.StatusCode == Grpc.Core.StatusCode.NotFound)
        {
            // Sin registro en Auditoría: todavía está en la cola (o el id no existe; la cola no se puede consultar por id).
            return Ok(Mapeos.Pendiente(id));
        }
    }

    // Tarea 3 · paso 6: caché de usuarios. Un usuario desactivado puede recibir notificaciones hasta que venza
    // su entrada (como máximo CacheUsuariosSegundos): es el precio de ahorrar la llamada.
    private async Task<UserReply> BuscarUsuario(int id, CancellationToken ct)
    {
        int segundos = config.GetValue("Optimizacion:CacheUsuariosSegundos", 0);
        string clave = $"usuario:{id}";
        if (segundos > 0 && cache.TryGetValue(clave, out UserReply? enCache) && enCache is not null)
        {
            System.Diagnostics.Activity.Current?.SetTag("usuario.cache", "acierto");
            return enCache;
        }
        var usuario = await usuarios.GetUserAsync(new GetUserRequest { Id = id }, cancellationToken: ct);
        if (segundos > 0) cache.Set(clave, usuario, TimeSpan.FromSeconds(segundos));
        return usuario;
    }

    // Los usuarios del curso no tienen teléfono: el SMS va a un número simulado, fijo para cada usuario.
    private static string TelefonoSimulado(int usuarioId) => $"+506 8{usuarioId:D3}-{usuarioId * 37 % 10000:D4}";
}
