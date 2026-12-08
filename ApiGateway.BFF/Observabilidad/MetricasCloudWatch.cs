// Tarea 3 · Observabilidad · MÉTRICAS propias en CloudWatch (LocalStack; el mismo SDK que en AWS real).
// Tomado de ECommerceGRPC_Clase6. El servicio acumula en memoria contadores y latencias y cada 10 s publica un
// resumen con PutMetricData en el espacio de nombres «SistemaNotificaciones», con la dimensión Servicio.
//   · Contador  → cuántas veces pasó algo en esos 10 s (se publica también el 0: un hueco no es un cero).
//   · Latencia  → se publican P50, P95 y P99 de esos 10 s, calculados aquí. CloudWatch real puede calcular
//                 percentiles por sí mismo; LocalStack no, por eso se calculan antes de enviarlos.
//   · Derivadas → las calcula cada servicio con los contadores de la ventana (el consumo del presupuesto de error).
using System.Collections.Concurrent;
using Amazon.CloudWatch;
using Amazon.CloudWatch.Model;

namespace ApiGateway.BFF.Observabilidad;

public class MetricasCloudWatch(IAmazonCloudWatch cloudWatch, IConfiguration config, ILogger<MetricasCloudWatch> log)
    : BackgroundService
{
    public const string EspacioNombres = "SistemaNotificaciones";
    private readonly Dictionary<string, double> _contadores = new();
    private readonly object _candado = new();
    private readonly ConcurrentDictionary<string, ConcurrentQueue<double>> _latencias = new();
    private readonly string _servicio = config["Telemetria:Servicio"] ?? "servicio";

    // Los contadores que se declaran aquí se publican siempre, aunque valgan 0 en esos 10 s.
    public void Declarar(params string[] metricas) { lock (_candado) foreach (var m in metricas) _contadores.TryAdd(m, 0); }

    public void Contar(string metrica, double cuanto = 1)
    {
        lock (_candado) _contadores[metrica] = _contadores.GetValueOrDefault(metrica) + cuanto;
    }

    public void RegistrarLatencia(string metrica, double milisegundos) =>
        _latencias.GetOrAdd(metrica, _ => new ConcurrentQueue<double>()).Enqueue(milisegundos);

    // Se llama justo antes de publicar, con los contadores de la ventana que se cierra.
    public Func<IReadOnlyDictionary<string, double>, IEnumerable<(string Metrica, double Valor)>>? Derivadas { get; set; }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(config["AWS:ServiceURL"]) && string.IsNullOrWhiteSpace(config["Telemetria:Servicio"]))
            return;   // sin LocalStack ni nombre de servicio (pruebas): no hay a dónde publicar
        using var reloj = new PeriodicTimer(TimeSpan.FromSeconds(10));
        while (await reloj.WaitForNextTickAsync(ct))
        {
            try { await PublicarAsync(ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Métricas: no se pudieron publicar ({Error}); se reintenta en 10 s.", ex.Message);
            }
        }
    }

    private async Task PublicarAsync(CancellationToken ct)
    {
        var ahora = DateTime.UtcNow;
        var dimension = new List<Dimension> { new() { Name = "Servicio", Value = _servicio } };
        var datos = new List<MetricDatum>();

        // 1. Contadores: se toma el valor y se deja en 0 para la ventana siguiente.
        Dictionary<string, double> foto;
        lock (_candado)
        {
            foto = new Dictionary<string, double>(_contadores);
            foreach (var clave in foto.Keys) _contadores[clave] = 0;
        }
        foreach (var (clave, v) in foto)
            datos.Add(new MetricDatum { MetricName = clave, Value = v, Unit = StandardUnit.Count, Timestamp = ahora, Dimensions = dimension });

        // 2. Latencias: P50, P95 y P99 de lo que llegó en la ventana.
        foreach (var (metrica, cola) in _latencias)
        {
            var valores = new List<double>();
            while (cola.TryDequeue(out var x)) valores.Add(x);
            if (valores.Count == 0) continue;
            valores.Sort();
            foreach (var p in new[] { 50, 95, 99 })
                datos.Add(new MetricDatum
                {
                    MetricName = $"{metrica}P{p}", Value = Math.Round(Percentil(valores, p), 1),
                    Unit = StandardUnit.Milliseconds, Timestamp = ahora, Dimensions = dimension,
                });
        }

        // 3. Derivadas.
        if (Derivadas is not null)
            foreach (var (m, v) in Derivadas(foto))
                datos.Add(new MetricDatum { MetricName = m, Value = Math.Round(v, 2), Unit = StandardUnit.None, Timestamp = ahora, Dimensions = dimension });

        // PutMetricData acepta hasta 1000 datos por llamada: aquí son unos 20.
        if (datos.Count > 0)
            await cloudWatch.PutMetricDataAsync(new PutMetricDataRequest { Namespace = EspacioNombres, MetricData = datos }, ct);
    }

    // Percentil «nearest rank»: el valor que deja por debajo al p % de las mediciones.
    // Con 100 mediciones, el P99 es la segunda más lenta: lo que sufre 1 de cada 100 clientes.
    public static double Percentil(List<double> ordenados, int p)
    {
        int rango = (int)Math.Ceiling(p / 100.0 * ordenados.Count);
        return ordenados[Math.Clamp(rango - 1, 0, ordenados.Count - 1)];
    }
}
