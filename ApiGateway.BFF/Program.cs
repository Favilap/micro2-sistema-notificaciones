// ApiGateway.BFF · Sistema de Notificaciones · puerto 5000 · REST público afuera, gRPC y SQS adentro.
//   Afuera: el navegador, Postman y Swagger hablan JSON por HTTP/1.1 (R1: JWT y Swagger).
//   Adentro: gRPC (HTTP/2) con Usuarios (7002), Plantillas (7005) y Auditoría (7006) (R2),
//            y SQS para la cola «notificaciones-envios» (R3).
//   R5: cada cliente gRPC lleva Polly (reintento + circuit breaker + timeout); /health/live y /health/ready.
//   Tarea 3: trazas a Jaeger, métricas a CloudWatch (LocalStack) y el tablero en /tablero.
using System.Text;
using System.Threading.RateLimiting;
using Amazon.CloudWatch;
using Amazon.Runtime;
using Amazon.SQS;
using ApiGateway.BFF.Errores;
using ApiGateway.BFF.Mensajeria;
using ApiGateway.BFF.Metricas;
using ApiGateway.BFF.Observabilidad;
using ApiGateway.BFF.Resiliencia;
using ApiGateway.BFF.Salud;
using ApiGateway.BFF.Seguridad;
using ECommerceGRPC.Users;
using Notificaciones.Auditoria;
using Notificaciones.Plantillas;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
    .MinimumLevel.Override("System.Net.Http", Serilog.Events.LogEventLevel.Warning)
    // Polly ya se registra con líneas propias (Resiliencia/ResilienciaGrpc.cs): su telemetría repetía cada evento con la traza completa.
    .MinimumLevel.Override("Polly", Serilog.Events.LogEventLevel.Fatal)
    .MinimumLevel.Override("Grpc", Serilog.Events.LogEventLevel.Warning)
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}")
    .CreateLogger();

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog();
var config = builder.Configuration;

builder.Services.AddControllers();
builder.Services.AddHttpContextAccessor();
builder.Services.AddProblemDetails();
// Traduce los errores gRPC (NotFound, InvalidArgument, Unavailable…) a códigos HTTP (404, 400, 503…).
builder.Services.AddExceptionHandler<RpcExceptionHandler>();

// ── Métricas por protocolo y propagación de identidad ─────────────────────
builder.Services.AddSingleton<MetricasProtocolo>();
builder.Services.AddSingleton<MetricasGrpcInterceptor>();
builder.Services.AddSingleton<PropagarIdentidadInterceptor>();
builder.Services.AddSingleton<EventosResiliencia>();      // Clase 4: intentos, reintentos y estado de cada circuito

// ── Clientes gRPC: el gateway llama a los servicios de adentro ────────────
builder.Services.AddGrpcClient<UserService.UserServiceClient>(o =>
        o.Address = new Uri(config["GrpcServicios:Usuarios"]!))
    .AddInterceptor<PropagarIdentidadInterceptor>()
    .AddInterceptor<MetricasGrpcInterceptor>()
    .ConResiliencia("usuarios");                        // R5: Resiliencia/ResilienciaGrpc.cs

builder.Services.AddGrpcClient<PlantillaService.PlantillaServiceClient>(o =>
        o.Address = new Uri(config["GrpcServicios:Plantillas"]!))
    .AddInterceptor<PropagarIdentidadInterceptor>()
    .AddInterceptor<MetricasGrpcInterceptor>()
    .ConResiliencia("plantillas");

builder.Services.AddGrpcClient<AuditService.AuditServiceClient>(o =>
        o.Address = new Uri(config["GrpcServicios:Auditoria"]!))
    .AddInterceptor<PropagarIdentidadInterceptor>()
    .AddInterceptor<MetricasGrpcInterceptor>()
    .ConResiliencia("auditoria");

// ── R3 · Cola de envíos en SQS (LocalStack). Con AWS real se quita ServiceURL y se usan credenciales reales.
builder.Services.AddSingleton<IAmazonSQS>(_ => new AmazonSQSClient(
    new BasicAWSCredentials("test", "test"),
    new AmazonSQSConfig { ServiceURL = config["AWS:ServiceURL"], AuthenticationRegion = config["AWS:Region"] }));
builder.Services.AddSingleton<PublicadorNotificaciones>();

// ── Tarea 3 · Observabilidad: trazas (Jaeger), métricas (CloudWatch) y caché opcional de usuarios ──
builder.Services.AgregarTelemetria(config, "gateway");
builder.Services.AddSingleton<IAmazonCloudWatch>(_ => new AmazonCloudWatchClient(
    new BasicAWSCredentials("test", "test"),
    new AmazonCloudWatchConfig { ServiceURL = config["AWS:ServiceURL"], AuthenticationRegion = config["AWS:Region"] }));
