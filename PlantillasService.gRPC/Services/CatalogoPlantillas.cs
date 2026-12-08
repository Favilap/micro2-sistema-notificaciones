using System.Text.RegularExpressions;
using Notificaciones.Plantillas;

namespace PlantillasService.gRPC.Services;

// Las plantillas, en memoria. Una por (tipo, canal). Las llaves {…} son las variables que la plantilla necesita.
// Para agregar un tipo nuevo basta con sumar una línea aquí.
public partial class CatalogoPlantillas
{
    public record Plantilla(string Tipo, Channel Canal, string Asunto, string Cuerpo)
    {
        public string Id => $"{Tipo}/{Canal.ToString().ToUpperInvariant()}";   // PEDIDO_ENVIADO/EMAIL

        // Las variables que usa, sin repetir y en el orden en que aparecen.
        public IReadOnlyList<string> Variables =>
            Llaves().Matches(Asunto + " " + Cuerpo).Select(m => m.Groups[1].Value).Distinct().ToList();
    }

    private readonly Dictionary<(string, Channel), Plantilla> _plantillas = new[]
    {
        new Plantilla("BIENVENIDA", Channel.Email, "Bienvenido, {nombre}",
            "Hola {nombre}: su cuenta ya está activa. Gracias por registrarse."),
        new Plantilla("BIENVENIDA", Channel.Sms, "",
            "Hola {nombre}, su cuenta ya está activa."),

        new Plantilla("PEDIDO_ENVIADO", Channel.Email, "Su pedido {pedido} salió",
            "Hola {nombre}: su pedido {pedido} salió hoy y llega en {dias} días."),
        new Plantilla("PEDIDO_ENVIADO", Channel.Sms, "",
            "{nombre}, su pedido {pedido} salió. Llega en {dias} días."),

        new Plantilla("PAGO_RECHAZADO", Channel.Email, "No pudimos cobrar el pedido {pedido}",
            "Hola {nombre}: el pago del pedido {pedido} fue rechazado. Revise su medio de pago."),
        new Plantilla("PAGO_RECHAZADO", Channel.Sms, "",
            "{nombre}, el pago del pedido {pedido} fue rechazado."),

        new Plantilla("CODIGO_VERIFICACION", Channel.Sms, "",
            "Su código de verificación es {codigo}. Vence en 10 minutos."),
    }.ToDictionary(p => (p.Tipo, p.Canal));

    public Plantilla? Buscar(string tipo, Channel canal) =>
        _plantillas.GetValueOrDefault((tipo.Trim().ToUpperInvariant(), canal));

    public IEnumerable<Plantilla> Todas(Channel canal) =>
        _plantillas.Values.Where(p => canal == Channel.Unspecified || p.Canal == canal)
            .OrderBy(p => p.Tipo).ThenBy(p => p.Canal);

    // Reemplaza cada {llave} por su valor. Devuelve las que faltan para que el servicio responda INVALID_ARGUMENT.
    public static (string Texto, List<string> Faltan) Reemplazar(string plantilla, IDictionary<string, string> variables)
    {
        var faltan = new List<string>();
        var texto = Llaves().Replace(plantilla, m =>
        {
            var llave = m.Groups[1].Value;
            if (variables.TryGetValue(llave, out var valor) && !string.IsNullOrWhiteSpace(valor)) return valor;
            faltan.Add(llave);
            return m.Value;
        });
        return (texto, faltan);
    }

    [GeneratedRegex(@"\{(\w+)\}")]
    private static partial Regex Llaves();
}
