using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WoodFlow.Api.Security;
using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;
using WoodFlow.Application.Services;
using WoodFlow.Domain;

namespace WoodFlow.Api.Controllers;

[ApiController]
[Route("api/quotations")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class QuotationsController(QuotationService service, IConfiguration configuration) : ControllerBase
{
    private const long MaxSketchBytes = 5 * 1024 * 1024;
    private static readonly Dictionary<string, string> AllowedSketchMimeToExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ["image/png"] = ".png",
        ["image/jpeg"] = ".jpg",
        ["image/webp"] = ".webp"
    };

    [Authorize(Policy = "quotations.view")]
    [HttpGet]
    public async Task<ActionResult<QuotationWorkspaceContextDto>> GetWorkspace(
        CancellationToken ct,
        [FromQuery] string? status = null,
        [FromQuery] string? search = null) =>
        Ok(await service.GetWorkspaceAsync(status, search, ct));

    [Authorize(Policy = "quotations.view")]
    [HttpGet("{id:int:min(1)}")]
    public async Task<IActionResult> GetById(int id, CancellationToken ct) =>
        await service.GetByIdAsync(id, ct) is { } quotation
            ? Ok(quotation)
            : NotFound(new { message = "Quotation not found." });

    [Authorize(Policy = "quotations.create")]
    [HttpPost]
    [RequestSizeLimit(32768)]
    public async Task<IActionResult> Create([FromBody] SaveCustomQuotationRequest request, CancellationToken ct) =>
        ActorId is not int actor
            ? Forbid()
            : MapResult(await service.CreateAsync(actor, IsOwner, request, ct), created: true);

    [Authorize(Policy = AuthorizationPolicies.OwnerOnly)]
    [HttpPut("{id:int:min(1)}")]
    [RequestSizeLimit(32768)]
    public async Task<IActionResult> Update(int id, [FromBody] SaveCustomQuotationRequest request, CancellationToken ct) =>
        ActorId is not int actor
            ? Forbid()
            : MapResult(await service.UpdateAsync(actor, IsOwner, id, request, ct));

    [Authorize(Policy = "quotations.delete")]
    [HttpDelete("{id:int:min(1)}")]
    public async Task<IActionResult> DeleteDraft(int id, CancellationToken ct)
    {
        if (ActorId is not int actor) return Forbid();
        var result = await service.DeleteDraftAsync(actor, id, ct);
        return result.Error == QuotationWriteError.None ? NoContent() : MapResult(result);
    }

    [Authorize(Policy = "quotations.view")]
    [HttpGet("discount-settings")]
    public async Task<ActionResult<QuotationDiscountSettingsDto>> GetDiscountSettings(CancellationToken ct) =>
        Ok(await service.GetDiscountSettingsAsync(ct));

    [Authorize(Policy = AuthorizationPolicies.OwnerOnly)]
    [HttpPut("discount-settings")]
    [RequestSizeLimit(4096)]
    public async Task<IActionResult> UpdateDiscountSettings(
        [FromBody] UpdateQuotationDiscountSettingsRequest request,
        CancellationToken ct) =>
        ActorId is not int actor
            ? Forbid()
            : MapResult(await service.UpdateDiscountSettingsAsync(actor, request, ct));

    [Authorize(Policy = "quotations.view")]
    [HttpGet("customers")]
    public async Task<ActionResult<IReadOnlyList<QuotationCustomerDto>>> SearchCustomers(
        CancellationToken ct,
        [FromQuery] string? search = null) =>
        Ok(await service.SearchCustomersAsync(search, ct));

    [Authorize(Policy = "quotations.create")]
    [HttpPost("customers")]
    [RequestSizeLimit(8192)]
    public async Task<IActionResult> CreateCustomer(
        [FromBody] CreateQuotationCustomerRequest request,
        CancellationToken ct) =>
        MapResult(await service.CreateCustomerAsync(request, ct), created: true);

    [Authorize(Policy = "quotations.create")]
    [HttpPost("{id:int:min(1)}/sketch")]
    [RequestSizeLimit(MaxSketchBytes + 65536)]
    public async Task<IActionResult> UploadSketch(int id, IFormFile? file, CancellationToken ct)
    {
        if (ActorId is not int actor) return Forbid();
        if (file is null || file.Length == 0)
            return BadRequest(new { error = "SKETCH_REQUIRED", message = "Please choose an image file to upload." });
        if (file.Length > MaxSketchBytes)
            return BadRequest(new { error = "SKETCH_TOO_LARGE", message = "Sketch image must be 5 MB or smaller." });

        var contentType = file.ContentType?.Trim() ?? string.Empty;
        if (!AllowedSketchMimeToExt.TryGetValue(contentType, out var ext))
            return BadRequest(new { error = "INVALID_SKETCH_TYPE", message = "Only PNG, JPG, and WEBP images are supported." });

        var existing = await service.GetRawRecordAsync(id, ct);
        if (existing is null)
            return NotFound(new { message = "Quotation not found." });
        if (existing.QuotationStatus == QuotationStatuses.Converted)
            return Conflict(new { error = "QUOTATION_CONVERTED", message = "Cannot upload sketch on a converted quotation." });

        var storageDir = ResolveSketchDirectory();
        Directory.CreateDirectory(storageDir);

        var storageKey = $"qt-{id}-{Guid.NewGuid():N}{ext}";
        var fullPath = Path.Combine(storageDir, storageKey);
        await using (var fs = System.IO.File.Create(fullPath))
            await file.CopyToAsync(fs, ct);

        var safeName = Path.GetFileName(file.FileName);
        if (safeName.Length > 200) safeName = safeName[..200];

        var saved = await service.SaveSketchMetadataAsync(actor, id, safeName, contentType, storageKey, ct);
        if (saved.Error != QuotationWriteError.None)
        {
            if (System.IO.File.Exists(fullPath)) System.IO.File.Delete(fullPath);
            return MapResult(saved);
        }

        if (!string.IsNullOrWhiteSpace(existing.SketchStorageKey))
        {
            var oldPath = Path.Combine(storageDir, Path.GetFileName(existing.SketchStorageKey));
            if (System.IO.File.Exists(oldPath)) System.IO.File.Delete(oldPath);
        }

        return Ok(saved.Data);
    }

    [Authorize(Policy = "quotations.view")]
    [HttpGet("{id:int:min(1)}/sketch")]
    public async Task<IActionResult> GetSketch(int id, CancellationToken ct)
    {
        var record = await service.GetRawRecordAsync(id, ct);
        if (record is null || string.IsNullOrWhiteSpace(record.SketchStorageKey))
            return NotFound(new { message = "Sketch not found." });

        var storageDir = ResolveSketchDirectory();
        var safeKey = Path.GetFileName(record.SketchStorageKey);
        var fullPath = Path.Combine(storageDir, safeKey);
        if (!System.IO.File.Exists(fullPath))
            return NotFound(new { message = "Sketch file is unavailable on this device." });

        var contentType = string.IsNullOrWhiteSpace(record.SketchContentType) ? "application/octet-stream" : record.SketchContentType;
        return PhysicalFile(fullPath, contentType, enableRangeProcessing: false);
    }

    private string ResolveSketchDirectory()
    {
        var configured = configuration["WoodFlow:SketchStoragePath"];
        if (!string.IsNullOrWhiteSpace(configured))
            return configured;

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(string.IsNullOrWhiteSpace(localAppData) ? Path.GetTempPath() : localAppData, "WoodFlow", "quotation-sketches");
    }

    private int? ActorId => int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) && id > 0 ? id : null;
    private bool IsOwner => User.IsInRole(Roles.Owner);

    private IActionResult MapResult<T>(QuotationWriteResult<T> result, bool created = false) => result.Error switch
    {
        QuotationWriteError.None => created ? StatusCode(201, result.Data) : Ok(result.Data),
        QuotationWriteError.NotFound => NotFound(new { error = result.ErrorCode, message = result.Message ?? "Record not found." }),
        QuotationWriteError.Conflict or QuotationWriteError.DuplicatePhone =>
            Conflict(new { error = result.ErrorCode, message = result.Message ?? "Conflict occurred." }),
        _ => BadRequest(new { error = result.ErrorCode, message = result.Message ?? "Invalid quotation request." })
    };
}
