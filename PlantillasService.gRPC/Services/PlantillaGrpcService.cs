using Grpc.Core;
using Notificaciones.Plantillas;

namespace PlantillasService.gRPC.Services;

// Implementación de Protos/plantillas.proto.
public class PlantillaGrpcService(CatalogoPlantillas catalogo, ILogger<PlantillaGrpcService> log)
    : PlantillaService.PlantillaServiceBase
{
    public override Task<RenderTemplateReply> RenderTemplate(RenderTemplateRequest request, ServerCallContext context)
    {
        var p = Obtener(request.Type, request.Channel);

        var variables = new Dictionary<string, string>(request.Variables, StringComparer.OrdinalIgnoreCase);
        var (asunto, faltanAsunto) = CatalogoPlantillas.Reemplazar(p.Asunto, variables);
        var (cuerpo, faltanCuerpo) = CatalogoPlantillas.Reemplazar(p.Cuerpo, variables);
        var faltan = faltanAsunto.Concat(faltanCuerpo).Distinct().ToList();
        if (faltan.Count > 0)
            throw new RpcException(new Status(StatusCode.InvalidArgument,
                $"La plantilla {p.Id} necesita las variables: {string.Join(", ", faltan)}."));

        log.LogInformation("Plantilla {Plantilla} armada ({Caracteres} caracteres)", p.Id, cuerpo.Length);
        return Task.FromResult(new RenderTemplateReply { TemplateId = p.Id, Subject = asunto, Body = cuerpo });
    }

    public override Task<TemplateReply> GetTemplate(GetTemplateRequest request, ServerCallContext context) =>
        Task.FromResult(ARespuesta(Obtener(request.Type, request.Channel)));

    public override async Task ListTemplates(ListTemplatesRequest request,
        IServerStreamWriter<TemplateReply> responseStream, ServerCallContext context)
    {
        foreach (var p in catalogo.Todas(request.Channel))
            await responseStream.WriteAsync(ARespuesta(p), context.CancellationToken);
    }

    private CatalogoPlantillas.Plantilla Obtener(string tipo, Channel canal)
    {
        if (string.IsNullOrWhiteSpace(tipo))
            throw new RpcException(new Status(StatusCode.InvalidArgument, "type es obligatorio."));
        if (canal == Channel.Unspecified)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "channel debe ser EMAIL o SMS."));
        return catalogo.Buscar(tipo, canal)
            ?? throw new RpcException(new Status(StatusCode.NotFound, $"No hay plantilla {tipo.ToUpperInvariant()} para {canal}."));
    }

    private static TemplateReply ARespuesta(CatalogoPlantillas.Plantilla p)
    {
        var r = new TemplateReply { TemplateId = p.Id, Type = p.Tipo, Channel = p.Canal, Subject = p.Asunto, Body = p.Cuerpo };
        r.Variables.AddRange(p.Variables);
        return r;
    }
}
