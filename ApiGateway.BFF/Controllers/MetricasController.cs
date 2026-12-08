using ApiGateway.BFF.Metricas;
using ApiGateway.BFF.Modelos;
using ApiGateway.BFF.Resiliencia;
using Notificaciones.Auditoria;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ApiGateway.BFF.Controllers;

[ApiController]
[Route("metricas")]
public class MetricasController(MetricasProtocolo metricas) : ControllerBase
{
    /// <summary>Llamadas, errores y latencia por operación: REST (lo que entra) y gRPC (lo que sale).</summary>
    /// <remarks>Abierto para el curso. En producción se protege o se publica solo hacia el sistema de monitoreo.</remarks>
    [HttpGet("protocolos")]
    [AllowAnonymous]
    public IActionResult Protocolos() => Ok(metricas.Resumen());

    /// <summary>Clase 4 · Por servicio gRPC: intentos que salieron a la red, reintentos y estado del circuito.</summary>
    [HttpGet("resiliencia")]
    [AllowAnonymous]
    public IActionResult Resiliencia([FromServices] EventosResiliencia eventos) => Ok(eventos.Resumen());

    /// <summary>R7 · Notificaciones enviadas y fallidas, tasa de éxito por canal y latencia (promedio, P50, P95 y P99) por tipo.</summary>
    /// <remarks>Lo calcula Auditoría con todos los envíos registrados. La latencia va de que el gateway aceptó la
    /// solicitud (202) a que el canal la envió.</remarks>
    [HttpGet("notificaciones")]
    [AllowAnonymous]
    [ProducesResponseType<MetricasNotificacionesDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<MetricasNotificacionesDto>> Notificaciones(
        [FromServices] AuditService.AuditServiceClient auditoria, CancellationToken ct) =>
        Ok(Mapeos.ADto(await auditoria.GetStatsAsync(new GetStatsRequest(), cancellationToken: ct)));
}
