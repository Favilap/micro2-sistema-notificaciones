using Grpc.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Notificaciones.Plantillas;
using PlantillasService.gRPC.Services;

namespace SistemaNotificaciones.Pruebas;

// R2 · PlantillasService: el catálogo y el armado del texto (lo que el gateway pide antes de encolar).
public class PruebasPlantillas
{
    private readonly CatalogoPlantillas _catalogo = new();
    private PlantillaGrpcService Servicio() => new(_catalogo, NullLogger<PlantillaGrpcService>.Instance);

    [Theory]
    [InlineData("BIENVENIDA", Channel.Email)]
    [InlineData("BIENVENIDA", Channel.Sms)]
    [InlineData("PEDIDO_ENVIADO", Channel.Email)]
    [InlineData("PEDIDO_ENVIADO", Channel.Sms)]
    [InlineData("PAGO_RECHAZADO", Channel.Email)]
    [InlineData("PAGO_RECHAZADO", Channel.Sms)]
    [InlineData("CODIGO_VERIFICACION", Channel.Sms)]
    public void Cada_tipo_documentado_tiene_su_plantilla(string tipo, Channel canal) =>
        Assert.NotNull(_catalogo.Buscar(tipo, canal));

    [Fact]
    public void La_busqueda_ignora_mayusculas_y_espacios()
    {
        var p = _catalogo.Buscar("  pedido_enviado ", Channel.Email);
        Assert.NotNull(p);
        Assert.Equal("PEDIDO_ENVIADO/EMAIL", p!.Id);
    }

    [Fact]
    public void Codigo_de_verificacion_no_existe_por_correo() =>
        Assert.Null(_catalogo.Buscar("CODIGO_VERIFICACION", Channel.Email));

    [Fact]
    public void La_plantilla_lista_sus_variables_sin_repetir()
    {
        var p = _catalogo.Buscar("PEDIDO_ENVIADO", Channel.Email)!;
        Assert.Equal(new[] { "pedido", "nombre", "dias" }, p.Variables);
    }

    [Fact]
    public void Reemplazar_pone_los_valores_y_reporta_los_que_faltan()
    {
        var (texto, faltan) = CatalogoPlantillas.Reemplazar("Hola {nombre}, pedido {pedido}",
            new Dictionary<string, string> { ["nombre"] = "Ana", ["pedido"] = " " });
        Assert.Equal("Hola Ana, pedido {pedido}", texto);
        Assert.Equal(new[] { "pedido" }, faltan);
    }

    [Fact]
    public async Task RenderTemplate_arma_asunto_y_cuerpo()
    {
        var req = new RenderTemplateRequest { Type = "PEDIDO_ENVIADO", Channel = Channel.Email };
        req.Variables.Add("NOMBRE", "Ana");      // las llaves no distinguen mayúsculas
        req.Variables.Add("pedido", "1001");
        req.Variables.Add("dias", "3");

        var r = await Servicio().RenderTemplate(req, null!);

        Assert.Equal("PEDIDO_ENVIADO/EMAIL", r.TemplateId);
        Assert.Equal("Su pedido 1001 salió", r.Subject);
        Assert.Equal("Hola Ana: su pedido 1001 salió hoy y llega en 3 días.", r.Body);
    }

    [Fact]
    public async Task RenderTemplate_sin_variables_responde_InvalidArgument()
    {
        var req = new RenderTemplateRequest { Type = "PEDIDO_ENVIADO", Channel = Channel.Sms };
        req.Variables.Add("nombre", "Ana");

        var ex = await Assert.ThrowsAsync<RpcException>(() => Servicio().RenderTemplate(req, null!));
        Assert.Equal(StatusCode.InvalidArgument, ex.StatusCode);
        Assert.Contains("pedido", ex.Status.Detail);
        Assert.Contains("dias", ex.Status.Detail);
    }

    [Fact]
    public async Task RenderTemplate_tipo_desconocido_responde_NotFound()
    {
        var req = new RenderTemplateRequest { Type = "NO_EXISTE", Channel = Channel.Email };
        var ex = await Assert.ThrowsAsync<RpcException>(() => Servicio().RenderTemplate(req, null!));
        Assert.Equal(StatusCode.NotFound, ex.StatusCode);
    }

    [Fact]
    public async Task RenderTemplate_sin_canal_responde_InvalidArgument()
    {
        var req = new RenderTemplateRequest { Type = "BIENVENIDA", Channel = Channel.Unspecified };
        var ex = await Assert.ThrowsAsync<RpcException>(() => Servicio().RenderTemplate(req, null!));
        Assert.Equal(StatusCode.InvalidArgument, ex.StatusCode);
    }
}
