using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;
using WoodFlow.Application.Services;

namespace WoodFlow.Api.Controllers;

[ApiController]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class CustomOrderPaymentsController(
    CustomOrderPaymentService service,
    IConfiguration configuration) : ControllerBase
{
    private const long MaxProofBytes = 5 * 1024 * 1024;
    private static readonly Dictionary<string, string> AllowedProofMimeToExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ["image/png"] = ".png",
        ["image/jpeg"] = ".jpg",
        ["image/webp"] = ".webp"
    };

    [Authorize(Policy = "quotations.create")]
    [HttpPost("api/quotations/{quotationId:int:min(1)}/pay-full")]
    [RequestSizeLimit(MaxProofBytes + 131072)]
    public async Task<IActionResult> PayInFull(
        int quotationId,
        [FromForm] decimal amountPaid,
        [FromForm] string paymentMethod,
        [FromForm] bool paymentReceivedConfirmed,
        [FromForm] string? referenceNumber,
        [FromForm] string? idempotencyKey,
        IFormFile? receiptFile,
        CancellationToken ct)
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
                return BadRequest(new { error = "PROOF_TOO_LARGE", message = "Payment receipt image must be 5 MB or smaller." });

            var contentType = receiptFile.ContentType?.Trim() ?? string.Empty;
            if (!AllowedProofMimeToExt.TryGetValue(contentType, out var ext))
                return BadRequest(new { error = "INVALID_PROOF_TYPE", message = "Only PNG, JPG, and WEBP receipt images are allowed." });

            var dir = ResolveProofDirectory();
            Directory.CreateDirectory(dir);
            proofStorageKey = $"pay-qt-{quotationId}-{Guid.NewGuid():N}{ext}";
            storedPath = Path.Combine(dir, proofStorageKey);
            await using (var fs = System.IO.File.Create(storedPath))
                await receiptFile.CopyToAsync(fs, ct);

            proofFileName = Path.GetFileName(receiptFile.FileName);
            if (proofFileName.Length > 200) proofFileName = proofFileName[..200];
            proofContentType = contentType;
        }

        var command = new RecordFullPaymentCommand(
            quotationId,
            amountPaid,
            paymentMethod,
            referenceNumber,
            paymentReceivedConfirmed,
            idempotencyKey,
            proofFileName,
            proofContentType,
            proofStorageKey);

        var result = await service.RecordFullPaymentAsync(actorId, ActorName, command, ct);
        if (result.Error != CustomOrderPaymentError.None || result.Data is null)
        {
            if (storedPath is not null && System.IO.File.Exists(storedPath))
                System.IO.File.Delete(storedPath);
            return MapError(result);
        }

        // If this was an idempotent duplicate retry, remove the unused duplicate upload file
        if (result.Data.WasDuplicate && storedPath is not null && System.IO.File.Exists(storedPath))
            System.IO.File.Delete(storedPath);

        return result.Data.WasDuplicate ? Ok(result.Data) : StatusCode(201, result.Data);
    }

    [Authorize(Policy = "quotations.view")]
    [HttpGet("api/quotations/{quotationId:int:min(1)}/payment")]
    public async Task<IActionResult> GetPaymentReceipt(int quotationId, CancellationToken ct) =>
        await service.GetPaymentByQuotationIdAsync(quotationId, ct) is { } receipt
            ? Ok(receipt)
            : NotFound(new { message = "No payment receipt found for this custom order." });

    [Authorize(Policy = "quotations.view")]
    [HttpGet("api/custom-orders/receipts/{depositId:int:min(1)}/proof")]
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

    [Authorize(Policy = "quotations.create")]
    [HttpPost("api/custom-orders/receipts/{depositId:int:min(1)}/whatsapp-retry")]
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
