using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WoodFlow.Api.Security;
using WoodFlow.Application.DTOs;
using WoodFlow.Application.Services;
using WoodFlow.Domain;

namespace WoodFlow.Api.Controllers;

[ApiController]
[Route("api/pos")]
[Route("api/v1/pos")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class PosCounterController(
    CounterReceiptService service,
    PermissionService? permissionService = null,
    IConfiguration? configuration = null) : ControllerBase
{
    private const long MaxProofBytes = 5 * 1024 * 1024;
    private static readonly Dictionary<string, string> AllowedProofMimeToExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ["image/png"] = ".png",
        ["image/jpeg"] = ".jpg",
        ["image/webp"] = ".webp"
    };

    [Authorize(Policy = "sales.view")]
    [HttpGet("context")]
    public async Task<ActionResult<PosCounterContextResponseDto>> GetContext(
        CancellationToken ct,
        string? category = null,
        string? search = null) =>
        Ok(await service.GetCounterContextAsync(category, search, IsOwner, await CanEditSalesAsync(ct), ct));

    [Authorize(Policy = "sales.view")]
    [HttpGet("products")]
    public async Task<ActionResult<IReadOnlyList<PosProductDto>>> ListProducts(
        CancellationToken ct,
        string? category = null,
        string? search = null)
    {
        var context = await service.GetCounterContextAsync(category, search, IsOwner, await CanEditSalesAsync(ct), ct);
        return Ok(context.Products);
    }

    [Authorize(Policy = "sales.view")]
    [HttpGet("customers")]
    public async Task<ActionResult<IReadOnlyList<PosCustomerDto>>> ListCustomers(
        CancellationToken ct,
        string? search = null) =>
        Ok(await service.SearchCustomersAsync(search, ct));

    [Authorize(Policy = "sales.create")]
    [HttpPost("customers")]
    [RequestSizeLimit(8192)]
    public async Task<IActionResult> CreateCustomer(CreatePosCustomerRequest request, CancellationToken ct) =>
        MapResult(await service.CreateCustomerAsync(request, ct), created: true);

    [Authorize(Policy = "sales.create")]
    [HttpPost("proofs")]
    [RequestSizeLimit(MaxProofBytes + 65536)]
    public async Task<IActionResult> UploadProof(
        IFormFile file,
        [FromForm] string? kind = "PAYMENT_PROOF",
        CancellationToken ct = default)
    {
        if (ActorId is not int) return Forbid();
        if (file is null || file.Length == 0)
            return BadRequest(new { error = "EMPTY_FILE", message = "Select a PNG, JPG, or WEBP image file." });
        if (file.Length > MaxProofBytes)
            return BadRequest(new { error = "PROOF_TOO_LARGE", message = "Image must be 5 MB or smaller." });

        var contentType = file.ContentType?.Trim() ?? string.Empty;
        if (!AllowedProofMimeToExt.TryGetValue(contentType, out var ext))
            return BadRequest(new { error = "INVALID_PROOF_TYPE", message = "Only PNG, JPG, and WEBP images are allowed." });

        var isGuarantee = string.Equals(kind, "GUARANTEE_DOC", StringComparison.OrdinalIgnoreCase);
        var prefix = isGuarantee ? "pos-guar" : "pos-proof";
        var dir = ResolveProofDirectory();
        Directory.CreateDirectory(dir);
        var storageKey = $"{prefix}-{Guid.NewGuid():N}{ext}";
        var fullPath = Path.Combine(dir, storageKey);
        await using (var fs = System.IO.File.Create(fullPath))
            await file.CopyToAsync(fs, ct);

        var fileName = Path.GetFileName(file.FileName);
        if (fileName.Length > 200) fileName = fileName[..200];
        return StatusCode(201, new PosProofUploadResponseDto(fileName, contentType, storageKey));
    }

    [Authorize(Policy = "sales.view")]
    [HttpGet("invoices/{id:int:min(1)}/proof")]
    public async Task<IActionResult> GetInvoiceProof(int id, CancellationToken ct)
    {
        var proof = await service.GetInvoiceProofAsync(id, ct);
        if (proof is null || string.IsNullOrWhiteSpace(proof.ProofStorageKey))
            return NotFound(new { message = "Uploaded payment proof not found." });

        var fullPath = Path.Combine(ResolveProofDirectory(), Path.GetFileName(proof.ProofStorageKey));
        if (!System.IO.File.Exists(fullPath))
            return NotFound(new { message = "Proof image file is unavailable on this device." });

        var contentType = string.IsNullOrWhiteSpace(proof.ProofContentType) ? "application/octet-stream" : proof.ProofContentType;
        return PhysicalFile(fullPath, contentType, enableRangeProcessing: false);
    }

    [Authorize(Policy = "sales.view")]
    [HttpGet("invoices")]
    public async Task<ActionResult<PosInvoiceHistoryResponseDto>> ListInvoices(
        CancellationToken ct,
        string? search = null,
        string? paymentMode = null,
        DateOnly? date = null) =>
        Ok(await service.ListInvoicesAsync(search, paymentMode, date, ct));

    [Authorize(Policy = "sales.view")]
    [HttpGet("invoices/{id:int:min(1)}")]
    public async Task<IActionResult> GetInvoice(int id, CancellationToken ct) =>
        await service.GetInvoiceByIdAsync(id, ct) is { } invoice
            ? Ok(invoice)
            : NotFound(new { message = "Counter invoice not found." });

    [Authorize(Policy = "sales.view")]
    [HttpGet("invoices/{id:int:min(1)}/receipt.pdf")]
    public async Task<IActionResult> GetInvoiceReceiptPdf(int id, CancellationToken ct)
    {
        var pdf = await service.GenerateInvoiceReceiptPdfAsync(id, ct);
        return pdf is { } doc
            ? File(doc.PdfBytes, "application/pdf", doc.FileName)
            : NotFound(new { message = "Counter invoice not found." });
    }

    [Authorize(Policy = "sales.create")]
    [HttpPost("invoices")]
    [RequestSizeLimit(32768)]
    public async Task<IActionResult> CreateInvoice(CreatePosInvoiceRequest request, CancellationToken ct) =>
        ActorId is not int actor
            ? Forbid()
            : MapResult(await service.CreateInvoiceAsync(actor, ActorName, IsOwner, await CanEditSalesAsync(ct), request, ct), created: true);

    [Authorize(Policy = "sales.create")]
    [HttpPost("invoices/installment")]
    [RequestSizeLimit(32768)]
    public async Task<IActionResult> CreateInstallmentInvoice(CreatePosInstallmentCheckoutRequest request, CancellationToken ct)
    {
        if (ActorId is not int actor) return Forbid();
        var result = await service.CreateInstallmentCheckoutAsync(actor, ActorName, IsOwner, request, ct);
        if (result.Error != PosWriteError.None || result.Data is null)
            return MapResult(result);
        return result.Data.WasDuplicate ? Ok(result.Data) : StatusCode(201, result.Data);
    }

    [Authorize(Policy = "sales.view")]
    [HttpGet("drafts")]
    public async Task<ActionResult<IReadOnlyList<PosDraftBillDto>>> ListDrafts(CancellationToken ct) =>
        Ok(await service.ListDraftsAsync(IsOwner, await CanEditSalesAsync(ct), ct));

    [Authorize(Policy = "sales.create")]
    [HttpPost("drafts")]
    [RequestSizeLimit(65536)]
    public async Task<IActionResult> SaveDraft(SavePosDraftBillRequest request, CancellationToken ct) =>
        ActorId is not int actor
            ? Forbid()
            : MapResult(await service.SaveDraftAsync(actor, ActorName, IsOwner, await CanEditSalesAsync(ct), request, ct), created: true);

    [Authorize(Policy = "sales.create")]
    [HttpPut("drafts/{id:int:min(1)}")]
    [RequestSizeLimit(65536)]
    public async Task<IActionResult> UpdateDraft(int id, SavePosDraftBillRequest request, CancellationToken ct) =>
        ActorId is not int actor
            ? Forbid()
            : MapResult(await service.UpdateDraftAsync(id, actor, ActorName, IsOwner, await CanEditSalesAsync(ct), request, ct));

    [Authorize(Policy = "sales.edit")]
    [HttpPost("drafts/{id:int:min(1)}/approve-discount")]
    [RequestSizeLimit(8192)]
    public async Task<IActionResult> ApproveDraftDiscount(int id, ApprovePosDraftDiscountRequest request, CancellationToken ct) =>
        ActorId is not int actor
            ? Forbid()
            : MapResult(await service.ApproveDraftDiscountAsync(id, actor, ActorName, IsOwner, await CanEditSalesAsync(ct), request, ct));

    [Authorize(Policy = "sales.edit")]
    [HttpPost("drafts/{id:int:min(1)}/return")]
    [RequestSizeLimit(8192)]
    public async Task<IActionResult> ReturnDraft(int id, ReturnPosDraftRequest request, CancellationToken ct) =>
        ActorId is not int actor
            ? Forbid()
            : MapResult(await service.ReturnDraftAsync(id, actor, ActorName, IsOwner, await CanEditSalesAsync(ct), request?.Notes, ct));

    [Authorize(Policy = "sales.create")]
    [HttpDelete("drafts/{id:int:min(1)}")]
    public async Task<IActionResult> CancelDraft(int id, CancellationToken ct) =>
        ActorId is not int actor
            ? Forbid()
            : MapResult(await service.CancelDraftAsync(id, actor, ActorName, IsOwner, await CanEditSalesAsync(ct), ct));

    [Authorize(Policy = AuthorizationPolicies.OwnerOnly)]
    [HttpPost("invoices/{id:int:min(1)}/void")]
    [RequestSizeLimit(8192)]
    public async Task<IActionResult> VoidOrRefundInvoice(int id, VoidRefundInvoiceRequest request, CancellationToken ct) =>
        ActorId is not int actor ? Forbid() : MapResult(await service.VoidOrRefundInvoiceAsync(actor, ActorName, IsOwner, id, request, ct));

    [Authorize(Policy = "sales.view")]
    [HttpGet("till/current")]
    public async Task<ActionResult<PosTillSummaryDto>> GetCurrentTill(CancellationToken ct, DateOnly? date = null) =>
        Ok(await service.GetTillSummaryAsync(date, ct));

    [Authorize(Policy = "sales.view")]
    [HttpGet("till/z-report.pdf")]
    public async Task<IActionResult> GetTillZReportPdf(CancellationToken ct, DateOnly? date = null)
    {
        var pdf = await service.GenerateTillZReportPdfAsync(date, ct);
        return File(pdf.PdfBytes, "application/pdf", pdf.FileName);
    }

    [Authorize(Policy = "sales.create")]
    [HttpPut("till/count")]
    [RequestSizeLimit(4096)]
    public async Task<IActionResult> UpdateTillCount(TillDenominationRequest request, CancellationToken ct, DateOnly? date = null) =>
        ActorId is not int actor ? Forbid() : MapResult(await service.UpdateTillCountAsync(actor, date, request, ct));

    [Authorize(Policy = "sales.create")]
    [HttpPost("till/close")]
    [RequestSizeLimit(8192)]
    public async Task<IActionResult> CloseTillDay(CloseTillDayRequest request, CancellationToken ct, DateOnly? date = null) =>
        ActorId is not int actor ? Forbid() : MapResult(await service.CloseTillDayAsync(actor, ActorName, date, request, ct));

    [Authorize(Policy = AuthorizationPolicies.OwnerOnly)]
    [HttpPost("till/reopen")]
    [RequestSizeLimit(4096)]
    public async Task<IActionResult> ReopenTillDay(CancellationToken ct, DateOnly? date = null) =>
        ActorId is not int actor ? Forbid() : MapResult(await service.ReopenTillDayAsync(actor, IsOwner, date, ct));

    private int? ActorId => int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) && id > 0 ? id : null;
    private string ActorName => User.FindFirstValue(ClaimTypes.Name) ?? string.Empty;
    private bool IsOwner => User.IsInRole(Roles.Owner);

    private async Task<bool> CanEditSalesAsync(CancellationToken ct)
    {
        if (IsOwner) return true;
        if (permissionService is null || ActorId is not int actorId) return false;
        var eff = await permissionService.EffectiveAsync(actorId, Roles.Assistant, ct);
        return eff.GrantedKeys.Contains("sales.edit", StringComparer.Ordinal);
    }

    private string ResolveProofDirectory()
    {
        var configured = configuration?["WoodFlow:PaymentProofStoragePath"];
        if (!string.IsNullOrWhiteSpace(configured)) return configured;
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(
            string.IsNullOrWhiteSpace(localAppData) ? Path.GetTempPath() : localAppData,
            "WoodFlow",
            "payment-receipts");
    }

    private IActionResult MapResult<T>(PosWriteResult<T> result, bool created = false) => result.Error switch
    {
        PosWriteError.None => created ? StatusCode(201, result.Data) : Ok(result.Data),
        PosWriteError.NotFound => NotFound(new { message = result.Message ?? "Record not found." }),
        PosWriteError.OwnerAuthorizationRequired => StatusCode(StatusCodes.Status403Forbidden, new { message = result.Message ?? "Owner authorization required." }),
        PosWriteError.InsufficientStock or
        PosWriteError.DuplicatePhone or
        PosWriteError.TillClosed or
        PosWriteError.AlreadyVoided => Conflict(new { error = result.Error.ToString(), message = result.Message ?? "POS conflict occurred." }),
        _ => BadRequest(new { error = result.Error.ToString(), message = result.Message ?? "Invalid POS request." })
    };
}
