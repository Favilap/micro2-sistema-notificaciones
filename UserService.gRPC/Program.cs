// UserService.gRPC · puerto 7002 (HTTP/2) · base UserDB (la misma de UserService REST)
using Microsoft.EntityFrameworkCore;
using UserService.gRPC.Observabilidad;
using Serilog;
using UserService.gRPC.Data;
using UserService.gRPC.Services;

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}")
    .CreateLogger();

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog();

builder.Services.AddDbContext<UserDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("SqlServer")));

builder.Services.AddSingleton<UserEventNotifier>();

builder.Services.AddGrpc(options => options.EnableDetailedErrors = true);
builder.Services.AgregarTelemetria(builder.Configuration, "usuarios");   // Tarea 3: trazas a Jaeger
builder.Services.AddGrpcReflection();
// Clase 4: servicio de salud estándar de gRPC (grpc.health.v1). El gateway lo consulta en /health/ready.
builder.Services.AddGrpcHealthChecks(o => o.UseHealthChecksCache = false)   // responde en el momento, sin caché
    .AddCheck("proceso", () => Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy());

var app = builder.Build();

app.MapGrpcService<UserGrpcService>();
app.MapGrpcReflectionService();
app.MapGrpcHealthChecksService();

// Proyecto · la primera consulta a la base (EF Core + conexión a SQL Server) tarda más de 1 s, que es el timeout
// por intento del gateway: sin esto, la primera notificación después de arrancar responde 504.
// Se hace la misma consulta que GetUser, antes de atender (como ProductService.gRPC en la Clase 4).
try
{
    var reloj = System.Diagnostics.Stopwatch.StartNew();
    using var calentar = app.Services.CreateScope();
    int id = 1;
    await calentar.ServiceProvider.GetRequiredService<UserDbContext>().Users.AsNoTracking()
        .FirstOrDefaultAsync(u => u.Id == id);
    Log.Information("Conexión a la base lista en {Ms} ms", reloj.ElapsedMilliseconds);
}
catch (Exception ex) { Log.Warning("No se pudo calentar la conexión a la base: {Error}", ex.Message); }

Log.Information("UserService.gRPC escuchando en el puerto 7002 (HTTP/2)");
app.Run();
