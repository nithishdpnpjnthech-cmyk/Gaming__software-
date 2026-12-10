namespace GamingCafe.Api.Models;

internal sealed class SessionOperation
{
    public Guid CallerId { get; init; }
    public string Operation { get; init; } = null!;
    public string Key { get; init; } = null!;
    public string Fingerprint { get; init; } = null!;
    public int StatusCode { get; init; }
    public string ResponseBody { get; init; } = null!;
    public DateTime CreatedAtUtc { get; init; }
}
