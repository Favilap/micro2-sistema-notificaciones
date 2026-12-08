using System.Collections.Concurrent;
using EnviosService.Mensajeria;

namespace EnviosService.Canales;

// Los canales de envío (R3). Ninguno manda nada de verdad: simulan la demora de un proveedor real y se pueden
// «caer» a propósito con POST /simulacion/canales, para ver los reintentos y la DLQ (R4).
public interface ICanal
{
    string Nombre { get; }
    Task EnviarAsync(NotificacionSolicitada n, CancellationToken ct);
}

public class CanalNoDisponibleException(string mensaje) : Exception(mensaje);

// Estado de la simulación de cada canal: caído (falla siempre) o una proporción de fallos al azar.
public class SimulacionCanales
{
    private readonly ConcurrentDictionary<string, (bool Caido, double TasaFallo)> _estado = new(StringComparer.OrdinalIgnoreCase);

    public void Fijar(string canal, bool caido, double tasaFallo) => _estado[canal] = (caido, tasaFallo);

    public (bool Caido, double TasaFallo) De(string canal) => _estado.GetValueOrDefault(canal);

    public object Resumen() => new[] { "EMAIL", "SMS" }.Select(c => new { canal = c, caido = De(c).Caido, tasaFallo = De(c).TasaFallo });

    public void Revisar(string canal)
    {
        var (caido, tasa) = De(canal);
        if (caido) throw new CanalNoDisponibleException($"el proveedor de {canal} no responde (simulación: caído)");
        if (Random.Shared.NextDouble() < tasa) throw new CanalNoDisponibleException($"el proveedor de {canal} rechazó el envío (simulación: falla al azar)");
    }
}

// Registro en memoria de lo que «salió» por cada canal (GET /enviadas).
public class BandejaSalida
{
    private readonly ConcurrentQueue<object> _enviadas = new();
    public void Agregar(object e) { _enviadas.Enqueue(e); while (_enviadas.Count > 500) _enviadas.TryDequeue(out _); }
    public IReadOnlyCollection<object> Todas => _enviadas.ToArray();
}

public class CanalCorreo(SimulacionCanales sim, BandejaSalida bandeja, ILogger<CanalCorreo> log) : ICanal
{
    public string Nombre => "EMAIL";

    public async Task EnviarAsync(NotificacionSolicitada n, CancellationToken ct)
    {
        await Task.Delay(Random.Shared.Next(60, 180), ct);     // lo que tardaría un servidor SMTP
        sim.Revisar(Nombre);
        bandeja.Agregar(new { canal = Nombre, para = n.Destination, asunto = n.Subject, cuerpo = n.Body, id = n.EventId, enviadoEl = DateTime.UtcNow });
        log.LogInformation("CORREO a {Para}: «{Asunto}»", n.Destination, n.Subject);
    }
}

public class CanalSms(SimulacionCanales sim, BandejaSalida bandeja, ILogger<CanalSms> log) : ICanal
{
    public string Nombre => "SMS";

    public async Task EnviarAsync(NotificacionSolicitada n, CancellationToken ct)
    {
        await Task.Delay(Random.Shared.Next(20, 90), ct);      // lo que tardaría una pasarela de SMS
        sim.Revisar(Nombre);
        bandeja.Agregar(new { canal = Nombre, para = n.Destination, texto = n.Body, id = n.EventId, enviadoEl = DateTime.UtcNow });
        log.LogInformation("SMS a {Para}: «{Texto}»", n.Destination, n.Body);
    }
}
