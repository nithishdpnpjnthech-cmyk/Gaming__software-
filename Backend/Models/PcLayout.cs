namespace GamingCafe.Api.Models;

public sealed class PcLayout
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public long Revision { get; set; } = 1;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public List<PcStation> Stations { get; set; } = [];
}

public sealed class PcStation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid LayoutId { get; set; }
    public string Name { get; set; } = "";
    public decimal X { get; set; }
    public decimal Y { get; set; }
    public decimal Width { get; set; }
    public decimal Height { get; set; }
    public Guid? DeviceId { get; set; }
    public Device? Device { get; set; }
}
