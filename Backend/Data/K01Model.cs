using GamingCafe.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Data;

internal static class K01Model
{
    public static void ConfigureK01(this ModelBuilder model)
    {
        model.Entity<PcLayout>(e =>
        {
            e.ToTable("pc_layouts");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.Name).HasColumnName("name").HasMaxLength(100);
            e.Property(x => x.Revision).HasColumnName("revision").IsConcurrencyToken();
            e.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        });
        model.Entity<PcStation>(e =>
        {
            e.ToTable("pc_stations");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.LayoutId).HasColumnName("layout_id");
            e.Property(x => x.Name).HasColumnName("name").HasMaxLength(100);
            e.Property(x => x.X).HasColumnName("x");
            e.Property(x => x.Y).HasColumnName("y");
            e.Property(x => x.Width).HasColumnName("width");
            e.Property(x => x.Height).HasColumnName("height");
            e.Property(x => x.DeviceId).HasColumnName("device_id");
            e.HasIndex(x => new { x.LayoutId, x.Name }).IsUnique();
            e.HasIndex(x => x.DeviceId).IsUnique();
            e.HasOne<PcLayout>().WithMany(x => x.Stations).HasForeignKey(x => x.LayoutId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Device).WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<DeviceTelemetry>(e =>
        {
            e.ToTable("device_telemetry");
            e.HasKey(x => x.DeviceId);
            e.Property(x => x.DeviceId).HasColumnName("device_id");
            e.Property(x => x.ReceivedAtUtc).HasColumnName("received_at_utc");
            e.Property(x => x.Payload).HasColumnName("payload").HasColumnType("jsonb");
            e.HasOne<Device>().WithOne().HasForeignKey<DeviceTelemetry>(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<DeviceStatus>().Property(x => x.ObservationEpoch).HasColumnName("observation_epoch").HasMaxLength(128);
        model.Entity<Device>().Property(x => x.MaintenanceUntilUtc).HasColumnName("maintenance_until_utc");
    }
}
