// Tarea 3 · SLO · CONSUMO DEL PRESUPUESTO DE ERROR en una ventana móvil.
//   consumo = (tasa de fallas en la ventana) / (1 − SLO)
// Con SLO = 99 %, el presupuesto es 1 % de fallas. Un consumo de 1 gasta el presupuesto justo a tiempo (al final
// del mes); un consumo de 14,4 lo agota en unos dos días (30 días / 14,4 ≈ 2,1). Por eso la alarma predictiva
// suena con consumo > 14,4: avisa ANTES de romper el SLO, aunque los fallos acumulados todavía sean pocos.
// La ventana son los últimos 6 periodos de 10 s (1 minuto): en AWS real sería una hora (ver README).
namespace EnviosService.Observabilidad;

public class VentanaSlo(double slo, int periodos = 6)
{
    private readonly Queue<(double Malos, double Total)> _ultimos = new();

    public double Slo => slo;

    // Se llama una vez por periodo (cada 10 s) con los contadores de ese periodo.
    public double Consumo(double malos, double total)
    {
        _ultimos.Enqueue((malos, total));
        while (_ultimos.Count > periodos) _ultimos.Dequeue();
        double m = _ultimos.Sum(x => x.Malos), t = _ultimos.Sum(x => x.Total);
        double tasaFallas = t == 0 ? 0 : m / t;
        return tasaFallas / (1 - slo);
    }
}
