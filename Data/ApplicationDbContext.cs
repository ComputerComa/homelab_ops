using HomelabOps.Approvals;
using HomelabOps.Incidents;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace HomelabOps.Data;

public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : IdentityDbContext<ApplicationUser>(options)
{
    public DbSet<ApprovalRequest> ApprovalRequests => Set<ApprovalRequest>();
    public DbSet<ApprovalCallback> ApprovalCallbacks => Set<ApprovalCallback>();
    public DbSet<ApprovalDevice> ApprovalDevices => Set<ApprovalDevice>();
    public DbSet<ApprovalDelivery> ApprovalDeliveries => Set<ApprovalDelivery>();
    public DbSet<AgentCredential> AgentCredentials => Set<AgentCredential>();
    public DbSet<Incident> Incidents => Set<Incident>();
    public DbSet<IncidentEntry> IncidentEntries => Set<IncidentEntry>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        var approvals = builder.Entity<ApprovalRequest>();
        approvals.HasOne<Incident>().WithMany().HasForeignKey(item => item.IncidentId).OnDelete(DeleteBehavior.Restrict);
        approvals.Property(item => item.State).HasConversion<string>();
        approvals.HasIndex(item => new { item.State, item.RequestedUtc });

        builder.Entity<ApprovalTelegramSetting>().ToTable("ApprovalTelegramSettings");
        var callbacks = builder.Entity<ApprovalCallback>();
        callbacks.HasIndex(item => item.RequestId).IsUnique();
        callbacks.HasIndex(item => item.ExpiresUtc);
        callbacks.HasOne<ApprovalRequest>().WithMany().HasForeignKey(item => item.RequestId);
        var devices = builder.Entity<ApprovalDevice>();
        devices.HasIndex(device => device.SecretHash).IsUnique();
        devices.HasOne<ApplicationUser>().WithMany().HasForeignKey(device => device.UserId);
        var deliveries = builder.Entity<ApprovalDelivery>();
        deliveries.HasKey(delivery => new { delivery.DeviceId, delivery.RequestId });
        deliveries.HasOne<ApprovalDevice>().WithMany().HasForeignKey(delivery => delivery.DeviceId);
        deliveries.HasOne<ApprovalRequest>().WithMany().HasForeignKey(delivery => delivery.RequestId);

        var agents = builder.Entity<AgentCredential>();
        agents.HasKey(agent => agent.Name);
        agents.Property(agent => agent.Name).UseCollation("NOCASE");
        agents.HasIndex(agent => agent.TokenHash).IsUnique();

        builder.Entity<Incident>().HasIndex(incident => incident.OpenedUtc);
        builder.Entity<Incident>().HasMany(incident => incident.Entries).WithOne()
            .HasForeignKey(entry => entry.IncidentId).OnDelete(DeleteBehavior.Restrict);

        var entries = builder.Entity<IncidentEntry>();
        entries.Property(entry => entry.Section).HasConversion<string>();
        entries.HasIndex(entry => new { entry.IncidentId, entry.OperationId }).IsUnique();
        entries.HasIndex(entry => entry.IncidentId, "OneResolutionPerIncident")
            .IsUnique().HasFilter("Section = 'Resolution'");
    }
}
