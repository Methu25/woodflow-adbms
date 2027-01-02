using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;
using WoodFlow.Application.Services;

namespace WoodFlow.Api.Controllers;

[ApiController]
[Route("api/full-payments")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class FullPaymentsController(
    FullPaymentsService service,
    IConfiguration configuration) : ControllerBase
{
    private const long MaxProofBytes = 5 * 1024 * 1024;
    private static readonly Dictionary<string, string> AllowedProofMimeToExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ["image/png"] = ".png",
        ["image/jpeg"] = ".jpg",
        ["image/webp"] = ".webp"
    };

    [Authorize(Policy = "full_payments.view")]
    [HttpGet("workspace")]
    public async Task<ActionResult<UniversalFullPaymentsWorkspaceDto>> GetWorkspace(
        [FromQuery] string? sourceType = null,
        [FromQuery] string? paymentStatus = null,
        [FromQuery] string? paymentMethod = null,
        [FromQuery] string? search = null,
        [FromQuery] DateOnly? dateFrom = null,
        [FromQuery] DateOnly? dateTo = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 15,
        CancellationToken ct = default) =>
        Ok(await service.GetWorkspaceAsync(
            new FullPaymentFilterQuery(sourceType, paymentStatus, paymentMethod, search, dateFrom, dateTo, page, pageSize),
            ct));

    [Authorize(Policy = "full_payments.view")]
    [HttpGet("{sourceType}/{sourceId:int:min(1)}")]
    public async Task<IActionResult> GetOrderDetail(string sourceType, int sourceId, CancellationToken ct) =>
        await service.GetOrderDetailAsync(sourceType, sourceId, ct) is { } detail
            ? Ok(detail)
            : NotFound(new { message = "Full payment order not found." });

    [Authorize(Policy = "full_payments.view")]
    [HttpGet("{sourceType}/{sourceId:int:min(1)}/receipt.pdf")]
    public async Task<IActionResult> GetOrderReceiptPdf(
        string sourceType,
        int sourceId,
        [FromQuery] int? depositId = null,
        CancellationToken ct = default)
    {
        var pdf = await service.GenerateOrderReceiptPdfAsync(sourceType, sourceId, depositId, ct);
        return pdf is { } doc
            ? File(doc.PdfBytes, "application/pdf", doc.FileName)
            : NotFound(new { message = "Full payment order not found." });
    }

    [Authorize(Policy = "full_payments.create")]
    [HttpPost("custom-orders/{orderId:int:min(1)}/payments")]
    [RequestSizeLimit(MaxProofBytes + 131072)]
    public async Task<IActionResult> RecordCustomOrderRemainingPayment(
        int orderId,
        [FromForm] decimal amountPaid,
        [FromForm] string paymentMethod,
        [FromForm] bool paymentReceivedConfirmed,
        [FromForm] string? referenceNumber,
        [FromForm] decimal cashReceived = 0m,
        [FromForm] string? idempotencyKey = null,
        IFormFile? receiptFile = null,
        CancellationToken ct = default)
    {
        if (ActorId is not int actorId || string.IsNullOrWhiteSpace(ActorName))
            return Forbid();

        string? storedPath = null;
        string? proofFileName = null;
        string? proofContentType = null;
        string? proofStorageKey = null;

        if (receiptFile is not null && receiptFile.Length > 0)
        {
            if (receiptFile.Length > MaxProofBytes)
                return BadRequest(new { error = "PROOF_TOO_LARGE", message = "Payment proof image must be 5 MB or smaller." });

            var contentType = receiptFile.ContentType?.Trim() ?? string.Empty;
            if (!AllowedProofMimeToExt.TryGetValue(contentType, out var ext))
                return BadRequest(new { error = "INVALID_PROOF_TYPE", message = "Only PNG, JPG, and WEBP proof images are allowed." });

            var dir = ResolveProofDirectory();
            Directory.CreateDirectory(dir);
            proofStorageKey = $"fp-ord-{orderId}-{Guid.NewGuid():N}{ext}";
            storedPath = Path.Combine(dir, proofStorageKey);
            await using (var fs = System.IO.File.Create(storedPath))
                await receiptFile.CopyToAsync(fs, ct);

            proofFileName = Path.GetFileName(receiptFile.FileName);
            if (proofFileName.Length > 200) proofFileName = proofFileName[..200];
            proofContentType = contentType;
        }

        var command = new RecordCustomOrderRemainingPaymentCommand(
            orderId,
            amountPaid,
            paymentMethod,
            referenceNumber,
            cashReceived,
            paymentReceivedConfirmed,
            idempotencyKey,
            proofFileName,
            proofContentType,
            proofStorageKey);

        var result = await service.RecordCustomOrderRemainingPaymentAsync(actorId, ActorName, command, ct);
        if (result.Error != CustomOrderPaymentError.None || result.Data is null)
        {
            if (storedPath is not null && System.IO.File.Exists(storedPath))
                System.IO.File.Delete(storedPath);
            return MapError(result);
        }

        if (result.Data.WasDuplicate && storedPath is not null && System.IO.File.Exists(storedPath))
            System.IO.File.Delete(storedPath);

        return result.Data.WasDuplicate ? Ok(result.Data) : StatusCode(201, result.Data);
    }

    [Authorize(Policy = "full_payments.create")]
    [HttpPost("retail-orders/{invoiceId:int:min(1)}/payments")]
    [RequestSizeLimit(MaxProofBytes + 131072)]
    public async Task<IActionResult> RecordRetailOrderRemainingPayment(
        int invoiceId,
        [FromForm] decimal amountPaid,
        [FromForm] string paymentMethod,
        [FromForm] bool paymentReceivedConfirmed,
        [FromForm] string? referenceNumber,
        [FromForm] decimal cashReceived = 0m,
        [FromForm] string? idempotencyKey = null,
        IFormFile? receiptFile = null,
        CancellationToken ct = default)
    {
        if (ActorId is not int actorId || string.IsNullOrWhiteSpace(ActorName))
            return Forbid();

        string? storedPath = null;
        string? proofFileName = null;
        string? proofContentType = null;
        string? proofStorageKey = null;

        if (receiptFile is not null && receiptFile.Length > 0)
        {
            if (receiptFile.Length > MaxProofBytes)
                return BadRequest(new { error = "PROOF_TOO_LARGE", message = "Payment proof image must be 5 MB or smaller." });

            var contentType = receiptFile.ContentType?.Trim() ?? string.Empty;
            if (!AllowedProofMimeToExt.TryGetValue(contentType, out var ext))
                return BadRequest(new { error = "INVALID_PROOF_TYPE", message = "Only PNG, JPG, and WEBP proof images are allowed." });

            var dir = ResolveProofDirectory();
            Directory.CreateDirectory(dir);
            proofStorageKey = $"fp-inv-{invoiceId}-{Guid.NewGuid():N}{ext}";
            storedPath = Path.Combine(dir, proofStorageKey);
            await using (var fs = System.IO.File.Create(storedPath))
                await receiptFile.CopyToAsync(fs, ct);

            proofFileName = Path.GetFileName(receiptFile.FileName);
            if (proofFileName.Length > 200) proofFileName = proofFileName[..200];
            proofContentType = contentType;
        }

        var command = new RecordRetailOrderRemainingPaymentCommand(
            invoiceId,
            amountPaid,
            paymentMethod,
            referenceNumber,
            cashReceived,
            paymentReceivedConfirmed,
            idempotencyKey,
            proofFileName,
            proofContentType,
            proofStorageKey);

        var result = await service.RecordRetailOrderRemainingPaymentAsync(actorId, ActorName, command, ct);
        if (result.Error != CustomOrderPaymentError.None || result.Data is null)
        {
            if (storedPath is not null && System.IO.File.Exists(storedPath))
                System.IO.File.Delete(storedPath);
            return MapError(result);
        }

        if (result.Data.WasDuplicate && storedPath is not null && System.IO.File.Exists(storedPath))
            System.IO.File.Delete(storedPath);

        return result.Data.WasDuplicate ? Ok(result.Data) : StatusCode(201, result.Data);
    }

    [Authorize(Policy = "full_payments.create")]
    [HttpPost("{sourceType}/{sourceId:int:min(1)}/confirm-delivery")]
    public async Task<IActionResult> ConfirmDelivery(string sourceType, int sourceId, CancellationToken ct)
    {
        if (ActorId is not int actorId || string.IsNullOrWhiteSpace(ActorName))
            return Forbid();

        var result = await service.ConfirmDeliveryAsync(sourceType, sourceId, actorId, ActorName, ct);
        return result.Error == CustomOrderPaymentError.None ? Ok(result.Data) : MapError(result);
    }

    [Authorize(Policy = "full_payments.view")]
    [HttpGet("receipts/{depositId:int:min(1)}/proof")]
    public async Task<IActionResult> GetProofImage(int depositId, CancellationToken ct)
    {
        var proof = await service.GetProofMetadataAsync(depositId, ct);
        if (proof is null || string.IsNullOrWhiteSpace(proof.ProofStorageKey))
            return NotFound(new { message = "Uploaded proof of payment not found." });

        var dir = ResolveProofDirectory();
        var fullPath = Path.Combine(dir, Path.GetFileName(proof.ProofStorageKey));
        if (!System.IO.File.Exists(fullPath))
            return NotFound(new { message = "Proof image file is unavailable on this device." });

        var contentType = string.IsNullOrWhiteSpace(proof.ProofContentType) ? "application/octet-stream" : proof.ProofContentType;
        return PhysicalFile(fullPath, contentType, enableRangeProcessing: false);
    }

    [Authorize(Policy = "full_payments.create")]
    [HttpPost("receipts/{depositId:int:min(1)}/whatsapp-retry")]
    public async Task<IActionResult> RetryWhatsApp(
        int depositId,
        [FromQuery] bool markSent = false,
        CancellationToken ct = default)
    {
        var result = await service.RetryWhatsAppAsync(depositId, markSent, ct);
        return result.Error == CustomOrderPaymentError.None ? Ok(result.Data) : MapError(result);
    }

    private string ResolveProofDirectory()
    {
        var configured = configuration["WoodFlow:PaymentProofStoragePath"];
        if (!string.IsNullOrWhiteSpace(configured))
            return configured;

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(
            string.IsNullOrWhiteSpace(localAppData) ? Path.GetTempPath() : localAppData,
            "WoodFlow",
            "payment-receipts");
    }

    private int? ActorId => int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) && id > 0 ? id : null;
    private string ActorName => User.FindFirstValue(ClaimTypes.Name) ?? string.Empty;

    private IActionResult MapError<T>(CustomOrderPaymentResult<T> result) => result.Error switch
    {
        CustomOrderPaymentError.NotFound => NotFound(new { error = result.ErrorCode, message = result.Message ?? "Not found." }),
        CustomOrderPaymentError.Conflict => Conflict(new { error = result.ErrorCode, message = result.Message ?? "Conflict." }),
        _ => BadRequest(new { error = result.ErrorCode, message = result.Message ?? "Invalid payment request." })
    };
}