builder.Services.AddSingleton<MetricasCloudWatch>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<MetricasCloudWatch>());
builder.Services.AddMemoryCache();   // Optimizacion:CacheUsuariosSegundos (paso 6 de la Tarea 3)

// ── JWT propio: el gateway emite el token y lo valida ─────────────────────
builder.Services.AddSingleton<TokenService>();
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        o.MapInboundClaims = false;            // deja los nombres cortos: sub, email, role
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = config["Jwt:Emisor"],              // ApiGateway.BFF
            ValidateAudience = true,
            ValidAudience = config["Jwt:Audiencia"],
            ValidateLifetime = true,
            ClockSkew = TimeSpan.Zero,                       // vencido es vencido, sin 5 min de gracia
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(config["Jwt:Clave"]!)),
            NameClaimType = "email",
            RoleClaimType = "role",
        };
    });
builder.Services.AddAuthorization();

// ── Rate limiting diferenciado por endpoint ───────────────────────────────
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.OnRejected = async (ctx, ct) =>
    {
        if (ctx.Lease.TryGetMetadata(MetadataName.RetryAfter, out var espera))
            ctx.HttpContext.Response.Headers.RetryAfter = ((int)espera.TotalSeconds).ToString();
        await ctx.HttpContext.Response.WriteAsJsonAsync(
            new { error = "Demasiadas solicitudes. Espere y vuelva a intentar." }, ct);
    };

    // Lecturas públicas: 10 solicitudes cada 10 segundos por dirección IP.
    o.AddPolicy("lecturas", http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "sin-ip",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromSeconds(10) }));

    // R3 · Notificaciones: 300 por minuto por usuario. Deja pasar «cien solicitudes seguidas» y frena un abuso.
    o.AddPolicy("notificaciones", http => RateLimitPartition.GetFixedWindowLimiter(
        http.User.Identity?.Name ?? "anonimo",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 300, Window = TimeSpan.FromMinutes(1) }));

    // Inicio de sesión: 10 intentos por minuto por IP (frena a quien adivina claves).
    o.AddPolicy("login", http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "sin-ip",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));

    // Consultas del estado de una notificación: 600 por minuto por usuario (las pruebas de carga consultan seguido).
    o.AddPolicy("consultas", http => RateLimitPartition.GetFixedWindowLimiter(
        http.User.Identity?.Name ?? "anonimo",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 600, Window = TimeSpan.FromMinutes(1) }));
});

// ── Swagger UI: la documentación se arma sola con los controladores ───────
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Sistema de Notificaciones Inteligente · ApiGateway.BFF",
        Version = "v1",
        Description = "Recibe solicitudes de notificación por REST y las envía de forma asíncrona por SQS. " +
                      "Inicie sesión en POST /api/auth/login y pegue el token en «Authorize».",
    });
    c.IncludeXmlComments(Path.Combine(AppContext.BaseDirectory, "ApiGateway.BFF.xml"));
    // Botón «Authorize»: se pega el token y Swagger lo envía en el encabezado Authorization.
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        Description = "Pegue solo el token (sin la palabra Bearer).",
    });
    c.AddSecurityRequirement(doc => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("Bearer", doc)] = [],
    });
});

// ── Clase 4 · Health checks ──────────────────────────────────────────────
//   Liveness  (/health/live):  ¿el proceso del gateway está vivo? No le pregunta a nadie más.
//   Readiness (/health/ready): ¿puede atender? Le pregunta a cada servicio gRPC del que depende.
var salud = builder.Services.AddHealthChecks();
salud.AddCheck("usuarios", new SaludServicioGrpc(config["GrpcServicios:Usuarios"]!), tags: ["ready"]);
salud.AddCheck("plantillas", new SaludServicioGrpc(config["GrpcServicios:Plantillas"]!), tags: ["ready"]);
salud.AddCheck("auditoria", new SaludServicioGrpc(config["GrpcServicios:Auditoria"]!), tags: ["ready"]);

var app = builder.Build();
app.Services.GetRequiredService<MetricasCloudWatch>().Declarar("NotificacionesAceptadas", "Errores5xx");

app.UseExceptionHandler();
app.UseMiddleware<MetricasRestMiddleware>();   // mide cada solicitud REST que entra
app.UseMiddleware<MedirNotificacionesMiddleware>();   // Tarea 3: latencia de POST /api/v1/notificaciones → CloudWatch
app.UseSwagger();
app.UseSwaggerUI();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapControllers();
app.MapGet("/health", () => Results.Ok(new { estado = "ok", servicio = "ApiGateway.BFF" }))
   .ExcludeFromDescription();
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false, ResponseWriter = RespuestaSalud.Escribir });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready"), ResponseWriter = RespuestaSalud.Escribir });

Log.Information("ApiGateway.BFF escuchando en http://localhost:5000 · Swagger en /swagger");
app.Run();
