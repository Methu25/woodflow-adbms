using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WoodFlow.Api.Security;
using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;
using WoodFlow.Application.Services;

namespace WoodFlow.Api.Controllers;

[ApiController]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class CustomOrderInstallmentsController(
    CustomOrderInstallmentService service,
    PermissionService permissionService,
    IConfiguration configuration) : ControllerBase
{
    private const long MaxFileBytes = 5 * 1024 * 1024;
    private static readonly Dictionary<string, string> AllowedMimeToExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ["image/png"] = ".png",
        ["image/jpeg"] = ".jpg",
        ["image/webp"] = ".webp"
    };

    [Authorize(Policy = "BusinessAccess")]
    [HttpGet("api/installments/policy")]
    public async Task<IActionResult> GetPolicy(CancellationToken ct) =>
        Ok(await service.GetPolicyAsync(ct));

    [Authorize(Policy = "installments.view")]
    [HttpGet("api/installments/workspace")]
    public async Task<IActionResult> GetUniversalWorkspace(
        [FromQuery] string? sourceType = null,
        [FromQuery] string? status = null,
        [FromQuery] int? planCount = null,
        [FromQuery] string? search = null,
        CancellationToken ct = default)
    {
        if (ActorId is not int actorId) return Forbid();
        var workspace = await service.GetUniversalWorkspaceAsync(
            includeCustom: true, includeRetail: true, sourceType, status, planCount, search, ct);
        return Ok(workspace);
    }

    [Authorize(Policy = "installments.view")]
    [HttpGet("api/installments/{agreementId:int:min(1)}")]
    public async Task<IActionResult> GetUniversalAgreement(int agreementId, CancellationToken ct)
    {
        if (ActorId is not int) return Forbid();
        var agreement = await service.GetByAgreementIdAsync(agreementId, ct);
        if (agreement is null) return NotFound(new { message = "Installment agreement not found." });
        return Ok(agreement);
    }

    [Authorize(Policy = "installments.create")]
    [HttpPost("api/installments/{agreementId:int:min(1)}/preview-allocation")]
    public async Task<IActionResult> PreviewAllocation(
        int agreementId,
        [FromQuery] decimal amountPaid,
        CancellationToken ct)
    {
        if (ActorId is not int) return Forbid();
        var result = await service.PreviewAllocationAsync(agreementId, amountPaid, ct);
        return result.Error == CustomOrderPaymentError.None ? Ok(result.Data) : MapError(result);
    }

    [Authorize(Policy = "installments.create")]
    [HttpPost("api/installments/{agreementId:int:min(1)}/payments")]
    [RequestSizeLimit(MaxFileBytes + 131072)]
    public async Task<IActionResult> RecordUniversalInstallmentPayment(
        int agreementId,
        [FromForm] decimal amountPaid,
        [FromForm] string paymentMethod,
        [FromForm] bool paymentReceivedConfirmed,
        [FromForm] string? referenceNumber,
        [FromForm] string? idempotencyKey,
        IFormFile? receiptFile,
        CancellationToken ct)
    {
        if (ActorId is not int || string.IsNullOrWhiteSpace(ActorName)) return Forbid();
        return await RecordInstallmentPayment(
            agreementId, amountPaid, paymentMethod, paymentReceivedConfirmed,
            referenceNumber, idempotencyKey, receiptFile, ct);
    }

    [Authorize(Policy = AuthorizationPolicies.OwnerOnly)]
    [HttpPut("api/installments/{agreementId:int:min(1)}")]
    public async Task<IActionResult> EditAgreement(
        int agreementId,
        [FromBody] EditInstallmentAgreementCommand command,
        CancellationToken ct)
    {
        if (ActorId is not int actorId) return Forbid();
        var result = await service.EditAgreementAsync(agreementId, actorId, ActorRole, command, ct);
        return result.Error == CustomOrderPaymentError.None ? Ok(result.Data) : MapError(result);
    }

    [Authorize(Policy = AuthorizationPolicies.OwnerOnly)]
    [HttpPost("api/installments/{agreementId:int:min(1)}/cancel")]
    public async Task<IActionResult> CancelAgreement(
        int agreementId,
        [FromBody] CancelInstallmentAgreementCommand command,
        CancellationToken ct)
    {
        if (ActorId is not int actorId || string.IsNullOrWhiteSpace(ActorName)) return Forbid();
        var existing = await service.GetByAgreementIdAsync(agreementId, ct);
        if (existing is null) return NotFound(new { message = "Installment agreement not found." });

        var result = await service.CancelAgreementAsync(agreementId, actorId, ActorName, ActorRole, command, ct);
        return result.Error == CustomOrderPaymentError.None ? Ok(result.Data) : MapError(result);
    }

    [Authorize(Policy = AuthorizationPolicies.OwnerOnly)]
    [HttpPost("api/installments/{agreementId:int:min(1)}/confirm-delivery")]
    public async Task<IActionResult> ConfirmDelivery(int agreementId, CancellationToken ct)
    {
        if (ActorId is not int actorId) return Forbid();
        var result = await service.ConfirmDeliveryAsync(agreementId, actorId, ct);
        return result.Error == CustomOrderPaymentError.None ? Ok(result.Data) : MapError(result);
    }

    [Authorize(Policy = "sales.create")]
    [HttpPost("api/installments/retail-agreements")]
    public async Task<IActionResult> RegisterRetailAgreement(
        [FromBody] RegisterRetailInstallmentCommand command,
        CancellationToken ct)
    {
        if (ActorId is not int actorId || string.IsNullOrWhiteSpace(ActorName)) return Forbid();
        var result = await service.RegisterRetailAgreementAsync(actorId, ActorName, ActorRole, command, ct);
        if (result.Error != CustomOrderPaymentError.None || result.Data is null)
            return MapError(result);
        return result.Data.WasDuplicate ? Ok(result.Data) : StatusCode(201, result.Data);
    }

    [Authorize(Policy = "quotations.create")]
    [HttpPut("api/installments/policy")]
    public async Task<IActionResult> UpdatePolicy([FromBody] UpdateInstallmentPolicyCommand command, CancellationToken ct)
    {
        if (ActorId is not int actorId)
            return Forbid();

        var result = await service.UpdatePolicyAsync(actorId, ActorRole, command, ct);
        return result.Error == CustomOrderPaymentError.None ? Ok(result.Data) : MapError(result);
    }

    [Authorize(Policy = "quotations.create")]
    [HttpPost("api/quotations/{quotationId:int:min(1)}/installment-agreement")]
    [RequestSizeLimit((MaxFileBytes * 2) + 262144)]
    public async Task<IActionResult> CreateAgreement(
        int quotationId,
        [FromForm] bool isTrustedCustomer,
        [FromForm] string guarantorName,
        [FromForm] string guarantorPhone,
        [FromForm] string guarantorNic,
        [FromForm] string guarantorAddress,
        [FromForm] string? guaranteeNotes,
        [FromForm] string collectionOption,
        [FromForm] int installmentCount,
        [FromForm] string chargeType,
        [FromForm] decimal chargeValue,
        [FromForm] decimal? completionDiscountPercent,
        [FromForm] string dueDatesJson,
        [FromForm] decimal initialPaymentAmount,
        [FromForm] string paymentMethod,
        [FromForm] bool paymentReceivedConfirmed,
        [FromForm] string? referenceNumber,
        [FromForm] string? idempotencyKey,
        IFormFile? guaranteeFile,
        IFormFile? receiptFile,
        CancellationToken ct)
    {
        if (ActorId is not int actorId || string.IsNullOrWhiteSpace(ActorName))
            return Forbid();

        if (!TryParseDueDates(dueDatesJson, out var dueDates))
            return BadRequest(new { error = "INVALID_DUE_DATES", message = "Custom installment due dates must be valid YYYY-MM-DD dates." });

        var (gPath, gName, gMime, gKey, gErr) = await SaveUploadedImageAsync(guaranteeFile, $"guar-qt-{quotationId}", ct);
        if (gErr is not null) return BadRequest(new { error = "INVALID_GUARANTEE_FILE", message = gErr });

        var (pPath, pName, pMime, pKey, pErr) = await SaveUploadedImageAsync(receiptFile, $"inst-init-qt-{quotationId}", ct);
        if (pErr is not null)
        {
            DeleteIfExists(gPath);
            return BadRequest(new { error = "INVALID_PROOF_FILE", message = pErr });
        }

        var command = new CreateCustomOrderInstallmentCommand(
            QuotationId: quotationId,
            IsTrustedCustomer: isTrustedCustomer,
            GuarantorName: guarantorName,
            GuarantorPhone: guarantorPhone,
            GuarantorNic: guarantorNic,
            GuarantorAddress: guarantorAddress,
            GuaranteeNotes: guaranteeNotes,
            GuaranteeFileName: gName,
            GuaranteeContentType: gMime,
            GuaranteeStorageKey: gKey,
            CollectionOption: collectionOption,
            InstallmentCount: installmentCount,
            ChargeType: chargeType,
            ChargeValue: chargeValue,
            CompletionDiscountPercent: completionDiscountPercent,
            DueDates: dueDates,
            InitialPaymentAmount: initialPaymentAmount,
            PaymentMethod: paymentMethod,
            ReferenceNumber: referenceNumber,
            PaymentReceivedConfirmed: paymentReceivedConfirmed,
            IdempotencyKey: idempotencyKey,
            ProofFileName: pName,
            ProofContentType: pMime,
            ProofStorageKey: pKey);

        var result = await service.CreateAgreementAsync(actorId, ActorName, ActorRole, command, ct);
        if (result.Error != CustomOrderPaymentError.None || result.Data is null)
        {
            DeleteIfExists(gPath);
            DeleteIfExists(pPath);
            return MapError(result);
        }

        if (result.Data.WasDuplicate)
        {
            DeleteIfExists(gPath);
            DeleteIfExists(pPath);
        }

        return result.Data.WasDuplicate ? Ok(result.Data) : StatusCode(201, result.Data);
    }

    [Authorize(Policy = "quotations.view")]
    [HttpGet("api/quotations/{quotationId:int:min(1)}/installment-agreement")]
    public async Task<IActionResult> GetAgreementByQuotation(int quotationId, CancellationToken ct) =>
        await service.GetByQuotationIdAsync(quotationId, ct) is { } agreement
            ? Ok(agreement)
            : NotFound(new { message = "No installment agreement found for this custom order." });

    [Authorize(Policy = "quotations.create")]
    [HttpPost("api/custom-orders/installments/{agreementId:int:min(1)}/payments")]
    [RequestSizeLimit(MaxFileBytes + 131072)]
    public async Task<IActionResult> RecordInstallmentPayment(
        int agreementId,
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

        var (pPath, pName, pMime, pKey, pErr) = await SaveUploadedImageAsync(receiptFile, $"inst-pay-{agreementId}", ct);
        if (pErr is not null) return BadRequest(new { error = "INVALID_PROOF_FILE", message = pErr });

        var command = new RecordInstallmentPaymentCommand(
            AgreementId: agreementId,
            AmountPaid: amountPaid,
            PaymentMethod: paymentMethod,
            ReferenceNumber: referenceNumber,
            PaymentReceivedConfirmed: paymentReceivedConfirmed,
            IdempotencyKey: idempotencyKey,
            ProofFileName: pName,
            ProofContentType: pMime,
            ProofStorageKey: pKey);

        var result = await service.RecordPaymentAsync(actorId, ActorName, command, ct);
        if (result.Error != CustomOrderPaymentError.None || result.Data is null)
        {
            DeleteIfExists(pPath);
            return MapError(result);
        }

        if (result.Data.WasDuplicate)
            DeleteIfExists(pPath);

        return result.Data.WasDuplicate ? Ok(result.Data) : StatusCode(201, result.Data);
    }

    [Authorize(Policy = "quotations.view")]
    [HttpGet("api/custom-orders/installments/{agreementId:int:min(1)}/guarantee-doc")]
    public async Task<IActionResult> GetGuaranteeDocument(int agreementId, CancellationToken ct)
    {
        var doc = await service.GetGuaranteeDocumentAsync(agreementId, ct);
        if (doc is null || string.IsNullOrWhiteSpace(doc.StorageKey))
            return NotFound(new { message = "Guarantee document not found." });

        var fullPath = Path.Combine(ResolveProofDirectory(), Path.GetFileName(doc.StorageKey));
        if (!System.IO.File.Exists(fullPath))
            return NotFound(new { message = "Guarantee document file is unavailable on this device." });

        var contentType = string.IsNullOrWhiteSpace(doc.ContentType) ? "application/octet-stream" : doc.ContentType;
        return PhysicalFile(fullPath, contentType, enableRangeProcessing: false);
    }

    private async Task<(string? FullPath, string? FileName, string? ContentType, string? StorageKey, string? Error)>
        SaveUploadedImageAsync(IFormFile? file, string prefix, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return (null, null, null, null, null);

        if (file.Length > MaxFileBytes)
            return (null, null, null, null, "Uploaded image must be 5 MB or smaller.");

        var contentType = file.ContentType?.Trim() ?? string.Empty;
        if (!AllowedMimeToExt.TryGetValue(contentType, out var ext))
            return (null, null, null, null, "Only PNG, JPG, and WEBP images are allowed.");

        var dir = ResolveProofDirectory();
        Directory.CreateDirectory(dir);
        var key = $"{prefix}-{Guid.NewGuid():N}{ext}";
        var fullPath = Path.Combine(dir, key);
        await using (var fs = System.IO.File.Create(fullPath))
            await file.CopyToAsync(fs, ct);

        var safeName = Path.GetFileName(file.FileName);
        if (safeName.Length > 200) safeName = safeName[..200];
        return (fullPath, safeName, contentType, key, null);
    }

    private static bool TryParseDueDates(string? json, out List<DateOnly> dates)
    {
        dates = new List<DateOnly>();
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            var raw = JsonSerializer.Deserialize<List<string>>(json);
            if (raw is null || raw.Count == 0) return false;
            foreach (var item in raw)
            {
                if (!DateOnly.TryParseExact(item?.Trim(), "yyyy-MM-dd", out var parsed))
                    return false;
                dates.Add(parsed);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void DeleteIfExists(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path) && System.IO.File.Exists(path))
            System.IO.File.Delete(path);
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
    private string ActorRole => User.FindFirstValue(ClaimTypes.Role) ?? string.Empty;

    private async Task<bool> CanAccessAgreementAsync(int actorId, string sourceType, string action, CancellationToken ct)
    {
        var perms = await permissionService.EffectiveAsync(actorId, ActorRole, ct);
        var module = string.Equals(sourceType, "RETAIL_ORDER", StringComparison.OrdinalIgnoreCase)
            ? "sales"
            : "quotations";
        return perms.GrantedKeys.Contains($"{module}.{action}");
    }

    private IActionResult MapError<T>(CustomOrderPaymentResult<T> result) => result.Error switch
    {
        CustomOrderPaymentError.NotFound => NotFound(new { error = result.ErrorCode, message = result.Message ?? "Not found." }),
        CustomOrderPaymentError.Conflict => result.ErrorCode is "OWNER_ONLY" or "OWNER_APPROVAL_REQUIRED" or "OWNER_ONLY_FINANCIAL_EDIT"
            ? StatusCode(403, new { error = result.ErrorCode, message = result.Message ?? "Forbidden." })
            : Conflict(new { error = result.ErrorCode, message = result.Message ?? "Conflict." }),
        _ => BadRequest(new { error = result.ErrorCode, message = result.Message ?? "Invalid installment request." })
    };
}
