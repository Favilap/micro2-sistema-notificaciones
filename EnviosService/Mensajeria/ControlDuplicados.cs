using System.Collections.Concurrent;

namespace EnviosService.Mensajeria;

// R4 · Idempotencia por id de evento. SQS entrega «al menos una vez»: el mismo mensaje puede llegar dos veces.
// Dos líneas de defensa:
//   1. Esta memoria: los ids ya enviados por este proceso, con la hora en que salieron.
//   2. Auditoría (SQL Server): sobrevive a un reinicio. Si el id ya está ENVIADA allí, no se envía otra vez.
public class ControlDuplicados
{
    private readonly ConcurrentDictionary<string, DateTime> _enviadas = new();

    public bool YaEnviada(string eventId, out DateTime enviadaEl) => _enviadas.TryGetValue(eventId, out enviadaEl);

    public void Marcar(string eventId, DateTime enviadaEl) => _enviadas.TryAdd(eventId, enviadaEl);
}
