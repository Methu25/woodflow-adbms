using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WoodFlow.Application.DTOs;
using WoodFlow.Application.Interfaces;
using WoodFlow.Domain;
using Xunit;

namespace WoodFlow.Tests;

// Verifies Showroom POS & Counter Billing RBAC, CSRF, Owner-only discount/void rules, 0-stock rollback, and Till Closing variance/locking.
public sealed class PosCounterTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("invalid")]
    [InlineData("0")]
    public async Task FinancialWritesRejectInvalidActorBeforeCallingService(string? identifier)
    {
        var identity = new System.Security.Claims.ClaimsIdentity("test");
        if (identifier is not null)
            identity.AddClaim(new(System.Security.Claims.ClaimTypes.NameIdentifier, identifier));
        var context = new Microsoft.AspNetCore.Mvc.ControllerContext {
            HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext {
                User = new System.Security.Claims.ClaimsPrincipal(identity)
            }
        };
        var pos = new WoodFlow.Api.Controllers.PosCounterController(null!) { ControllerContext = context };
        var advances = new WoodFlow.Api.Controllers.EmployeeAdvancesController(null!) { ControllerContext = context };
        Assert.IsType<Microsoft.AspNetCore.Mvc.ForbidResult>(await pos.CreateInvoice(null!, default));
        Assert.IsType<Microsoft.AspNetCore.Mvc.ForbidResult>(await pos.UpdateTillCount(null!, default));
        Assert.IsType<Microsoft.AspNetCore.Mvc.ForbidResult>(await pos.CloseTillDay(null!, default));
        Assert.IsType<Microsoft.AspNetCore.Mvc.ForbidResult>(await pos.ReopenTillDay(default));
        Assert.IsType<Microsoft.AspNetCore.Mvc.ForbidResult>(await pos.VoidOrRefundInvoice(1, null!, default));
        Assert.IsType<Microsoft.AspNetCore.Mvc.ForbidResult>(await advances.IssueAdvance(null!, default));
        Assert.IsType<Microsoft.AspNetCore.Mvc.ForbidResult>(await advances.SettleAdvance(null!, default));
    }

    private const string Password = "Pos counter test password 42!";

    private static async Task<string> Csrf(HttpClient client)
    {
        var response = await client.GetAsync("/api/auth/csrf");
        response.EnsureSuccessStatusCode();
        return Uri.UnescapeDataString(response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("XSRF-TOKEN="))
            .Split(';')[0]["XSRF-TOKEN=".Length..]);
    }

    private static async Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string path, object body, bool csrf = true)
    {
        using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
        if (csrf) request.Headers.Add("X-XSRF-TOKEN", await Csrf(client));
        return await client.SendAsync(request);
    }

    private static async Task Login(HttpClient client, string username) =>
        Assert.Equal(HttpStatusCode.OK, (await Send(client, HttpMethod.Post, "/api/auth/login", new { username, password = Password })).StatusCode);

    [Fact]
    public async Task PosEndpointsEnforceAuthenticationCsrfAndSalesPermissions()
    {
        await using var factory = new PosFactory();
        using var anon = factory.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/pos/context")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/pos/invoices")).StatusCode);

        using var assistant = factory.Client();
        await Login(assistant, "assistant");

        // Default assistant only has dashboard.view -> sales.view & sales.create are forbidden
        Assert.Equal(HttpStatusCode.Forbidden, (await assistant.GetAsync("/api/pos/context")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(assistant, HttpMethod.Post, "/api/pos/customers",
            new CreatePosCustomerRequest("Kamal Perera", "077 458 1290", "077 458 1290", "Kottawa"))).StatusCode);

        // Owner grants sales.view + sales.create
        using var owner = factory.Client();
        await Login(owner, "owner");
        Assert.Equal(HttpStatusCode.OK, (await Send(owner, HttpMethod.Put, "/api/permissions/assistant",
            new { expectedVersion = 0L, grantedKeys = new[] { "sales.view", "sales.create" }, confirmed = true })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await assistant.GetAsync("/api/pos/context")).StatusCode);

        // Missing CSRF header must be rejected on state-changing POS endpoint
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(assistant, HttpMethod.Post, "/api/pos/customers",
            new CreatePosCustomerRequest("Kamal Perera", "077 458 1290", "077 458 1290", "Kottawa"), csrf: false)).StatusCode);

        var createdCustomer = await Send(assistant, HttpMethod.Post, "/api/pos/customers",
            new CreatePosCustomerRequest("Kamal Perera", "077 458 1290", "077 458 1290", "No. 45, Pannipitiya Road, Kottawa"));
        Assert.Equal(HttpStatusCode.Created, createdCustomer.StatusCode);
    }

    [Fact]
    public async Task CheckoutEnforcesZeroStockRuleOwnerOnlyDiscountAndStockDeduction()
    {
        await using var factory = new PosFactory();
        using var owner = factory.Client();
        using var assistant = factory.Client();
        await Login(owner, "owner");
        await Login(assistant, "assistant");
        Assert.Equal(HttpStatusCode.OK, (await Send(owner, HttpMethod.Put, "/api/permissions/assistant",
            new { expectedVersion = 0L, grantedKeys = new[] { "sales.view", "sales.create" }, confirmed = true })).StatusCode);

        // 0-stock item (FF-WAR-003, productId = 4) must fail with 409 Conflict
        var outOfStockResp = await Send(assistant, HttpMethod.Post, "/api/pos/invoices", new CreatePosInvoiceRequest(
            CustomerId: 1,
            Items: [new CreatePosInvoiceItemRequest(4, 1)],
            PaymentMode: "CASH",
            PaymentReference: null,
            CashReceived: 150000m,
            DiscountCode: null,
            DiscountPercent: 0m,
            DiscountAmount: 0m));
        Assert.Equal(HttpStatusCode.Conflict, outOfStockResp.StatusCode);

        // Assistant attempting Owner-Only 10% seasonal discount must be rejected with 403 Forbidden
        var assistantDiscountResp = await Send(assistant, HttpMethod.Post, "/api/pos/invoices", new CreatePosInvoiceRequest(
            CustomerId: 1,
            Items: [new CreatePosInvoiceItemRequest(1, 1), new CreatePosInvoiceItemRequest(3, 1)],
            PaymentMode: "CASH",
            PaymentReference: null,
            CashReceived: 100000m,
            DiscountCode: "DISC-10",
            DiscountPercent: 10m,
            DiscountAmount: 0m));
        Assert.Equal(HttpStatusCode.Forbidden, assistantDiscountResp.StatusCode);

        // Owner checkout with 10% seasonal discount (45,000 + 62,500 = 107,500; -10,750 = 96,750; change = 3,250)
        var ownerSaleResp = await Send(owner, HttpMethod.Post, "/api/pos/invoices", new CreatePosInvoiceRequest(
            CustomerId: 1,
            Items: [new CreatePosInvoiceItemRequest(1, 1), new CreatePosInvoiceItemRequest(3, 1)],
            PaymentMode: "CASH",
            PaymentReference: null,
            CashReceived: 100000m,
            DiscountCode: "DISC-10 · 10% Seasonal",
            DiscountPercent: 10m,
            DiscountAmount: 0m));
        Assert.Equal(HttpStatusCode.Created, ownerSaleResp.StatusCode);

        var invoice = (await ownerSaleResp.Content.ReadFromJsonAsync<PosInvoiceDto>())!;
        Assert.Equal(107500m, invoice.SubtotalAmount);
        Assert.Equal(10750m, invoice.DiscountAmount);
        Assert.Equal(96750m, invoice.TotalAmount);
        Assert.Equal(3250m, invoice.ChangeDue);

        // Stock of product 1 (was 2) is now 1
        var context = (await owner.GetFromJsonAsync<PosCounterContextResponseDto>("/api/pos/context"))!;
        Assert.Equal(1, context.Products.Single(p => p.ProductId == 1).CurrentStock);

        // Assistant cannot void invoice (OwnerOnly policy -> 403 Forbidden)
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(assistant, HttpMethod.Post, $"/api/pos/invoices/{invoice.InvoiceId}/void",
            new VoidRefundInvoiceRequest("Customer requested cancellation", "1234"))).StatusCode);

        // Owner voids invoice with Security PIN -> restores stock back to 2
        var voidResp = await Send(owner, HttpMethod.Post, $"/api/pos/invoices/{invoice.InvoiceId}/void",
            new VoidRefundInvoiceRequest("Customer requested cancellation", "1234"));
        Assert.Equal(HttpStatusCode.OK, voidResp.StatusCode);
        var voided = (await voidResp.Content.ReadFromJsonAsync<PosInvoiceDto>())!;
        Assert.Equal("VOIDED", voided.InvoiceStatus);

        var afterVoid = (await owner.GetFromJsonAsync<PosCounterContextResponseDto>("/api/pos/context"))!;
        Assert.Equal(2, afterVoid.Products.Single(p => p.ProductId == 1).CurrentStock);
    }

    [Fact]
    public async Task TillClosingCalculatesExactDenominationVarianceAndLocksDay()
    {
        await using var factory = new PosFactory();
        using var owner = factory.Client();
        await Login(owner, "owner");

        // Record Rs. 148,500 cash sale (e.g. 2x 45,000 + 58,500 or 3x 45,000 -> let's check initial expected = 25,000 + cash sales)
        // With 25,000 opening float and 0 cash sales in memory, 5x 5,000 notes = 25,000 balanced
        var countResp = await Send(owner, HttpMethod.Put, "/api/pos/till/count",
            new TillDenominationRequest(5, 0, 0, 0, 0));
        Assert.Equal(HttpStatusCode.OK, countResp.StatusCode);
        var summary = (await countResp.Content.ReadFromJsonAsync<PosTillSummaryDto>())!;
        Assert.Equal(25000m, summary.CountedCashAmount);
        Assert.Equal(0m, summary.VarianceAmount);
        Assert.Equal("BALANCED", summary.VarianceStatus);

        var closeResp = await Send(owner, HttpMethod.Post, "/api/pos/till/close",
            new CloseTillDayRequest(5, 0, 0, 0, 0, "Wimalasiri (Owner)"));
        Assert.Equal(HttpStatusCode.OK, closeResp.StatusCode);
        var closed = (await closeResp.Content.ReadFromJsonAsync<PosTillSummaryDto>())!;
        Assert.Equal("CLOSED", closed.SessionStatus);

        // Once Till is CLOSED, new POS sales are blocked with 409 Conflict
        var postLockSale = await Send(owner, HttpMethod.Post, "/api/pos/invoices", new CreatePosInvoiceRequest(
            CustomerId: 1,
            Items: [new CreatePosInvoiceItemRequest(1, 1)],
            PaymentMode: "CASH",
            PaymentReference: null,
            CashReceived: 50000m,
            DiscountCode: null,
            DiscountPercent: 0m,
            DiscountAmount: 0m));
        Assert.Equal(HttpStatusCode.Conflict, postLockSale.StatusCode);

        // Assistant cannot reopen closed till (OwnerOnly -> 403 Forbidden)
        using var assistant = factory.Client();
        await Login(assistant, "assistant");
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(assistant, HttpMethod.Post, "/api/pos/till/reopen", new { })).StatusCode);

        // Owner can reopen till to resume sales
        var reopenResp = await Send(owner, HttpMethod.Post, "/api/pos/till/reopen", new { });
        Assert.Equal(HttpStatusCode.OK, reopenResp.StatusCode);
        var reopened = (await reopenResp.Content.ReadFromJsonAsync<PosTillSummaryDto>())!;
        Assert.Equal("OPEN", reopened.SessionStatus);
    }

    [Fact]
    public async Task PartialLineItemRefundKeepsRemainingRevenueAndAllowsFollowUpRefund()
    {
        await using var factory = new PosFactory();
        using var owner = factory.Client();
        await Login(owner, "owner");

        // Create 2-item CASH invoice: 45,000 + 62,500 = 107,500
        var saleResp = await Send(owner, HttpMethod.Post, "/api/pos/invoices", new CreatePosInvoiceRequest(
            CustomerId: 1,
            Items: [new CreatePosInvoiceItemRequest(1, 1), new CreatePosInvoiceItemRequest(3, 1)],
            PaymentMode: "CASH",
            PaymentReference: null,
            CashReceived: 110000m,
            DiscountCode: null,
            DiscountPercent: 0m,
            DiscountAmount: 0m));
        Assert.Equal(HttpStatusCode.Created, saleResp.StatusCode);
        var created = (await saleResp.Content.ReadFromJsonAsync<PosInvoiceDto>())!;
        var line1 = created.Items.Single(i => i.ProductId == 1);
        var line2 = created.Items.Single(i => i.ProductId == 3);

        // Partial refund of line1 (45,000) -> status REFUNDED, net cash sales = 62,500
        var partialResp = await Send(owner, HttpMethod.Post, $"/api/pos/invoices/{created.InvoiceId}/void",
            new VoidRefundInvoiceRequest("Damaged armrest on lounge", "1234", [line1.ItemId]));
        Assert.Equal(HttpStatusCode.OK, partialResp.StatusCode);
        var afterFirst = (await partialResp.Content.ReadFromJsonAsync<PosInvoiceDto>())!;
        Assert.Equal("REFUNDED", afterFirst.InvoiceStatus);
        Assert.True(afterFirst.Items.Single(i => i.ItemId == line1.ItemId).IsRefunded);
        Assert.False(afterFirst.Items.Single(i => i.ItemId == line2.ItemId).IsRefunded);

        var tillMid = (await owner.GetFromJsonAsync<PosTillSummaryDto>("/api/pos/till/current"))!;
        Assert.Equal(62500m, tillMid.CashSalesAmount);

        // Follow-up refund of remaining line2 (62,500) succeeds and brings net cash sales to 0
        var secondResp = await Send(owner, HttpMethod.Post, $"/api/pos/invoices/{created.InvoiceId}/void",
            new VoidRefundInvoiceRequest("Customer returned dining table too", "1234", [line2.ItemId]));
        Assert.Equal(HttpStatusCode.OK, secondResp.StatusCode);
        var afterSecond = (await secondResp.Content.ReadFromJsonAsync<PosInvoiceDto>())!;
        Assert.All(afterSecond.Items, item => Assert.True(item.IsRefunded));

        var tillEnd = (await owner.GetFromJsonAsync<PosTillSummaryDto>("/api/pos/till/current"))!;
        Assert.Equal(0m, tillEnd.CashSalesAmount);
    }

    [Theory]
    [InlineData("POS_INVOICE_VOIDED", "VOIDED", 282150)]
    [InlineData("POS_INVOICE_REFUNDED", "REFUNDED", 130500)]
    public void PosVoidAndRefundAuditSnapshotsExposeOnlyApprovedFieldsWithoutReason(
        string action,
        string status,
        decimal refundAmount)
    {
        var oldJson = System.Text.Json.JsonSerializer.Serialize(new { status = "PAID", totalAmount = 282150m });
        var newJson = System.Text.Json.JsonSerializer.Serialize(new { status, refundAmount, restoredUnits = 1 });
        var historicalWithReason = System.Text.Json.JsonSerializer.Serialize(new { status, refundAmount, reason = "Customer private note", restoredUnits = 1 });

        var oldApproved = WoodFlow.Infrastructure.Repositories.AuditLogsRepository.ApprovedValues("showroom_invoices", oldJson, action)!;
        Assert.Equal("PAID", oldApproved["status"]);
        Assert.Equal("282150", oldApproved["totalAmount"]);
        Assert.False(oldApproved.ContainsKey("reason"));

        var newApproved = WoodFlow.Infrastructure.Repositories.AuditLogsRepository.ApprovedValues("showroom_invoices", newJson, action)!;
        Assert.Equal(status, newApproved["status"]);
        Assert.Equal(refundAmount.ToString("0"), newApproved["refundAmount"]);
        Assert.Equal("1", newApproved["restoredUnits"]);
        Assert.False(newApproved.ContainsKey("reason"));

        var legacyApproved = WoodFlow.Infrastructure.Repositories.AuditLogsRepository.ApprovedValues("showroom_invoices", historicalWithReason, action)!;
        Assert.Equal(3, legacyApproved.Count);
        Assert.False(legacyApproved.ContainsKey("reason"));
    }

    [Fact]
    public async Task PosPdfReceiptAndZReportEndpointsEnforcePermissionsAndReturnValidPdf()
    {
        await using var factory = new PosFactory();
        using var anon = factory.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/pos/invoices/1/receipt.pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/pos/till/z-report.pdf")).StatusCode);

        using var assistant = factory.Client();
        await Login(assistant, "assistant");
        Assert.Equal(HttpStatusCode.Forbidden, (await assistant.GetAsync("/api/pos/till/z-report.pdf")).StatusCode);

        using var owner = factory.Client();
        await Login(owner, "owner");

        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync("/api/pos/invoices/99999/receipt.pdf")).StatusCode);

        var saleResp = await Send(owner, HttpMethod.Post, "/api/pos/invoices", new CreatePosInvoiceRequest(
            CustomerId: 1,
            Items: [new CreatePosInvoiceItemRequest(1, 1)],
            PaymentMode: "CASH",
            PaymentReference: null,
            CashReceived: 50000m,
            DiscountCode: null,
            DiscountPercent: 0m,
            DiscountAmount: 0m));
        Assert.Equal(HttpStatusCode.Created, saleResp.StatusCode);
        var created = (await saleResp.Content.ReadFromJsonAsync<PosInvoiceDto>())!;

        var receiptPdfResp = await owner.GetAsync($"/api/pos/invoices/{created.InvoiceId}/receipt.pdf");
        Assert.Equal(HttpStatusCode.OK, receiptPdfResp.StatusCode);
        Assert.Equal("application/pdf", receiptPdfResp.Content.Headers.ContentType?.MediaType);
        var receiptText = System.Text.Encoding.ASCII.GetString(await receiptPdfResp.Content.ReadAsByteArrayAsync());
        Assert.StartsWith("%PDF-1.4", receiptText);
        Assert.Contains("%%EOF", receiptText);
        Assert.Contains(created.InvoiceNumber, receiptText);

        var zReportResp = await owner.GetAsync("/api/pos/till/z-report.pdf");
        Assert.Equal(HttpStatusCode.OK, zReportResp.StatusCode);
        Assert.Equal("application/pdf", zReportResp.Content.Headers.ContentType?.MediaType);
        var zReportText = System.Text.Encoding.ASCII.GetString(await zReportResp.Content.ReadAsByteArrayAsync());
        Assert.StartsWith("%PDF-1.4", zReportText);
        Assert.Contains("%%EOF", zReportText);
    }

    [Fact]
    public async Task PosContextReturnsActiveCustomOrdersAndSupportsRetailAdvanceCheckout()
    {
        await using var factory = new PosFactory();
        using var owner = factory.Client();
        await Login(owner, "owner");

        var context = (await owner.GetFromJsonAsync<PosCounterContextResponseDto>("/api/pos/context"))!;
        var activeOrder = Assert.Single(context.ActiveOrders);
        Assert.Equal("ORD-20261229-0001", activeOrder.OrderNumber);
        Assert.Equal("CONFIRMED", activeOrder.Status);
        Assert.Equal("Custom 6-Seater Teak Dining Table (Teak, Qty 1)", activeOrder.ItemSummary);

        // Retail advance (1/3 deposit) on showroom item (45,000 / 3 = 15,000) still deducts stock
        var advanceResp = await Send(owner, HttpMethod.Post, "/api/pos/invoices", new CreatePosInvoiceRequest(
            CustomerId: 1,
            Items: [new CreatePosInvoiceItemRequest(1, 1)],
            PaymentMode: "CASH",
            PaymentReference: null,
            CashReceived: 20000m,
            DiscountCode: null,
            DiscountPercent: 0m,
            DiscountAmount: 0m,
            IsCustomOrderDeposit: true));
        Assert.Equal(HttpStatusCode.Created, advanceResp.StatusCode);

        var invoice = (await advanceResp.Content.ReadFromJsonAsync<PosInvoiceDto>())!;
        Assert.True(invoice.IsCustomOrderDeposit);
        Assert.Equal(45000m, invoice.SubtotalAmount);
        Assert.Equal(15000m, invoice.TotalAmount);
        Assert.Equal(5000m, invoice.ChangeDue);

        var afterAdvance = (await owner.GetFromJsonAsync<PosCounterContextResponseDto>("/api/pos/context"))!;
        Assert.Equal(1, afterAdvance.Products.Single(p => p.ProductId == 1).CurrentStock);
    }

    [Fact]
    public async Task RetailFullPaymentIsIdempotentAndRetailInstallmentEnforcesPolicyOwnerApprovalAndNoWorkshopJob()
    {
        await using var factory = new PosFactory();
        using var owner = factory.Client();
        using var assistant = factory.Client();
        await Login(owner, "owner");
        await Login(assistant, "assistant");
        Assert.Equal(HttpStatusCode.OK, (await Send(owner, HttpMethod.Put, "/api/permissions/assistant",
            new { expectedVersion = 0L, grantedKeys = new[] { "sales.view", "sales.create" }, confirmed = true })).StatusCode);

        // Retail full payment idempotency: retrying same idempotencyKey returns existing invoice without double stock deduction
        var fullReq = new CreatePosInvoiceRequest(
            CustomerId: 1,
            Items: [new CreatePosInvoiceItemRequest(1, 1)],
            PaymentMode: "CASH",
            PaymentReference: null,
            CashReceived: 50000m,
            DiscountCode: null,
            DiscountPercent: 0m,
            DiscountAmount: 0m,
            IsCustomOrderDeposit: false,
            IdempotencyKey: "pos-full-idem-1");
        var firstFull = await Send(owner, HttpMethod.Post, "/api/pos/invoices", fullReq);
        var secondFull = await Send(owner, HttpMethod.Post, "/api/pos/invoices", fullReq);
        Assert.Equal(HttpStatusCode.Created, firstFull.StatusCode);
        Assert.Equal(HttpStatusCode.Created, secondFull.StatusCode);
        var inv1 = (await firstFull.Content.ReadFromJsonAsync<PosInvoiceDto>())!;
        var inv2 = (await secondFull.Content.ReadFromJsonAsync<PosInvoiceDto>())!;
        Assert.Equal(inv1.InvoiceId, inv2.InvoiceId);
        var afterIdem = (await owner.GetFromJsonAsync<PosCounterContextResponseDto>("/api/pos/context"))!;
        Assert.Equal(1, afterIdem.Products.Single(p => p.ProductId == 1).CurrentStock);

        // Build valid 3-part installment checkout request for product 3 (Rs. 62,500 + 5% = 65,625; min 50% = 32,812.50)
        var d1 = DateOnly.FromDateTime(DateTime.UtcNow.AddMonths(1));
        var d2 = DateOnly.FromDateTime(DateTime.UtcNow.AddMonths(2));
        var d3 = DateOnly.FromDateTime(DateTime.UtcNow.AddMonths(3));

        CreatePosInstallmentCheckoutRequest MakeInst(
            decimal initial = 33000m,
            bool trusted = true,
            string collection = "KEEP_IN_SHOP",
            int count = 3,
            IReadOnlyList<DateOnly>? dates = null,
            string? idem = "pos-inst-idem-1") => new(
            CustomerId: 1,
            Items: [new CreatePosInvoiceItemRequest(3, 1)],
            DiscountCode: null,
            DiscountPercent: 0m,
            DiscountAmount: 0m,
            IsTrustedCustomer: trusted,
            GuarantorName: "Saman Perera",
            GuarantorPhone: "0771112222",
            GuarantorNic: "901234567V",
            GuarantorAddress: "Kottawa",
            GuaranteeNotes: "Verified",
            CollectionOption: collection,
            InstallmentCount: count,
            ChargeType: "PERCENT",
            ChargeValue: 5m,
            CompletionDiscountPercent: 3m,
            DueDates: dates ?? [d1, d2, d3],
            InitialPaymentAmount: initial,
            InitialPaymentMethod: "CASH",
            PaymentReference: null,
            CashReceived: 35000m,
            IdempotencyKey: idem);

        // Assistant cannot approve retail installment agreement
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(assistant, HttpMethod.Post, "/api/pos/invoices/installment", MakeInst())).StatusCode);
        // Untrusted rejected
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(owner, HttpMethod.Post, "/api/pos/invoices/installment", MakeInst(trusted: false))).StatusCode);
        // Below 50% minimum rejected
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(owner, HttpMethod.Post, "/api/pos/invoices/installment", MakeInst(initial: 10000m))).StatusCode);
        // 100% initial payment rejected (use Full Payment instead)
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(owner, HttpMethod.Post, "/api/pos/invoices/installment", MakeInst(initial: 65625m))).StatusCode);
        // Duplicate due dates rejected
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(owner, HttpMethod.Post, "/api/pos/invoices/installment", MakeInst(dates: [d1, d1, d3]))).StatusCode);

        // Stock must remain untouched (4 units) after all failed attempts
        var preSuccess = (await owner.GetFromJsonAsync<PosCounterContextResponseDto>("/api/pos/context"))!;
        Assert.Equal(4, preSuccess.Products.Single(p => p.ProductId == 3).CurrentStock);

        // Valid KEEP_IN_SHOP 3-part installment succeeds with 3% completion discount eligible & no workshop job
        var okResp = await Send(owner, HttpMethod.Post, "/api/pos/invoices/installment", MakeInst());
        Assert.Equal(HttpStatusCode.Created, okResp.StatusCode);
        var okData = (await okResp.Content.ReadFromJsonAsync<PosInstallmentCheckoutResponseDto>())!;
        Assert.Equal("RETAIL_ORDER", okData.Agreement.SourceType);
        Assert.Equal(65625m, okData.Agreement.FinalInstallmentTotal);
        Assert.Equal(32625m, okData.Agreement.RemainingBalance);
        Assert.Equal(3m, okData.Agreement.CompletionDiscountPercent);
        Assert.Null(okData.InitialReceipt.LinkedJobTicketNo);
        Assert.Equal(2000m, okData.ChangeDue);
        Assert.Equal(3, okData.Agreement.Schedule.Count);

        // Retrying same idempotencyKey returns existing agreement with 200 OK and does not double-deduct stock
        var dupResp = await Send(owner, HttpMethod.Post, "/api/pos/invoices/installment", MakeInst());
        Assert.Equal(HttpStatusCode.OK, dupResp.StatusCode);
        var dupData = (await dupResp.Content.ReadFromJsonAsync<PosInstallmentCheckoutResponseDto>())!;
        Assert.True(dupData.WasDuplicate);
        Assert.Equal(okData.Agreement.AgreementNumber, dupData.Agreement.AgreementNumber);
        var postDup = (await owner.GetFromJsonAsync<PosCounterContextResponseDto>("/api/pos/context"))!;
        Assert.Equal(3, postDup.Products.Single(p => p.ProductId == 3).CurrentStock);

        // EARLY_COLLECTION 6-part plan sets completion discount = 0%
        var d4 = DateOnly.FromDateTime(DateTime.UtcNow.AddMonths(4));
        var d5 = DateOnly.FromDateTime(DateTime.UtcNow.AddMonths(5));
        var d6 = DateOnly.FromDateTime(DateTime.UtcNow.AddMonths(6));
        var earlyResp = await Send(owner, HttpMethod.Post, "/api/pos/invoices/installment",
            MakeInst(collection: "EARLY_COLLECTION", count: 6, dates: [d1, d2, d3, d4, d5, d6], idem: "pos-inst-early-1"));
        Assert.Equal(HttpStatusCode.Created, earlyResp.StatusCode);
        var earlyData = (await earlyResp.Content.ReadFromJsonAsync<PosInstallmentCheckoutResponseDto>())!;
        Assert.Equal(0m, earlyData.Agreement.CompletionDiscountPercent);
        Assert.Equal(6, earlyData.Agreement.Schedule.Count);
    }

    [Fact]
    public async Task TillClosingSupportsSmallNotesAndCoinsForNonMultipleOfFiftyCashTotals()
    {
        await using var factory = new PosFactory();
        using var owner = factory.Client();
        await Login(owner, "owner");

        // Product 3: Rs. 62,500 + 5% = Rs. 65,625 -> exact 50% initial cash payment = Rs. 32,812.50
        // Opening float (25,000.00) + 32,812.50 = Expected Cash Rs. 57,812.50 (not divisible by 50)
        var d1 = DateOnly.FromDateTime(DateTime.UtcNow.AddMonths(1));
        var d2 = DateOnly.FromDateTime(DateTime.UtcNow.AddMonths(2));
        var d3 = DateOnly.FromDateTime(DateTime.UtcNow.AddMonths(3));

        var instResp = await Send(owner, HttpMethod.Post, "/api/pos/invoices/installment",
            new CreatePosInstallmentCheckoutRequest(
                CustomerId: 1,
                Items: [new CreatePosInvoiceItemRequest(3, 1)],
                DiscountCode: null,
                DiscountPercent: 0m,
                DiscountAmount: 0m,
                IsTrustedCustomer: true,
                GuarantorName: "Saman Perera",
                GuarantorPhone: "0771112222",
                GuarantorNic: "901234567V",
                GuarantorAddress: "Kottawa",
                GuaranteeNotes: "Verified",
                CollectionOption: "KEEP_IN_SHOP",
                InstallmentCount: 3,
                ChargeType: "PERCENT",
                ChargeValue: 5m,
                CompletionDiscountPercent: 3m,
                DueDates: [d1, d2, d3],
                InitialPaymentAmount: 32812.50m,
                InitialPaymentMethod: "CASH",
                PaymentReference: null,
                CashReceived: 33000m,
                IdempotencyKey: "pos-inst-coin-test-1"));
        Assert.Equal(HttpStatusCode.Created, instResp.StatusCode);

        // Negative CoinsAmount must be rejected with 400 Bad Request
        var badResp = await Send(owner, HttpMethod.Put, "/api/pos/till/count",
            new TillDenominationRequest(11, 2, 1, 3, 0, CoinsAmount: -5m));
        Assert.Equal(HttpStatusCode.BadRequest, badResp.StatusCode);

        // 11*5000 (55,000) + 2*1000 (2,000) + 1*500 (500) + 3*100 (300) + 0*50 + 12.50 = 57,812.50 -> exact Rs. 0.00 variance
        var countResp = await Send(owner, HttpMethod.Put, "/api/pos/till/count",
            new TillDenominationRequest(11, 2, 1, 3, 0, CoinsAmount: 12.50m));
        Assert.Equal(HttpStatusCode.OK, countResp.StatusCode);
        var counted = (await countResp.Content.ReadFromJsonAsync<PosTillSummaryDto>())!;
        Assert.Equal(12.50m, counted.CoinsAmount);
        Assert.Equal(57812.50m, counted.CountedCashAmount);
        Assert.Equal(57812.50m, counted.ExpectedCashAmount);
        Assert.Equal(0m, counted.VarianceAmount);
        Assert.Equal("BALANCED", counted.VarianceStatus);

        var closeResp = await Send(owner, HttpMethod.Post, "/api/pos/till/close",
            new CloseTillDayRequest(11, 2, 1, 3, 0, "Wimalasiri (Owner)", CoinsAmount: 12.50m));
        Assert.Equal(HttpStatusCode.OK, closeResp.StatusCode);
        var closed = (await closeResp.Content.ReadFromJsonAsync<PosTillSummaryDto>())!;
        Assert.Equal("CLOSED", closed.SessionStatus);
        Assert.Equal(12.50m, closed.CoinsAmount);
        Assert.Equal(0m, closed.VarianceAmount);
        Assert.Equal("BALANCED", closed.VarianceStatus);
    }

    [Fact]
    public async Task RetailAdvanceEnforcesRegisteredCustomerMinimumThirdAndHoldsDeliveryUntilSettled()
    {
        await using var factory = new PosFactory();
        using var owner = factory.Client();
        await Login(owner, "owner");

        // Product 3: Rs. 62,500 -> min 1/3 advance = Rs. 20,833.33
        // Walk-in customer rejected for advance < 100%
        var walkInResp = await Send(owner, HttpMethod.Post, "/api/pos/invoices", new CreatePosInvoiceRequest(
            CustomerId: null,
            Items: [new CreatePosInvoiceItemRequest(3, 1)],
            PaymentMode: "CASH",
            PaymentReference: null,
            CashReceived: 25000m,
            DiscountCode: null,
            DiscountPercent: 0m,
            DiscountAmount: 0m,
            IsCustomOrderDeposit: true,
            AdvanceAmount: 25000m));
        Assert.Equal(HttpStatusCode.BadRequest, walkInResp.StatusCode);

        // Below 1/3 rejected
        var lowAdvResp = await Send(owner, HttpMethod.Post, "/api/pos/invoices", new CreatePosInvoiceRequest(
            CustomerId: 1,
            Items: [new CreatePosInvoiceItemRequest(3, 1)],
            PaymentMode: "CASH",
            PaymentReference: null,
            CashReceived: 15000m,
            DiscountCode: null,
            DiscountPercent: 0m,
            DiscountAmount: 0m,
            IsCustomOrderDeposit: true,
            AdvanceAmount: 15000m));
        Assert.Equal(HttpStatusCode.BadRequest, lowAdvResp.StatusCode);

        // Above net total rejected
        var highAdvResp = await Send(owner, HttpMethod.Post, "/api/pos/invoices", new CreatePosInvoiceRequest(
            CustomerId: 1,
            Items: [new CreatePosInvoiceItemRequest(3, 1)],
            PaymentMode: "CASH",
            PaymentReference: null,
            CashReceived: 70000m,
            DiscountCode: null,
            DiscountPercent: 0m,
            DiscountAmount: 0m,
            AdvanceAmount: 70000m));
        Assert.Equal(HttpStatusCode.BadRequest, highAdvResp.StatusCode);

        // Custom advance (25,000 >= 20,833.33) succeeds, deducts stock, sets DeliveryConfirmed = false
        var okAdvResp = await Send(owner, HttpMethod.Post, "/api/pos/invoices", new CreatePosInvoiceRequest(
            CustomerId: 1,
            Items: [new CreatePosInvoiceItemRequest(3, 1)],
            PaymentMode: "CASH",
            PaymentReference: null,
            CashReceived: 30000m,
            DiscountCode: null,
            DiscountPercent: 0m,
            DiscountAmount: 0m,
            IsCustomOrderDeposit: true,
            AdvanceAmount: 25000m));
        Assert.Equal(HttpStatusCode.Created, okAdvResp.StatusCode);
        var inv = (await okAdvResp.Content.ReadFromJsonAsync<PosInvoiceDto>())!;
        Assert.True(inv.IsCustomOrderDeposit);
        Assert.False(inv.DeliveryConfirmed);
        Assert.Equal(62500m, inv.NetBillAmount);
        Assert.Equal(25000m, inv.TotalAmount);
        Assert.Equal(37500m, inv.RemainingBalance);
        Assert.Equal(5000m, inv.ChangeDue);

        var ctx = (await owner.GetFromJsonAsync<PosCounterContextResponseDto>("/api/pos/context"))!;
        Assert.Equal(3, ctx.Products.Single(p => p.ProductId == 3).CurrentStock);
    }

    [Fact]
    public async Task ProfitProtectedDiscountHidesCostEnforcesSafeCapSupportsRemoteApprovalAndBlocksTampering()
    {
        await using var factory = new PosFactory();
        using var owner = factory.Client();
        using var assistant = factory.Client();
        await Login(owner, "owner");
        await Login(assistant, "assistant");

        // Regular cashier: sales.view + sales.create ONLY
        Assert.Equal(HttpStatusCode.OK, (await Send(owner, HttpMethod.Put, "/api/permissions/assistant",
            new { expectedVersion = 0L, grantedKeys = new[] { "sales.view", "sales.create" }, confirmed = true })).StatusCode);

        // Cost price MUST be hidden (null) for regular cashier
        var cashierCtx = (await assistant.GetFromJsonAsync<PosCounterContextResponseDto>("/api/pos/context"))!;
        Assert.All(cashierCtx.Products, p => Assert.Null(p.CostPrice));
        Assert.False(cashierCtx.DiscountPolicy!.CanViewCost);
        Assert.Equal(8m, cashierCtx.DiscountPolicy.SafeAssistantMaxDiscountPercent);

        // Regular cashier CAN apply 5% (within safe 8% cap) directly
        var safeSale = await Send(assistant, HttpMethod.Post, "/api/pos/invoices", new CreatePosInvoiceRequest(
            CustomerId: 1,
            Items: [new CreatePosInvoiceItemRequest(3, 1)],
            PaymentMode: "CASH",
            PaymentReference: null,
            CashReceived: 62500m,
            DiscountCode: null,
            DiscountPercent: 5m,
            DiscountAmount: 0m));
        Assert.Equal(HttpStatusCode.Created, safeSale.StatusCode);

        // Regular cashier CANNOT self-apply 12% (> 8% safe cap)
        var highSelfDisc = await Send(assistant, HttpMethod.Post, "/api/pos/invoices", new CreatePosInvoiceRequest(
            CustomerId: 1,
            Items: [new CreatePosInvoiceItemRequest(3, 1)],
            PaymentMode: "CASH",
            PaymentReference: null,
            CashReceived: 62500m,
            DiscountCode: null,
            DiscountPercent: 12m,
            DiscountAmount: 0m));
        Assert.Equal(HttpStatusCode.Forbidden, highSelfDisc.StatusCode);

        // Regular cashier saves a PENDING_APPROVAL discount request draft (no stock deducted!)
        var draftResp = await Send(assistant, HttpMethod.Post, "/api/pos/drafts", new SavePosDraftBillRequest(
            CustomerId: 1,
            Items: [new CreatePosInvoiceItemRequest(3, 1)],
            PlanType: "FULL",
            FullPaymentMode: "FULL",
            CustomAdvanceAmount: null,
            DiscountType: "PERCENT",
            DiscountValue: 12m,
            PaymentMode: "CASH",
            Notes: "Loyal repeat customer",
            SubmitForApproval: true,
            ApprovalType: "DISCOUNT"));
        Assert.Equal(HttpStatusCode.Created, draftResp.StatusCode);
        var draft = (await draftResp.Content.ReadFromJsonAsync<PosDraftBillDto>())!;
        Assert.Equal("PENDING_APPROVAL", draft.DraftStatus);
        Assert.Null(draft.TotalCostAmount);

        // Regular cashier is locked out from editing pending draft or approving discount
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(assistant, HttpMethod.Put, $"/api/pos/drafts/{draft.DraftId}",
            new SavePosDraftBillRequest(1, [new CreatePosInvoiceItemRequest(3, 1)], DiscountValue: 15m))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(assistant, HttpMethod.Post, $"/api/pos/drafts/{draft.DraftId}/approve-discount",
            new ApprovePosDraftDiscountRequest("PERCENT", 12m))).StatusCode);

        // Promote assistant to Senior Manager (grant sales.edit)
        Assert.Equal(HttpStatusCode.OK, (await Send(owner, HttpMethod.Put, "/api/permissions/assistant",
            new { expectedVersion = 1L, grantedKeys = new[] { "sales.view", "sales.create", "sales.edit" }, confirmed = true })).StatusCode);

        // Senior Assistant CAN now see cost_price
        var mgrCtx = (await assistant.GetFromJsonAsync<PosCounterContextResponseDto>("/api/pos/context"))!;
        Assert.Equal(50000m, mgrCtx.Products.Single(p => p.ProductId == 3).CostPrice);
        Assert.True(mgrCtx.DiscountPolicy!.CanViewCost);

        // Senior Assistant is BLOCKED from approving a 30% below-cost loss (62,500 * 0.7 = 43,750 < 50,000 cost)
        var lossApproval = await Send(assistant, HttpMethod.Post, $"/api/pos/drafts/{draft.DraftId}/approve-discount",
            new ApprovePosDraftDiscountRequest("PERCENT", 30m, "Too low"));
        Assert.Equal(HttpStatusCode.Forbidden, lossApproval.StatusCode);

        // Senior Assistant approves profitable 12% discount (62,500 * 0.88 = 55,000 >= 50,000 cost)
        var okApproval = await Send(assistant, HttpMethod.Post, $"/api/pos/drafts/{draft.DraftId}/approve-discount",
            new ApprovePosDraftDiscountRequest("PERCENT", 12m, "Approved - still Rs. 5,000 profit"));
        Assert.Equal(HttpStatusCode.OK, okApproval.StatusCode);
        var approvedDraft = (await okApproval.Content.ReadFromJsonAsync<PosDraftBillDto>())!;
        Assert.Equal("APPROVED", approvedDraft.DraftStatus);
        Assert.Equal(5000m, approvedDraft.EstimatedProfitAmount);

        // Demote back to regular cashier (sales.view + sales.create ONLY) and finish checkout seamlessly
        Assert.Equal(HttpStatusCode.OK, (await Send(owner, HttpMethod.Put, "/api/permissions/assistant",
            new { expectedVersion = 2L, grantedKeys = new[] { "sales.view", "sales.create" }, confirmed = true })).StatusCode);

        // Tampering with discount on approved draft (trying 20% instead of approved 12%) is BLOCKED
        var tampered = await Send(assistant, HttpMethod.Post, "/api/pos/invoices", new CreatePosInvoiceRequest(
            CustomerId: 1,
            Items: [new CreatePosInvoiceItemRequest(3, 1)],
            PaymentMode: "CASH",
            PaymentReference: null,
            CashReceived: 62500m,
            DiscountCode: null,
            DiscountPercent: 20m,
            DiscountAmount: 0m,
            DraftId: draft.DraftId));
        Assert.Equal(HttpStatusCode.Forbidden, tampered.StatusCode);

        // Exact approved draft checkout SUCCEEDS with 12% discount and marks draft CONVERTED
        var okCheckout = await Send(assistant, HttpMethod.Post, "/api/pos/invoices", new CreatePosInvoiceRequest(
            CustomerId: 1,
            Items: [new CreatePosInvoiceItemRequest(3, 1)],
            PaymentMode: "CASH",
            PaymentReference: null,
            CashReceived: 60000m,
            DiscountCode: null,
            DiscountPercent: 12m,
            DiscountAmount: 0m,
            DraftId: draft.DraftId));
        Assert.Equal(HttpStatusCode.Created, okCheckout.StatusCode);
        var inv = (await okCheckout.Content.ReadFromJsonAsync<PosInvoiceDto>())!;
        Assert.Equal(55000m, inv.TotalAmount);
        var remainingDrafts = (await assistant.GetFromJsonAsync<IReadOnlyList<PosDraftBillDto>>("/api/pos/drafts"))!;
        Assert.Empty(remainingDrafts);
    }

    [Fact]
    public async Task BankTransferRequiresProofAndVoidBlocksActiveInstallmentInvoices()
    {
        await using var factory = new PosFactory();
        using var owner = factory.Client();
        await Login(owner, "owner");

        // Bank transfer without uploaded proof key rejected
        var noProof = await Send(owner, HttpMethod.Post, "/api/pos/invoices", new CreatePosInvoiceRequest(
            CustomerId: 1,
            Items: [new CreatePosInvoiceItemRequest(1, 1)],
            PaymentMode: "BANK_TRANSFER",
            PaymentReference: "BOC-123456",
            CashReceived: 45000m,
            DiscountCode: null,
            DiscountPercent: 0m,
            DiscountAmount: 0m));
        Assert.Equal(HttpStatusCode.BadRequest, noProof.StatusCode);

        // Bank transfer with valid proof key succeeds
        var validKey = $"pos-proof-{Guid.NewGuid():N}.png";
        var withProof = await Send(owner, HttpMethod.Post, "/api/pos/invoices", new CreatePosInvoiceRequest(
            CustomerId: 1,
            Items: [new CreatePosInvoiceItemRequest(1, 1)],
            PaymentMode: "BANK_TRANSFER",
            PaymentReference: "BOC-123456",
            CashReceived: 45000m,
            DiscountCode: null,
            DiscountPercent: 0m,
            DiscountAmount: 0m,
            ProofFileName: "slip.png",
            ProofContentType: "image/png",
            ProofStorageKey: validKey));
        Assert.Equal(HttpStatusCode.Created, withProof.StatusCode);
        var proofInv = (await withProof.Content.ReadFromJsonAsync<PosInvoiceDto>())!;
        Assert.True(proofInv.HasProofImage);
        Assert.Equal($"/api/pos/invoices/{proofInv.InvoiceId}/proof", proofInv.ProofUrl);

        // Active installment-linked invoice cannot be voided directly on /pos/invoices
        var d1 = DateOnly.FromDateTime(DateTime.UtcNow.AddMonths(1));
        var d2 = DateOnly.FromDateTime(DateTime.UtcNow.AddMonths(2));
        var d3 = DateOnly.FromDateTime(DateTime.UtcNow.AddMonths(3));
        var instResp = await Send(owner, HttpMethod.Post, "/api/pos/invoices/installment",
            new CreatePosInstallmentCheckoutRequest(
                CustomerId: 1,
                Items: [new CreatePosInvoiceItemRequest(3, 1)],
                DiscountCode: null,
                DiscountPercent: 0m,
                DiscountAmount: 0m,
                IsTrustedCustomer: true,
                GuarantorName: "Saman Perera",
                GuarantorPhone: "0771112222",
                GuarantorNic: "901234567V",
                GuarantorAddress: "Kottawa",
                GuaranteeNotes: null,
                CollectionOption: "KEEP_IN_SHOP",
                InstallmentCount: 3,
                ChargeType: "FIXED",
                ChargeValue: 2500m,
                CompletionDiscountPercent: 3m,
                DueDates: [d1, d2, d3],
                InitialPaymentAmount: 35000m,
                InitialPaymentMethod: "CASH",
                PaymentReference: null,
                CashReceived: 35000m,
                IdempotencyKey: "pos-void-guard-inst-1"));
        Assert.Equal(HttpStatusCode.Created, instResp.StatusCode);
        var instData = (await instResp.Content.ReadFromJsonAsync<PosInstallmentCheckoutResponseDto>())!;
        Assert.False(instData.Invoice.DeliveryConfirmed);

        var voidBlocked = await Send(owner, HttpMethod.Post, $"/api/pos/invoices/{instData.Invoice.InvoiceId}/void",
            new VoidRefundInvoiceRequest("Accidental void attempt", "1234"));
        Assert.Equal(HttpStatusCode.Conflict, voidBlocked.StatusCode);
    }

    private sealed class PosFactory : WebApplicationFactory<Program>
    {
        private readonly AuthApiTests.MemoryUsers _users = new(Password);
        private readonly MemoryPermissions _permissions;
        private readonly MemoryPosRepository _posRepo = new();
        private readonly MemoryInstallmentSupport _instSupport = new();

        public PosFactory() => _permissions = new(_users);

        internal HttpClient Client() => CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureTestServices(services =>
            {
                services.AddDataProtection().UseEphemeralDataProtectionProvider();
                services.RemoveAll<IUserRepository>();
                services.RemoveAll<IPermissionRepository>();
                services.RemoveAll<IAuthSessionRepository>();
                services.RemoveAll<IPosCounterRepository>();
                services.RemoveAll<IInstallmentRepository>();
                services.RemoveAll<ICustomOrderPaymentRepository>();
                services.AddSingleton<IUserRepository>(_users);
                services.AddSingleton<IPermissionRepository>(_permissions);
                services.AddSingleton<IAuthSessionRepository, TestAuthSessions>();
                services.AddSingleton<IPosCounterRepository>(_posRepo);
                services.AddSingleton<IInstallmentRepository>(_instSupport);
                services.AddSingleton<ICustomOrderPaymentRepository>(_instSupport);
            });
        }
    }

    private sealed class MemoryPermissions(AuthApiTests.MemoryUsers users) : IPermissionRepository
    {
        private PermissionSettings _current = new(["dashboard.view"], 0);
        public Task<PermissionSettings> GetAsync(CancellationToken ct) => Task.FromResult(_current);
        public Task<PermissionSaveResult> SaveAsync(int actorId, string[] keys, long expectedVersion, CancellationToken ct)
        {
            if (expectedVersion != _current.Version) return Task.FromResult(new PermissionSaveResult(Error: PermissionSaveError.Conflict));
            _current = new(keys, _current.Version + 1);
            return Task.FromResult(new PermissionSaveResult(_current));
        }
        public Task<PermissionSettings> GetEffectiveAsync(int id, CancellationToken ct) => Task.FromResult(_current);
        public Task<UserPermissionSettings?> GetUserAsync(int id, CancellationToken ct)
        {
            var user = users.Users.GetValueOrDefault(id);
            if (user?.Role != Roles.Assistant) return Task.FromResult<UserPermissionSettings?>(null);
            return Task.FromResult<UserPermissionSettings?>(new(new(user.UserId, user.FullName, user.Username, user.Role, "ACTIVE", null, user.AuthVersion), _current.GrantedKeys, true, 0, _current.Version));
        }
        public Task<UserPermissionSaveResult> SaveUserAsync(int actorId, int id, SaveUserPermissionsRequest request, CancellationToken ct) =>
            Task.FromResult(new UserPermissionSaveResult(Error: PermissionSaveError.NotFound));
    }

    private sealed class MemoryPosRepository : IPosCounterRepository
    {
        private readonly Dictionary<int, ShowroomPosProduct> _products = new()
        {
            [1] = new(1, "FF-LIV-001", "8901245001928", "Aurelia 3-Piece Teak Lounge Suite", "Living Room", 45000m, 2, 3, "lounge", true, 36000m),
            [2] = new(2, "FF-BED-004", "8901245001935", "Kandy Royal King Teak Bed", "Bedroom", 78000m, 1, 3, "bed", true, 62400m),
            [3] = new(3, "FF-DIN-002", "8901245001942", "Riviera Solid Teak Dining Table", "Dining Room", 62500m, 4, 3, "dining", true, 50000m),
            [4] = new(4, "FF-WAR-003", "8901245002024", "Royal Arch 3-Door Teak Wardrobe", "Bedroom", 145000m, 0, 3, "wardrobe", true, 116000m),
        };

        private readonly List<PosDraftBillRecord> _drafts = [];

        private readonly List<PosCustomerSummary> _customers =
        [
            new(1, "Nimal Silva", "+94 77 123 4567", "+94 77 123 4567", "Walk-in · Kottawa Showroom", DateTimeOffset.UtcNow)
        ];

        private readonly List<ShowroomInvoiceRecord> _invoices = [];
        private readonly Dictionary<string, ShowroomInvoiceRecord> _invoicesByIdem = new();
        private readonly Dictionary<string, PosInstallmentWriteRecord> _installmentsByIdem = new();
        private PosTillSessionRecord _till = new(
            1, DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5)), "Till #01", 25000m, "08:30 AM",
            0, 0m, 0, 0m, 0, 0m, 5, 0, 0, 0, 0, 25000m, 25000m, 0m, 0m, 0m, "OPEN", null, null, null, null);

        public Task<IReadOnlyList<ShowroomPosProduct>> ListProductsAsync(string? category, string? search, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ShowroomPosProduct>>(_products.Values.ToList());

        public Task<ShowroomPosProduct?> GetProductByIdAsync(int productId, CancellationToken ct) =>
            Task.FromResult(_products.GetValueOrDefault(productId));

        public Task<IReadOnlyList<PosCustomerSummary>> ListCustomersAsync(string? search, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<PosCustomerSummary>>(_customers.ToList());

        public Task<PosCustomerSummary?> GetCustomerByIdAsync(int customerId, CancellationToken ct) =>
            Task.FromResult(_customers.FirstOrDefault(c => c.CustomerId == customerId));

        public Task<PosWriteResult<PosCustomerSummary>> CreateCustomerAsync(CreatePosCustomerRequest request, CancellationToken ct)
        {
            if (_customers.Any(c => c.PhoneNumber == request.PhoneNumber))
                return Task.FromResult(new PosWriteResult<PosCustomerSummary>(Error: PosWriteError.DuplicatePhone, Message: "Duplicate phone"));
            var created = new PosCustomerSummary(_customers.Count + 1, request.FullName, request.PhoneNumber, request.WhatsappNumber, request.DeliveryAddress, DateTimeOffset.UtcNow);
            _customers.Add(created);
            return Task.FromResult(new PosWriteResult<PosCustomerSummary>(created));
        }

        public Task<IReadOnlyList<PosActiveOrderSummary>> ListActiveOrdersAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<PosActiveOrderSummary>>(
            [
                new PosActiveOrderSummary(
                    "ORD-20261229-0001",
                    "Nimal Silva",
                    "Custom 6-Seater Teak Dining Table (Teak, Qty 1)",
                    180000m,
                    60000m,
                    "CONFIRMED")
            ]);

        public Task<IReadOnlyList<ShowroomInvoiceRecord>> ListInvoicesAsync(string? search, string? paymentMode, DateOnly? date, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ShowroomInvoiceRecord>>(_invoices.ToList());

        public Task<ShowroomInvoiceRecord?> GetInvoiceByIdAsync(int invoiceId, CancellationToken ct) =>
            Task.FromResult(_invoices.FirstOrDefault(i => i.InvoiceId == invoiceId));

        public Task<PosWriteResult<ShowroomInvoiceRecord>> CreateInvoiceAsync(int actorId, string actorName, PosComputedCheckout checkout, CancellationToken ct)
        {
            if (!string.IsNullOrWhiteSpace(checkout.IdempotencyKey) && _invoicesByIdem.TryGetValue(checkout.IdempotencyKey, out var existing))
                return Task.FromResult(new PosWriteResult<ShowroomInvoiceRecord>(existing));

            foreach (var line in checkout.Lines)
            {
                var p = _products[line.ProductId];
                if (p.CurrentStock < line.Quantity)
                    return Task.FromResult(new PosWriteResult<ShowroomInvoiceRecord>(Error: PosWriteError.InsufficientStock, Message: "Insufficient stock"));
                _products[line.ProductId] = p with { CurrentStock = p.CurrentStock - line.Quantity };
            }

            var cust = checkout.CustomerId.HasValue ? _customers.First(c => c.CustomerId == checkout.CustomerId.Value) : null;
            var id = _invoices.Count + 891;
            var record = new ShowroomInvoiceRecord(
                id, $"INV-2026-{id:D4}", checkout.CustomerId, cust?.FullName ?? "Walk-in Customer", cust?.PhoneNumber ?? "+94 77 000 0000", cust?.DeliveryAddress,
                checkout.SubtotalAmount, checkout.DiscountCode, checkout.DiscountPercent, checkout.DiscountAmount, checkout.TotalAmount,
                checkout.PaymentMode, checkout.PaymentReference, checkout.CashReceived, checkout.ChangeDue, checkout.InvoiceStatus,
                checkout.IsCustomOrderDeposit, checkout.TillNumber, actorId, actorName, DateTimeOffset.UtcNow, null, null,
                checkout.Lines.Select((l, idx) => new ShowroomInvoiceLine(idx + 1, id, l.ProductId, l.SkuCode, l.ItemName, l.Quantity, l.UnitPrice, l.Subtotal, false)).ToList(),
                checkout.DeliveryConfirmed, checkout.ProofFileName, checkout.ProofContentType, checkout.ProofStorageKey,
                checkout.PaymentPlan);
            _invoices.Insert(0, record);
            if (checkout.DraftId is > 0)
            {
                var dIdx = _drafts.FindIndex(d => d.DraftId == checkout.DraftId.Value);
                if (dIdx >= 0) _drafts[dIdx] = _drafts[dIdx] with { DraftStatus = "CONVERTED", ConvertedInvoiceId = id };
            }
            if (!string.IsNullOrWhiteSpace(checkout.IdempotencyKey))
                _invoicesByIdem[checkout.IdempotencyKey] = record;
            return Task.FromResult(new PosWriteResult<ShowroomInvoiceRecord>(record));
        }

        public Task<PosWriteResult<PosInstallmentWriteRecord>> CreateInstallmentInvoiceAsync(
            int actorId,
            string actorName,
            PosComputedCheckout checkout,
            RegisterRetailInstallmentCommand inst,
            CancellationToken ct)
        {
            if (!string.IsNullOrWhiteSpace(checkout.IdempotencyKey) && _installmentsByIdem.TryGetValue(checkout.IdempotencyKey, out var existing))
                return Task.FromResult(new PosWriteResult<PosInstallmentWriteRecord>(existing with { WasDuplicate = true }));

            var invResult = CreateInvoiceAsync(actorId, actorName, checkout, ct).Result;
            if (invResult.Error != PosWriteError.None || invResult.Data is null)
                return Task.FromResult(new PosWriteResult<PosInstallmentWriteRecord>(Error: invResult.Error, Message: invResult.Message));

            var invoice = invResult.Data;
            var breakdown = WoodFlow.Application.Services.InstallmentPlanCalculator.Calculate(
                inst.OriginalBillTotal, inst.ChargeType, inst.ChargeValue, 50m,
                inst.InitialPaymentAmount, inst.InstallmentCount, inst.CollectionOption,
                inst.CompletionDiscountPercent ?? 0m);
            var agId = _installmentsByIdem.Count + 1;
            var agNo = $"INST-20261231-{agId:D4}";
            var invIdx = _invoices.FindIndex(i => i.InvoiceId == invoice.InvoiceId);
            if (invIdx >= 0)
            {
                invoice = _invoices[invIdx] with { LinkedInstallmentAgreementNumber = agNo, DeliveryConfirmed = false };
                _invoices[invIdx] = invoice;
            }
            var schedule = inst.DueDates.Select((d, i) => new InstallmentScheduleItemDto(
                ScheduleItemId: i + 1,
                InstallmentNumber: i + 1,
                DueDate: d,
                ScheduledAmount: breakdown.ScheduledInstallmentAmounts[i],
                PaidAmount: 0m,
                DiscountAppliedAmount: 0m,
                RemainingAmount: breakdown.ScheduledInstallmentAmounts[i],
                ItemStatus: "PENDING",
                PaidAt: null,
                LastDepositId: null)).ToList();

            var agreement = new InstallmentAgreementDetailsDto(
                AgreementId: agId,
                AgreementNumber: agNo,
                SourceType: "RETAIL_ORDER",
                OrderId: 0,
                OrderNumber: invoice.InvoiceNumber,
                QuotationId: 0,
                QuotationNumber: invoice.InvoiceNumber,
                CustomerId: inst.CustomerId,
                CustomerName: invoice.CustomerName,
                CustomerPhone: invoice.CustomerPhone,
                CustomerWhatsapp: invoice.CustomerPhone,
                IsTrustedCustomer: true,
                GuarantorName: inst.GuarantorName,
                GuarantorPhone: inst.GuarantorPhone,
                GuarantorNic: inst.GuarantorNic,
                GuarantorAddress: inst.GuarantorAddress,
                GuaranteeNotes: inst.GuaranteeNotes,
                HasGuaranteeDocument: false,
                GuaranteeFileName: null,
                GuaranteeDocumentUrl: null,
                ApprovedByUserId: actorId,
                ApprovedByName: actorName,
                ApprovedAt: DateTimeOffset.UtcNow,
                CollectionOption: inst.CollectionOption,
                InstallmentCount: inst.InstallmentCount,
                DeliveryEligible: inst.CollectionOption == "EARLY_COLLECTION",
                OriginalAgreedPrice: inst.OriginalBillTotal,
                ChargeType: breakdown.ChargeType,
                ChargeValue: breakdown.ChargeValue,
                AdditionalChargeAmount: breakdown.AdditionalChargeAmount,
                FinalInstallmentTotal: breakdown.FinalInstallmentTotal,
                MinInitialPaymentAmount: breakdown.MinInitialPaymentAmount,
                InitialPaymentAmount: breakdown.InitialPaymentAmount,
                CompletionDiscountPercent: breakdown.CompletionDiscountPercent,
                CompletionDiscountAmount: breakdown.EligibleCompletionDiscountAmount,
                CompletionDiscountApplied: false,
                NextCompletionDiscountAvailable: breakdown.EligibleCompletionDiscountAmount,
                FinalAmountDueAfterDiscount: Math.Max(0m, breakdown.RemainingAfterInitial - breakdown.EligibleCompletionDiscountAmount),
                AgreementStatus: "ACTIVE",
                TotalPaid: breakdown.InitialPaymentAmount,
                RemainingBalance: breakdown.RemainingAfterInitial,
                OrderStatus: "PAID",
                PaymentStatus: "PARTIALLY_PAID",
                LinkedJobId: null,
                LinkedJobTicketNo: null,
                LinkedJobStage: null,
                CreatedAt: DateTimeOffset.UtcNow,
                Schedule: schedule,
                Payments: [],
                RetailInvoiceId: invoice.InvoiceId,
                OrderReference: invoice.InvoiceNumber);

            var receipt = new CustomOrderPaymentReceiptDto(
                agId, invoice.InvoiceNumber, 0, invoice.InvoiceNumber, 0, invoice.InvoiceNumber,
                invoice.CustomerName, invoice.CustomerPhone, invoice.CustomerPhone,
                breakdown.FinalInstallmentTotal, breakdown.InitialPaymentAmount, breakdown.RemainingAfterInitial,
                checkout.PaymentMode, "ADVANCE_DEPOSIT", "SUCCEEDED", "PAID", checkout.PaymentReference,
                DateTimeOffset.UtcNow, actorId, actorName, false, null, null, null, null, null,
                "READY", null, null, false, "INSTALLMENTS");

            var written = new PosInstallmentWriteRecord(invoice, agreement, receipt, false);
            if (!string.IsNullOrWhiteSpace(checkout.IdempotencyKey))
                _installmentsByIdem[checkout.IdempotencyKey] = written;
            return Task.FromResult(new PosWriteResult<PosInstallmentWriteRecord>(written));
        }

        public Task<PosWriteResult<ShowroomInvoiceRecord>> VoidOrRefundInvoiceAsync(int actorId, string actorName, int invoiceId, string reason, IReadOnlyCollection<int>? itemIds, CancellationToken ct)
        {
            var idx = _invoices.FindIndex(i => i.InvoiceId == invoiceId);
            if (idx < 0) return Task.FromResult(new PosWriteResult<ShowroomInvoiceRecord>(Error: PosWriteError.NotFound));
            var existing = _invoices[idx];
            if (existing.InvoiceStatus == "VOIDED" || existing.Items.All(i => i.IsRefunded))
                return Task.FromResult(new PosWriteResult<ShowroomInvoiceRecord>(Error: PosWriteError.AlreadyVoided));
            if (!string.IsNullOrWhiteSpace(existing.LinkedInstallmentAgreementNumber))
                return Task.FromResult(new PosWriteResult<ShowroomInvoiceRecord>(Error: PosWriteError.AlreadyVoided, Message: "Active installment linked."));

            var active = existing.Items.Where(i => !i.IsRefunded).ToList();
            var target = itemIds is { Count: > 0 } ? active.Where(i => itemIds.Contains(i.ItemId)).ToList() : active;
            if (target.Count == 0)
                return Task.FromResult(new PosWriteResult<ShowroomInvoiceRecord>(Error: PosWriteError.Validation));

            foreach (var line in target)
            {
                var p = _products[line.ProductId];
                _products[line.ProductId] = p with { CurrentStock = p.CurrentStock + line.Quantity };
            }

            var targetIds = target.Select(t => t.ItemId).ToHashSet();
            var updatedItems = existing.Items.Select(i => targetIds.Contains(i.ItemId) ? i with { IsRefunded = true } : i).ToList();
            var isFullVoid = existing.InvoiceStatus != "REFUNDED" && target.Count == existing.Items.Count;
            var updated = existing with
            {
                InvoiceStatus = isFullVoid ? "VOIDED" : "REFUNDED",
                VoidReason = reason,
                VoidedAt = DateTimeOffset.UtcNow,
                Items = updatedItems
            };
            _invoices[idx] = updated;
            return Task.FromResult(new PosWriteResult<ShowroomInvoiceRecord>(updated));
        }

        public Task<PosTillSessionRecord> GetTillSessionAsync(DateOnly date, CancellationToken ct) => Task.FromResult(CurrentTill());

        public Task<PosTillSessionRecord> SaveTillCountAsync(int actorId, DateOnly date, TillDenominationRequest r, CancellationToken ct)
        {
            var current = CurrentTill();
            var coinsAmount = Math.Round(r.CoinsAmount, 2, MidpointRounding.AwayFromZero);
            var counted = WoodFlow.Application.Services.CounterReceiptService.ComputeCountedCash(
                r.Notes5000Count, r.Notes1000Count, r.Notes500Count, r.Notes100Count, r.Coins50Count, coinsAmount);
            _till = current with
            {
                Notes5000Count = r.Notes5000Count, Notes1000Count = r.Notes1000Count, Notes500Count = r.Notes500Count,
                Notes100Count = r.Notes100Count, Coins50Count = r.Coins50Count, CoinsAmount = coinsAmount,
                CountedCashAmount = counted, VarianceAmount = counted - current.ExpectedCashAmount
            };
            return Task.FromResult(CurrentTill());
        }

        public Task<PosWriteResult<PosTillSessionRecord>> CloseTillDayAsync(int actorId, string actorName, DateOnly date, CloseTillDayRequest r, CancellationToken ct)
        {
            var current = CurrentTill();
            var coinsAmount = Math.Round(r.CoinsAmount, 2, MidpointRounding.AwayFromZero);
            var counted = WoodFlow.Application.Services.CounterReceiptService.ComputeCountedCash(
                r.Notes5000Count, r.Notes1000Count, r.Notes500Count, r.Notes100Count, r.Coins50Count, coinsAmount);
            _till = current with
            {
                CoinsAmount = coinsAmount, CountedCashAmount = counted, VarianceAmount = counted - current.ExpectedCashAmount,
                SessionStatus = "CLOSED", ZReportNumber = $"ZR-{date:yyyy-MMdd}-01",
                ClosedByName = actorName, VerifiedByName = r.VerifiedByName ?? "Wimalasiri (Owner)", ClosedAt = DateTimeOffset.UtcNow
            };
            return Task.FromResult(new PosWriteResult<PosTillSessionRecord>(CurrentTill()));
        }

        public Task<PosWriteResult<PosTillSessionRecord>> ReopenTillDayAsync(int actorId, DateOnly date, CancellationToken ct)
        {
            _till = _till with { SessionStatus = "OPEN", ClosedAt = null };
            return Task.FromResult(new PosWriteResult<PosTillSessionRecord>(CurrentTill()));
        }

        public Task<(decimal DefaultDiscountPercent, decimal AssistantMaxDeltaPercent, decimal SafeMaxDiscountPercent)> GetDiscountPolicyAsync(CancellationToken ct) =>
            Task.FromResult((5m, 3m, 8m));

        public Task<ProofFileRecord?> GetInvoiceProofAsync(int invoiceId, CancellationToken ct)
        {
            var inv = _invoices.FirstOrDefault(i => i.InvoiceId == invoiceId);
            return Task.FromResult(inv is not null ? new ProofFileRecord(inv.InvoiceId, inv.ProofFileName, inv.ProofContentType, inv.ProofStorageKey) : null);
        }

        public Task<IReadOnlyList<PosDraftBillRecord>> ListDraftsAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<PosDraftBillRecord>>(_drafts.Where(d => d.DraftStatus is "DRAFT" or "PENDING_APPROVAL" or "APPROVED").ToList());

        public Task<PosDraftBillRecord?> GetDraftByIdAsync(int draftId, CancellationToken ct) =>
            Task.FromResult(_drafts.FirstOrDefault(d => d.DraftId == draftId));

        public Task<PosWriteResult<PosDraftBillRecord>> SaveDraftAsync(int actorId, string actorName, PosDraftBillRecord draft, CancellationToken ct)
        {
            var id = _drafts.Count + 1;
            var cust = draft.CustomerId.HasValue ? _customers.FirstOrDefault(c => c.CustomerId == draft.CustomerId.Value) : null;
            var saved = draft with { DraftId = id, DraftNumber = $"DRF-2026-{id:D4}", CustomerName = cust?.FullName, CustomerPhone = cust?.PhoneNumber };
            _drafts.Add(saved);
            return Task.FromResult(new PosWriteResult<PosDraftBillRecord>(saved));
        }

        public Task<PosWriteResult<PosDraftBillRecord>> UpdateDraftAsync(int actorId, string actorName, PosDraftBillRecord draft, CancellationToken ct)
        {
            var idx = _drafts.FindIndex(d => d.DraftId == draft.DraftId);
            if (idx < 0) return Task.FromResult(new PosWriteResult<PosDraftBillRecord>(Error: PosWriteError.NotFound));
            var existing = _drafts[idx];
            var updated = draft with { DraftNumber = existing.DraftNumber, CreatedBy = existing.CreatedBy, CreatedByName = existing.CreatedByName, CreatedAt = existing.CreatedAt };
            _drafts[idx] = updated;
            return Task.FromResult(new PosWriteResult<PosDraftBillRecord>(updated));
        }

        public Task<PosWriteResult<PosDraftBillRecord>> ApproveDraftDiscountAsync(int draftId, int actorId, string actorName, string discountType, decimal discountValue, string? approvalNotes, CancellationToken ct)
        {
            var idx = _drafts.FindIndex(d => d.DraftId == draftId);
            if (idx < 0) return Task.FromResult(new PosWriteResult<PosDraftBillRecord>(Error: PosWriteError.NotFound));
            var updated = _drafts[idx] with
            {
                DraftStatus = "APPROVED", ApprovalType = "DISCOUNT", DiscountType = discountType, DiscountValue = discountValue,
                ApprovedBy = actorId, ApprovedByName = actorName, ApprovedAt = DateTimeOffset.UtcNow, ApprovalNotes = approvalNotes
            };
            _drafts[idx] = updated;
            return Task.FromResult(new PosWriteResult<PosDraftBillRecord>(updated));
        }

        public Task<PosWriteResult<PosDraftBillRecord>> ReturnDraftAsync(int draftId, int actorId, string actorName, string? notes, CancellationToken ct)
        {
            var idx = _drafts.FindIndex(d => d.DraftId == draftId);
            if (idx < 0) return Task.FromResult(new PosWriteResult<PosDraftBillRecord>(Error: PosWriteError.NotFound));
            var updated = _drafts[idx] with { DraftStatus = "DRAFT", ApprovalNotes = notes };
            _drafts[idx] = updated;
            return Task.FromResult(new PosWriteResult<PosDraftBillRecord>(updated));
        }

        public Task<PosWriteResult<bool>> CancelDraftAsync(int draftId, int actorId, string actorName, CancellationToken ct)
        {
            var idx = _drafts.FindIndex(d => d.DraftId == draftId);
            if (idx < 0) return Task.FromResult(new PosWriteResult<bool>(Error: PosWriteError.NotFound));
            _drafts[idx] = _drafts[idx] with { DraftStatus = "CANCELLED" };
            return Task.FromResult(new PosWriteResult<bool>(true));
        }

        private PosTillSessionRecord CurrentTill()
        {
            decimal NetAmount(ShowroomInvoiceRecord inv)
            {
                if (inv.InvoiceStatus == "VOIDED") return 0m;
                var activeSubtotal = inv.Items.Where(i => !i.IsRefunded).Sum(i => i.Subtotal);
                return inv.SubtotalAmount > 0m ? Math.Round(inv.TotalAmount * (activeSubtotal / inv.SubtotalAmount), 2) : 0m;
            }

            var cashSales = _invoices.Where(i => i.PaymentMode == "CASH").Sum(NetAmount);
            var cashCount = _invoices.Count(i => i.PaymentMode == "CASH" && NetAmount(i) > 0m);
            var expected = _till.OpeningFloat + cashSales;
            return _till with
            {
                CashInvoiceCount = cashCount,
                CashSalesAmount = cashSales,
                ExpectedCashAmount = expected,
                VarianceAmount = _till.CountedCashAmount - expected
            };
        }
    }

    private sealed class MemoryInstallmentSupport : IInstallmentRepository, ICustomOrderPaymentRepository
    {
        public Task<InstallmentPolicyDto> GetPolicyAsync(CancellationToken ct) =>
            Task.FromResult(new InstallmentPolicyDto("PERCENT", 5m, 3m, 50m, DateTimeOffset.UtcNow));
        public Task<InstallmentPolicyDto> UpdatePolicyAsync(int actorId, UpdateInstallmentPolicyCommand command, CancellationToken ct) => throw new NotSupportedException();
        public Task<CustomOrderPaymentResult<InstallmentPaymentConfirmationDto>> CreateCustomOrderAgreementAsync(int actorId, string actorName, CreateCustomOrderInstallmentCommand command, CancellationToken ct) => throw new NotSupportedException();
        public Task<CustomOrderPaymentResult<InstallmentPaymentConfirmationDto>> RecordInstallmentPaymentAsync(int actorId, string actorName, RecordInstallmentPaymentCommand command, CancellationToken ct) => throw new NotSupportedException();
        public Task<InstallmentAgreementDetailsDto?> GetByQuotationIdAsync(int quotationId, CancellationToken ct) => Task.FromResult<InstallmentAgreementDetailsDto?>(null);
        public Task<InstallmentAgreementDetailsDto?> GetByAgreementIdAsync(int agreementId, CancellationToken ct) => Task.FromResult<InstallmentAgreementDetailsDto?>(null);
        public Task<GuaranteeDocumentRecord?> GetGuaranteeDocumentAsync(int agreementId, CancellationToken ct) => Task.FromResult<GuaranteeDocumentRecord?>(null);
        public Task<UniversalInstallmentWorkspaceDto> GetUniversalWorkspaceAsync(bool includeCustom, bool includeRetail, string? sourceType, string? status, int? planCount, string? search, CancellationToken ct) => throw new NotSupportedException();
        public Task<CustomOrderPaymentResult<InstallmentAgreementDetailsDto>> EditAgreementAsync(int agreementId, int actorId, bool isOwner, EditInstallmentAgreementCommand command, CancellationToken ct) => throw new NotSupportedException();
        public Task<CustomOrderPaymentResult<InstallmentAgreementDetailsDto>> CancelAgreementAsync(int agreementId, int actorId, string actorName, string reason, CancellationToken ct) => throw new NotSupportedException();
        public Task<CustomOrderPaymentResult<InstallmentAgreementDetailsDto>> ConfirmDeliveryAsync(int agreementId, int actorId, CancellationToken ct) => throw new NotSupportedException();
        public Task<CustomOrderPaymentResult<InstallmentPaymentConfirmationDto>> RegisterRetailAgreementAsync(int actorId, string actorName, RegisterRetailInstallmentCommand command, CancellationToken ct) => throw new NotSupportedException();
        public Task<CustomOrderPaymentResult<CustomOrderPaymentReceiptDto>> ConfirmFullPaymentAsync(int actorId, string actorName, RecordFullPaymentCommand command, CancellationToken ct) => throw new NotSupportedException();
        public Task<CustomOrderPaymentReceiptDto?> GetByQuotationIdAsync(int quotationId, CancellationToken ct, bool _ = false) => throw new NotSupportedException();
        public Task<CustomOrderPaymentReceiptDto?> GetByDepositIdAsync(int depositId, CancellationToken ct) => Task.FromResult<CustomOrderPaymentReceiptDto?>(null);
        public Task<ProofFileRecord?> GetProofMetadataAsync(int depositId, CancellationToken ct) => Task.FromResult<ProofFileRecord?>(null);
        public Task UpdateWhatsAppBridgeAsync(int depositId, string status, string? shareUrl, CancellationToken ct) => Task.CompletedTask;
        Task<CustomOrderPaymentReceiptDto?> ICustomOrderPaymentRepository.GetByQuotationIdAsync(int quotationId, CancellationToken ct) => Task.FromResult<CustomOrderPaymentReceiptDto?>(null);
    }
}
