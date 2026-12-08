using Microsoft.EntityFrameworkCore;

namespace AuditoriaService.gRPC.Data;

// Un registro por notificación. La llave es el id que asignó el gateway: registrar dos veces el mismo id
// no crea dos filas (idempotencia, R4).
public class Envio
{
    public string NotificacionId { get; set; } = "";
    public int UsuarioId { get; set; }
    public string Destino { get; set; } = "";
    public string Canal { get; set; } = "";          // EMAIL o SMS
    public string Tipo { get; set; } = "";           // PEDIDO_ENVIADO, BIENVENIDA…
    public string PlantillaId { get; set; } = "";
    public string Estado { get; set; } = "";         // ENVIADA o FALLIDA
    public int Intento { get; set; }
    public string? Error { get; set; }
    public DateTime SolicitadaEl { get; set; }       // UTC
    public DateTime CompletadaEl { get; set; }       // UTC
    public double LatenciaMs { get; set; }           // CompletadaEl − SolicitadaEl
}

public class AuditoriaDbContext(DbContextOptions<AuditoriaDbContext> options) : DbContext(options)
{
    public DbSet<Envio> Envios => Set<Envio>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Envio>(e =>
        {
            e.HasKey(x => x.NotificacionId);
            e.Property(x => x.NotificacionId).HasMaxLength(64);
            e.Property(x => x.Destino).HasMaxLength(200);
            e.Property(x => x.Canal).HasMaxLength(10);
            e.Property(x => x.Tipo).HasMaxLength(50);
            e.Property(x => x.PlantillaId).HasMaxLength(80);
            e.Property(x => x.Estado).HasMaxLength(10);
            e.Property(x => x.Error).HasMaxLength(500);
            e.HasIndex(x => x.UsuarioId);
            e.HasIndex(x => x.CompletadaEl);
        });
    }
}
