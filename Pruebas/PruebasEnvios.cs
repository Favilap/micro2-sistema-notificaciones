using EnviosService.Canales;
using EnviosService.Mensajeria;
using Microsoft.Extensions.Logging.Abstractions;

namespace SistemaNotificaciones.Pruebas;

// R3 y R4 · EnviosService: idempotencia por id de evento y canales simulados.
public class PruebasEnvios
{
    private static NotificacionSolicitada Mensaje(string id = "evt-1") =>
        new(id, 2, "user@example.com", "EMAIL", "BIENVENIDA", "BIENVENIDA/EMAIL", "Bienvenido", "Hola", DateTime.UtcNow);

    [Fact]
    public void Un_id_marcado_se_reconoce_como_duplicado()
    {
        var control = new ControlDuplicados();
        var hora = new DateTime(2026, 12, 14, 21, 30, 0, DateTimeKind.Utc);

        Assert.False(control.YaEnviada("evt-1", out _));
        control.Marcar("evt-1", hora);

        Assert.True(control.YaEnviada("evt-1", out var enviadaEl));
        Assert.Equal(hora, enviadaEl);
        Assert.False(control.YaEnviada("evt-2", out _));
    }

    [Fact]
    public void Marcar_dos_veces_conserva_la_primera_hora()
    {
        var control = new ControlDuplicados();
        var primera = DateTime.UtcNow;
        control.Marcar("evt-1", primera);
        control.Marcar("evt-1", primera.AddMinutes(5));

        control.YaEnviada("evt-1", out var enviadaEl);
        Assert.Equal(primera, enviadaEl);
    }

    [Fact]
    public async Task El_correo_sale_y_queda_en_la_bandeja()
    {
        var bandeja = new BandejaSalida();
        var canal = new CanalCorreo(new SimulacionCanales(), bandeja, NullLogger<CanalCorreo>.Instance);

        await canal.EnviarAsync(Mensaje(), CancellationToken.None);

        Assert.Equal("EMAIL", canal.Nombre);
        Assert.Single(bandeja.Todas);
    }

    [Fact]
    public async Task Un_canal_caido_falla_siempre_y_no_envia_nada()
    {
        var sim = new SimulacionCanales();
        sim.Fijar("sms", caido: true, tasaFallo: 0);
        var bandeja = new BandejaSalida();
        var canal = new CanalSms(sim, bandeja, NullLogger<CanalSms>.Instance);

        await Assert.ThrowsAsync<CanalNoDisponibleException>(() => canal.EnviarAsync(Mensaje(), CancellationToken.None));
        Assert.Empty(bandeja.Todas);
    }

    [Fact]
    public void Tasa_de_fallo_total_siempre_falla()
    {
        var sim = new SimulacionCanales();
        sim.Fijar("EMAIL", caido: false, tasaFallo: 1.0);
        Assert.Throws<CanalNoDisponibleException>(() => sim.Revisar("EMAIL"));
        sim.Revisar("SMS");   // el otro canal sigue sano
    }

    [Fact]
    public void La_bandeja_guarda_como_maximo_500()
    {
        var bandeja = new BandejaSalida();
        for (var i = 0; i < 600; i++) bandeja.Agregar(new { i });
        Assert.Equal(500, bandeja.Todas.Count);
    }
}
