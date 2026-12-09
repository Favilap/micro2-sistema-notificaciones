// AuditoriaService.gRPC · puerto 7006 (HTTP/2) · base AuditoriaDB (la crea este servicio al arrancar).
using AuditoriaService.gRPC.Data;
using AuditoriaService.gRPC.Services;
using Microsoft.EntityFrameworkCore;
using AuditoriaService.gRPC.Observabilidad;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}")
    .CreateLogger();

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog();

builder.Services.AddDbContext<AuditoriaDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("SqlServer")));

builder.Services.AddGrpc(options => options.EnableDetailedErrors = true);
builder.Services.AgregarTelemetria(builder.Configuration, "auditoria");   // Tarea 3: trazas a Jaeger
builder.Services.AddGrpcReflection();
builder.Services.AddGrpcHealthChecks(o => o.UseHealthChecksCache = false)
    .AddCheck("proceso", () => Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy());

var app = builder.Build();

// Crea la base y la tabla si no existen. SQL Server puede tardar en aceptar conexiones: se reintenta cada 3 s.
for (var intento = 1; ; intento++)
{
    try
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuditoriaDbContext>();
        await db.Database.EnsureCreatedAsync();
        // Calienta EF y la conexión con las mismas consultas que se atienden: la primera tarda más de 1 s,
        // que es el timeout por intento de quien llama (gateway y consumidor).
        string id = "calentar";
        await db.Envios.AsNoTracking().FirstOrDefaultAsync(x => x.NotificacionId == id);
        await db.Envios.FindAsync(id);
        await db.Envios.AsNoTracking().Select(x => new { x.Canal, x.Tipo, x.Estado, x.LatenciaMs }).Take(1).ToListAsync();
        Log.Information("Base AuditoriaDB lista");
        break;
    }
    catch (Exception ex) when (intento < 40)
    {
        Log.Warning("La base todavía no responde (intento {Intento} de 40): {Motivo}. Reintento en 3 s",
            intento, ex.GetBaseException().Message);
        await Task.Delay(3000);
    }
}

app.MapGrpcService<AuditGrpcService>();
app.MapGrpcReflectionService();
app.MapGrpcHealthChecksService();

Log.Information("AuditoriaService.gRPC escuchando en el puerto 7006 (HTTP/2)");
app.Run();
