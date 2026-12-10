using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using GamingCafe.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GamingCafe.Api.Controllers;

public sealed record CreateLayoutRequest([Required, StringLength(100)] string Name);
public sealed record UpdateLayoutRequest([Required, StringLength(100)] string Name, [Range(1, long.MaxValue)] long Revision);
public sealed record SaveStationRequest([Required, StringLength(100)] string Name,
    [Range(typeof(decimal), "0", "100000")] decimal X, [Range(typeof(decimal), "0", "100000")] decimal Y,
    [Range(typeof(decimal), "0.01", "100000")] decimal Width, [Range(typeof(decimal), "0.01", "100000")] decimal Height,
    [Range(1, long.MaxValue)] long Revision);
public sealed record AssignStationRequest(Guid DeviceId, [Range(1, long.MaxValue)] long Revision, Guid? SourceStationId);

[ApiController]
[Route("api/layouts")]
[Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
public sealed class LayoutsController(LayoutService service) : ControllerBase
{
    [HttpGet]
    public Task<List<LayoutSummary>> List(CancellationToken ct) => service.ListAsync(ct);

    [HttpGet("{id:guid}")]
    [HttpGet("{id:guid}/status")]
    public async Task<ActionResult<LayoutDetails>> Get(Guid id, CancellationToken ct) =>
        await service.GetAsync(id, ct) is { } layout ? Ok(layout) : NotFound();

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPost]
    public Task<IActionResult> Create(CreateLayoutRequest request, CancellationToken ct) =>
        Write(actor => service.CreateAsync(request.Name.Trim(), actor, ct));
    
    [HttpGet("{id:guid}/available-devices")]
    public async Task<ActionResult<List<AvailableLayoutDevice>>> Available(Guid id, CancellationToken ct) =>
        await service.AvailableAsync(id, ct) is { } devices ? Ok(devices) : NotFound();


    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPut("{id:guid}")]
    public Task<IActionResult> Update(Guid id, UpdateLayoutRequest request, CancellationToken ct) =>
        Write(actor => service.RenameAsync(id, request.Revision, request.Name.Trim(), actor, ct));

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpDelete("{id:guid}")]
    public Task<IActionResult> Delete(Guid id, [FromQuery, Range(1, long.MaxValue)] long revision, CancellationToken ct) =>
        Write(actor => service.DeleteAsync(id, revision, actor, ct));

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPost("{id:guid}/stations")]
    public Task<IActionResult> AddStation(Guid id, SaveStationRequest request, CancellationToken ct) =>
        SaveStation(id, null, request, ct);

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPut("{id:guid}/stations/{stationId:guid}")]
    public Task<IActionResult> UpdateStation(Guid id, Guid stationId, SaveStationRequest request, CancellationToken ct) =>
        SaveStation(id, stationId, request, ct);

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpDelete("{id:guid}/stations/{stationId:guid}")]
    public Task<IActionResult> DeleteStation(Guid id, Guid stationId, [FromQuery, Range(1, long.MaxValue)] long revision, CancellationToken ct) =>
        Write(actor => service.DeleteStationAsync(id, stationId, revision, actor, ct));

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPut("{id:guid}/stations/{stationId:guid}/device")]
    public Task<IActionResult> Assign(Guid id, Guid stationId, AssignStationRequest request, CancellationToken ct) =>
        request.DeviceId == Guid.Empty || request.SourceStationId == Guid.Empty
            ? Task.FromResult<IActionResult>(BadRequest())
            : Write(actor => service.MapAsync(id, stationId, request.Revision, request.DeviceId, request.SourceStationId, actor, ct));

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpDelete("{id:guid}/stations/{stationId:guid}/device")]
    public Task<IActionResult> Unassign(Guid id, Guid stationId, [FromQuery, Range(1, long.MaxValue)] long revision, CancellationToken ct) =>
        Write(actor => service.MapAsync(id, stationId, revision, null, null, actor, ct));

    private Task<IActionResult> SaveStation(Guid id, Guid? stationId, SaveStationRequest request, CancellationToken ct) =>
        Write(actor => service.SaveStationAsync(id, stationId, request.Revision, request.Name.Trim(),
            request.X, request.Y, request.Width, request.Height, actor, ct));

    private async Task<IActionResult> Write(Func<Guid, Task<LayoutMutationResult>> write)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actor) || actor == Guid.Empty)
            return Forbid();

        var result = await write(actor);
        return result.Status switch
        {
            201 => StatusCode(201, new { result.Id }),
            200 => Ok(new { result.Id }),
            204 => NoContent(),
            404 => NotFound(),
            _ => Conflict(new { code = result.Code ?? LayoutConflictCodes.RevisionChanged, message = ConflictMessage(result.Code) })
        };
    }

    private static string ConflictMessage(string? code) => code switch
    {
        LayoutConflictCodes.DuplicateStationName => "Another station in this layout already has that name.",
        LayoutConflictCodes.StationOverlap => "The station overlaps another station in this layout.",
        LayoutConflictCodes.StationHasDevice => "Unassign the PC before removing this station.",
        LayoutConflictCodes.StationAlreadyMapped => "This station already has a PC assigned.",
        LayoutConflictCodes.DeviceNotApproved => "Only approved PCs can be placed on the floor.",
        LayoutConflictCodes.DeviceMappedElsewhere or LayoutConflictCodes.DuplicateMapping =>
            "That PC is already assigned to another station.",
        _ => "Someone else changed this layout. Reload it and review the latest version before saving again."
    };
}
