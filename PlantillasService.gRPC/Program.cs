// PlantillasService.gRPC · puerto 7005 (HTTP/2) · sin base de datos: las plantillas viven en CatalogoPlantillas.
using PlantillasService.gRPC.Services;
using PlantillasService.gRPC.Observabilidad;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}")
    .CreateLogger();

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog();

builder.Services.AddSingleton<CatalogoPlantillas>();
builder.Services.AddGrpc(options => options.EnableDetailedErrors = true);
builder.Services.AgregarTelemetria(builder.Configuration, "plantillas");   // Tarea 3: trazas a Jaeger
builder.Services.AddGrpcReflection();
builder.Services.AddGrpcHealthChecks(o => o.UseHealthChecksCache = false)
    .AddCheck("proceso", () => Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy());

var app = builder.Build();

app.MapGrpcService<PlantillaGrpcService>();
app.MapGrpcReflectionService();
app.MapGrpcHealthChecksService();

Log.Information("PlantillasService.gRPC escuchando en el puerto 7005 (HTTP/2)");
app.Run();
