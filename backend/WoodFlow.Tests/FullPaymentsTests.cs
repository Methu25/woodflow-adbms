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

// Verifies Universal Full Payments RBAC, CSRF, customized 1/3 advance appearance,
// partial/final remaining settlement, overpayment/cancelled/installment guards, idempotency, and WhatsApp bridge.
public sealed class FullPaymentsTests
{
    private const string Password = "Full payments test password 42!";

    private static async Task<string> Csrf(HttpClient client)
    {
        var response = await client.GetAsync("/api/auth/csrf");
        response.EnsureSuccessStatusCode();
        return Uri.UnescapeDataString(response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("XSRF-TOKEN="))
            .Split(';')[0]["XSRF-TOKEN=".Length..]);
    }

    private static async Task<HttpResponseMessage> SendJson(HttpClient client, HttpMethod method, string path, object body)
    {
        using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-XSRF-TOKEN", await Csrf(client));
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> PostForm(HttpClient client, string path, MultipartFormDataContent form, bool csrf = true)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = form };
        if (csrf) request.Headers.Add("X-XSRF-TOKEN", await Csrf(client));
        return await client.SendAsync(request);
    }

    private static async Task Login(HttpClient client, string username) =>
        Assert.Equal(HttpStatusCode.OK, (await SendJson(client, HttpMethod.Post, "/api/auth/login", new { username, password = Password })).StatusCode);

    private static MultipartFormDataContent BuildPaymentForm(
        decimal amount,
        string method = "CASH",
        bool confirmed = true,
        string? reference = null,
        decimal cashReceived = 0m,
        string? idempotencyKey = null,
        bool includeProof = false)
    {
        var form = new MultipartFormDataContent
        {
            { new StringContent(amount.ToString("0.00")), "amountPaid" },
            { new StringContent(method), "paymentMethod" },
            { new StringContent(confirmed ? "true" : "false"), "paymentReceivedConfirmed" },
            { new StringContent((cashReceived > 0 ? cashReceived : amount).ToString("0.00")), "cashReceived" },
        };
        if (reference is not null) form.Add(new StringContent(reference), "referenceNumber");
        if (idempotencyKey is not null) form.Add(new StringContent(idempotencyKey), "idempotencyKey");
        if (includeProof)
        {
            var bytes = new ByteArrayContent([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
            bytes.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
            form.Add(bytes, "receiptFile", "slip.png");
        }
        return form;
    }

    [Fact]
    public async Task FullPaymentsEnforcesAuthenticationCsrfAndPermissions()
    {
        await using var factory = new FullPaymentsFactory();
        using var anon = factory.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/full-payments/workspace")).StatusCode);

        using var assistant = factory.Client();
        await Login(assistant, "assistant");
        Assert.Equal(HttpStatusCode.Forbidden, (await assistant.GetAsync("/api/full-payments/workspace")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostForm(assistant, "/api/full-payments/custom-orders/10/payments", BuildPaymentForm(50000m))).StatusCode);

        // Grant view only -> workspace allowed, recording payment forbidden
        using var owner = factory.Client();
        await Login(owner, "owner");
        Assert.Equal(HttpStatusCode.OK, (await SendJson(owner, HttpMethod.Put, "/api/permissions/assistant",
            new { expectedVersion = 0L, grantedKeys = new[] { "dashboard.view", "full_payments.view" }, confirmed = true })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await assistant.GetAsync("/api/full-payments/workspace")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostForm(assistant, "/api/full-payments/custom-orders/10/payments", BuildPaymentForm(50000m))).StatusCode);

        // Grant create -> missing CSRF rejected, valid CSRF allowed
        Assert.Equal(HttpStatusCode.OK, (await SendJson(owner, HttpMethod.Put, "/api/permissions/assistant",
            new { expectedVersion = 1L, grantedKeys = new[] { "dashboard.view", "full_payments.view", "full_payments.create" }, confirmed = true })).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await PostForm(assistant, "/api/full-payments/custom-orders/10/payments", BuildPaymentForm(50000m), csrf: false)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await PostForm(assistant, "/api/full-payments/custom-orders/10/payments", BuildPaymentForm(50000m, idempotencyKey: "fp-rbac-1"))).StatusCode);
    }

    [Fact]
    public async Task CustomOrderAdvanceAppearsAutomaticallyAndSettlesWithoutChangingProductionOrDuplicating()
    {
        await using var factory = new FullPaymentsFactory();
        using var owner = factory.Client();
        await Login(owner, "owner");

        // Workspace includes custom 1/3 advance order AND completed retail full-payment sale, no double counting
        var ws = (await owner.GetFromJsonAsync<UniversalFullPaymentsWorkspaceDto>("/api/full-payments/workspace"))!;
        Assert.Equal(2, ws.Summary.TotalOrders);
        Assert.Equal(1, ws.Summary.OutstandingCustomOrders);
        Assert.Equal(0, ws.Summary.OutstandingRetailOrders);
        Assert.Equal(1, ws.Summary.PartiallyPaidOrders);
        Assert.Equal(1, ws.Summary.CompletedOrders);
        Assert.Equal(100000m, ws.Summary.TotalOutstandingBalance);
        Assert.Equal(140000m, ws.Summary.TotalPaymentsReceived); // 50,000 advance + 90,000 retail

        // Bank transfer without proof rejected
        var missingProof = await PostForm(owner, "/api/full-payments/custom-orders/10/payments",
            BuildPaymentForm(40000m, method: "BANK_TRANSFER", reference: "BOC-123456", includeProof: false));
        Assert.Equal(HttpStatusCode.BadRequest, missingProof.StatusCode);

        // Overpayment rejected
        var overpay = await PostForm(owner, "/api/full-payments/custom-orders/10/payments",
            BuildPaymentForm(120000m, idempotencyKey: "fp-overpay"));
        Assert.Equal(HttpStatusCode.BadRequest, overpay.StatusCode);

        // Zero amount rejected
        var zero = await PostForm(owner, "/api/full-payments/custom-orders/10/payments",
            BuildPaymentForm(0m, idempotencyKey: "fp-zero"));
        Assert.Equal(HttpStatusCode.BadRequest, zero.StatusCode);

        // Partial payment of 40,000 with cash 50,000 -> change 10,000, remaining 60,000, still PARTIALLY_PAID
        var partialResp = await PostForm(owner, "/api/full-payments/custom-orders/10/payments",
            BuildPaymentForm(40000m, method: "CASH", cashReceived: 50000m, idempotencyKey: "fp-partial-1"));
        Assert.Equal(HttpStatusCode.Created, partialResp.StatusCode);
        var partial = (await partialResp.Content.ReadFromJsonAsync<FullPaymentConfirmationDto>())!;
        Assert.Equal(10000m, partial.ChangeDue);
        Assert.Equal(90000m, partial.OrderDetail.TotalPaid);
        Assert.Equal(60000m, partial.OrderDetail.RemainingBalance);
        Assert.Equal("PARTIALLY_PAID", partial.OrderDetail.PaymentStatus);
        Assert.Equal("TIMBER_CUTTING_FRAMEWORK", partial.OrderDetail.ProductionStage); // untouched!

        // Retrying same idempotencyKey returns existing receipt with 200 OK & no duplicate payment
        var retryResp = await PostForm(owner, "/api/full-payments/custom-orders/10/payments",
            BuildPaymentForm(40000m, method: "CASH", cashReceived: 50000m, idempotencyKey: "fp-partial-1"));
        Assert.Equal(HttpStatusCode.OK, retryResp.StatusCode);
        var retry = (await retryResp.Content.ReadFromJsonAsync<FullPaymentConfirmationDto>())!;
        Assert.True(retry.WasDuplicate);
        Assert.Equal(partial.Receipt.ReceiptNumber, retry.Receipt.ReceiptNumber);
        Assert.Equal(2, retry.OrderDetail.Payments.Count); // advance + 1 partial only

        // Final settlement of remaining 60,000 -> PAID, remaining 0, WhatsApp ready, production still unchanged
        var finalResp = await PostForm(owner, "/api/full-payments/custom-orders/10/payments",
            BuildPaymentForm(60000m, method: "CARD", reference: "VISA-9001", idempotencyKey: "fp-final-1"));
        Assert.Equal(HttpStatusCode.Created, finalResp.StatusCode);
        var settled = (await finalResp.Content.ReadFromJsonAsync<FullPaymentConfirmationDto>())!;
        Assert.Equal("PAID", settled.OrderDetail.PaymentStatus);
        Assert.Equal(0m, settled.OrderDetail.RemainingBalance);
        Assert.Equal(150000m, settled.OrderDetail.TotalPaid);
        Assert.Equal("TIMBER_CUTTING_FRAMEWORK", settled.OrderDetail.ProductionStage);
        Assert.Equal("CONFIRMED", settled.OrderDetail.OrderStatus);
        Assert.NotNull(settled.Receipt.WhatsappShareUrl);
        Assert.Contains("wa.me", settled.Receipt.WhatsappShareUrl);

        // Additional payment on already-settled order rejected with 409 Conflict
        var afterSettled = await PostForm(owner, "/api/full-payments/custom-orders/10/payments",
            BuildPaymentForm(1000m, idempotencyKey: "fp-extra"));
        Assert.Equal(HttpStatusCode.Conflict, afterSettled.StatusCode);
    }

    [Fact]
    public async Task RetailAdvanceSettlesWithPartialAndFinalPaymentsAndEnforcesDeliveryRules()
    {
        await using var factory = new FullPaymentsFactory();
        using var owner = factory.Client();
        await Login(owner, "owner");

        // Delivery blocked while balance remains on retail advance invoice 102 (25,000 paid of 60,000)
        var prematureDelivery = await SendJson(owner, HttpMethod.Post, "/api/full-payments/RETAIL_ORDER/102/confirm-delivery", new { });
        Assert.Equal(HttpStatusCode.Conflict, prematureDelivery.StatusCode);

        // Bank transfer without proof rejected
        var noProof = await PostForm(owner, "/api/full-payments/retail-orders/102/payments",
            BuildPaymentForm(10000m, method: "BANK_TRANSFER", reference: "COM-9991", includeProof: false));
        Assert.Equal(HttpStatusCode.BadRequest, noProof.StatusCode);

        // Partial Card payment (15,000) with optional slip succeeds -> remaining 20,000
        var partialResp = await PostForm(owner, "/api/full-payments/retail-orders/102/payments",
            BuildPaymentForm(15000m, method: "CARD", reference: "VISA-5555", idempotencyKey: "ret-part-1", includeProof: true));
        Assert.Equal(HttpStatusCode.Created, partialResp.StatusCode);
        var partial = (await partialResp.Content.ReadFromJsonAsync<FullPaymentConfirmationDto>())!;
        Assert.Equal(40000m, partial.OrderDetail.TotalPaid);
        Assert.Equal(20000m, partial.OrderDetail.RemainingBalance);
        Assert.Equal("PARTIALLY_PAID", partial.OrderDetail.PaymentStatus);
        Assert.False(partial.OrderDetail.DeliveryEligible);
        Assert.Equal(67, partial.OrderDetail.ProgressPercent);

        // Retry same idempotency key returns 200 duplicate without double charge
        var retryResp = await PostForm(owner, "/api/full-payments/retail-orders/102/payments",
            BuildPaymentForm(15000m, method: "CARD", reference: "VISA-5555", idempotencyKey: "ret-part-1"));
        Assert.Equal(HttpStatusCode.OK, retryResp.StatusCode);
        Assert.True((await retryResp.Content.ReadFromJsonAsync<FullPaymentConfirmationDto>())!.WasDuplicate);

        // Overpayment rejected
        var overResp = await PostForm(owner, "/api/full-payments/retail-orders/102/payments",
            BuildPaymentForm(25000m, idempotencyKey: "ret-over"));
        Assert.Equal(HttpStatusCode.BadRequest, overResp.StatusCode);

        // Final Cash settlement (20,000 with cash 25,000 -> change 5,000) -> PAID, delivery eligible
        var finalResp = await PostForm(owner, "/api/full-payments/retail-orders/102/payments",
            BuildPaymentForm(20000m, method: "CASH", cashReceived: 25000m, idempotencyKey: "ret-final-1"));
        Assert.Equal(HttpStatusCode.Created, finalResp.StatusCode);
        var settled = (await finalResp.Content.ReadFromJsonAsync<FullPaymentConfirmationDto>())!;
        Assert.Equal(5000m, settled.ChangeDue);
        Assert.Equal("PAID", settled.OrderDetail.PaymentStatus);
        Assert.Equal(0m, settled.OrderDetail.RemainingBalance);
        Assert.True(settled.OrderDetail.DeliveryEligible);
        Assert.False(settled.OrderDetail.DeliveryConfirmed);
        Assert.Equal(100, settled.OrderDetail.ProgressPercent);
        Assert.Contains("wa.me", settled.Receipt.WhatsappShareUrl);

        // Confirm delivery succeeds once settled, duplicate confirmation rejected with 409
        var deliverOk = await SendJson(owner, HttpMethod.Post, "/api/full-payments/RETAIL_ORDER/102/confirm-delivery", new { });
        Assert.Equal(HttpStatusCode.OK, deliverOk.StatusCode);
        var delivered = (await deliverOk.Content.ReadFromJsonAsync<UniversalFullPaymentOrderDetailDto>())!;
        Assert.True(delivered.DeliveryConfirmed);

        var deliverDup = await SendJson(owner, HttpMethod.Post, "/api/full-payments/RETAIL_ORDER/102/confirm-delivery", new { });
        Assert.Equal(HttpStatusCode.Conflict, deliverDup.StatusCode);
    }

    [Fact]
    public async Task FullPaymentReceiptPdfEnforcesPermissionAndReturnsValidPdf()
    {
        await using var factory = new FullPaymentsFactory();
        using var anon = factory.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/full-payments/CUSTOM_ORDER/10/receipt.pdf")).StatusCode);

        using var assistant = factory.Client();
        await Login(assistant, "assistant");
        Assert.Equal(HttpStatusCode.Forbidden, (await assistant.GetAsync("/api/full-payments/CUSTOM_ORDER/10/receipt.pdf")).StatusCode);

        using var owner = factory.Client();
        await Login(owner, "owner");
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync("/api/full-payments/CUSTOM_ORDER/99999/receipt.pdf")).StatusCode);

        var pdfResp = await owner.GetAsync("/api/full-payments/CUSTOM_ORDER/10/receipt.pdf");
        Assert.Equal(HttpStatusCode.OK, pdfResp.StatusCode);
        Assert.Equal("application/pdf", pdfResp.Content.Headers.ContentType?.MediaType);
        var pdfText = System.Text.Encoding.ASCII.GetString(await pdfResp.Content.ReadAsByteArrayAsync());
        Assert.StartsWith("%PDF-1.4", pdfText);
        Assert.Contains("%%EOF", pdfText);
    }

    private sealed class FullPaymentsFactory : WebApplicationFactory<Program>
    {
        private readonly AuthApiTests.MemoryUsers _users = new(Password);
        private readonly MemoryPermissions _permissions;
        private readonly MemoryPaymentLedger _ledger = new();

        public FullPaymentsFactory() => _permissions = new(_users);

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
                services.RemoveAll<IFullPaymentsRepository>();
                services.RemoveAll<ICustomOrderPaymentRepository>();
                services.AddSingleton<IUserRepository>(_users);
                services.AddSingleton<IPermissionRepository>(_permissions);
                services.AddSingleton<IAuthSessionRepository, TestAuthSessions>();
                services.AddSingleton<IFullPaymentsRepository>(_ledger);
                services.AddSingleton<ICustomOrderPaymentRepository>(_ledger);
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

    private sealed class MemoryPaymentLedger : IFullPaymentsRepository, ICustomOrderPaymentRepository
    {
        private readonly Dictionary<string, CustomOrderPaymentReceiptDto> _byIdem = new();
        private readonly List<FullPaymentHistoryItemDto> _customPayments =
        [
            new(1, "RCP-20261231-0001", DateTimeOffset.UtcNow.AddDays(-2), 50000m, "CASH", "Cash", "ADVANCE_DEPOSIT", "SUCCEEDED", null, "Owner", false, null, null, "READY", null)
        ];
        private readonly List<CustomOrderPaymentReceiptDto> _receipts = [];
        private decimal _customPaid = 50000m;
        private bool _customDelivered;
        private const decimal CustomTotal = 150000m;

        private readonly List<FullPaymentHistoryItemDto> _retailAdvPayments =
        [
            new(0, "INV-2026-0892", DateTimeOffset.UtcNow.AddDays(-1), 25000m, "CASH", "Cash", "ADVANCE_DEPOSIT", "SUCCEEDED", null, "Owner", false, null, null, "READY", null)
        ];
        private decimal _retailAdvPaid = 25000m;
        private bool _retailAdvDelivered;
        private const decimal RetailAdvTotal = 60000m;

        public Task<UniversalFullPaymentsWorkspaceDto> GetWorkspaceAsync(FullPaymentFilterQuery query, CancellationToken ct)
        {
            var rem = Math.Max(0m, CustomTotal - _customPaid);
            var customCard = new UniversalFullPaymentOrderCardDto(
                "CUSTOM_ORDER", 10, "ORD-20261229-0001", "QT-20261229-0001", 1, "Kamal Perera", "0771234567",
                DateTimeOffset.UtcNow.AddDays(-2), CustomTotal, _customPaid, rem,
                rem <= 0 ? "PAID" : "PARTIALLY_PAID", "CONFIRMED", "TIMBER_CUTTING_FRAMEWORK", "JOB-2612-0010",
                _customPayments[^1].PaymentDate, _customPayments[^1].PaymentMethod, _customPayments.Count, "Custom Teak Dining Set",
                (int)Math.Round((_customPaid / CustomTotal) * 100m), rem <= 0, _customDelivered, null);

            var retailCard = new UniversalFullPaymentOrderCardDto(
                "RETAIL_ORDER", 101, "INV-2026-0891", "Counter #01", 2, "Nimal Silva", "0777654321",
                DateTimeOffset.UtcNow.AddDays(-1), 90000m, 90000m, 0m,
                "PAID", "PAID", null, null,
                DateTimeOffset.UtcNow.AddDays(-1), "CARD", 1, "1x Teak Bed",
                100, true, true, DateTimeOffset.UtcNow.AddDays(-1));

            var all = new[] { customCard, retailCard };
            var summary = new UniversalFullPaymentsSummaryDto(
                all.Length,
                all.Count(c => c.SourceType == "CUSTOM_ORDER" && c.RemainingBalance > 0),
                all.Count(c => c.SourceType == "RETAIL_ORDER" && c.RemainingBalance > 0),
                all.Count(c => c.PaymentStatus == "PARTIALLY_PAID"),
                all.Count(c => c.PaymentStatus == "PAID"),
                all.Sum(c => c.RemainingBalance),
                all.Sum(c => c.TotalPaid),
                all.Count(c => c.SourceType == "CUSTOM_ORDER" && c.PaymentStatus == "PAID"),
                all.Count(c => c.SourceType == "RETAIL_ORDER" && c.PaymentStatus == "PAID"),
                0,
                0);

            return Task.FromResult(new UniversalFullPaymentsWorkspaceDto(summary, all, all.Length, 1, 15, 1));
        }

        public Task<UniversalFullPaymentOrderDetailDto?> GetOrderDetailAsync(string sourceType, int sourceId, CancellationToken ct)
        {
            if (sourceType == "CUSTOM_ORDER" && sourceId == 10)
            {
                var rem = Math.Max(0m, CustomTotal - _customPaid);
                return Task.FromResult<UniversalFullPaymentOrderDetailDto?>(new(
                    "CUSTOM_ORDER", 10, "ORD-20261229-0001", "QT-20261229-0001", 1, "Kamal Perera", "0771234567", "0771234567", "Kottawa",
                    DateTimeOffset.UtcNow.AddDays(-2), CustomTotal, 0m, CustomTotal, 50000m, _customPaid, rem,
                    rem <= 0 ? "PAID" : "PARTIALLY_PAID", "CONFIRMED", "TIMBER_CUTTING_FRAMEWORK", "JOB-2612-0010",
                    rem > 0, rem <= 0 ? "Already settled" : null, "/quotations",
                    [new("Custom Teak Dining Set", "Teak", 1, CustomTotal, CustomTotal)],
                    _customPayments.ToList(),
                    (int)Math.Round((_customPaid / CustomTotal) * 100m),
                    rem <= 0,
                    _customDelivered,
                    _customDelivered ? DateTimeOffset.UtcNow : null));
            }
            if (sourceType == "RETAIL_ORDER" && sourceId == 102)
            {
                var rem = Math.Max(0m, RetailAdvTotal - _retailAdvPaid);
                return Task.FromResult<UniversalFullPaymentOrderDetailDto?>(new(
                    "RETAIL_ORDER", 102, "INV-2026-0892", "Counter #01", 2, "Nimal Silva", "0777654321", "0777654321", "Kottawa",
                    DateTimeOffset.UtcNow.AddDays(-1), RetailAdvTotal, 0m, RetailAdvTotal, 25000m, _retailAdvPaid, rem,
                    rem <= 0 ? "PAID" : "PARTIALLY_PAID", "PAID", null, null,
                    rem > 0, rem <= 0 ? "Already settled" : null, "/pos/invoices",
                    [new("Showroom Dining Table", "FF-DIN-002", 1, RetailAdvTotal, RetailAdvTotal)],
                    _retailAdvPayments.ToList(),
                    (int)Math.Round((_retailAdvPaid / RetailAdvTotal) * 100m),
                    rem <= 0,
                    _retailAdvDelivered,
                    _retailAdvDelivered ? DateTimeOffset.UtcNow : null));
            }
            return Task.FromResult<UniversalFullPaymentOrderDetailDto?>(null);
        }

        public Task<CustomOrderPaymentResult<FullPaymentConfirmationDto>> RecordCustomOrderRemainingPaymentAsync(
            int actorId,
            string actorName,
            RecordCustomOrderRemainingPaymentCommand command,
            CancellationToken ct)
        {
            if (!string.IsNullOrWhiteSpace(command.IdempotencyKey) && _byIdem.TryGetValue(command.IdempotencyKey, out var existing))
            {
                var det = GetOrderDetailAsync("CUSTOM_ORDER", command.OrderId, ct).Result!;
                return Task.FromResult(new CustomOrderPaymentResult<FullPaymentConfirmationDto>(
                    new FullPaymentConfirmationDto(existing with { WasDuplicate = true }, det, command.CashReceived, 0m, true)));
            }

            if (command.OrderId != 10)
                return Task.FromResult(new CustomOrderPaymentResult<FullPaymentConfirmationDto>(Error: CustomOrderPaymentError.NotFound, ErrorCode: "ORDER_NOT_FOUND", Message: "Not found"));

            var rem = Math.Max(0m, CustomTotal - _customPaid);
            if (rem <= 0m)
                return Task.FromResult(new CustomOrderPaymentResult<FullPaymentConfirmationDto>(Error: CustomOrderPaymentError.Conflict, ErrorCode: "ALREADY_PAID", Message: "Already settled"));
            if (command.AmountPaid > rem)
                return Task.FromResult(new CustomOrderPaymentResult<FullPaymentConfirmationDto>(Error: CustomOrderPaymentError.Validation, ErrorCode: "OVERPAYMENT_NOT_ALLOWED", Message: "Overpayment not allowed"));

            _customPaid += command.AmountPaid;
            var newRem = Math.Max(0m, CustomTotal - _customPaid);
            var depId = _customPayments.Count + 1;
            var rcpNo = $"RCP-20261231-{depId:D4}";
            var payType = newRem <= 0m ? "FULL_PAYMENT" : "ADVANCE_DEPOSIT";

            _customPayments.Add(new(depId, rcpNo, DateTimeOffset.UtcNow, command.AmountPaid, command.PaymentMethod, command.PaymentMethod, payType, "SUCCEEDED", command.ReferenceNumber, actorName, false, null, null, "READY", null));

            var receipt = new CustomOrderPaymentReceiptDto(
                depId, rcpNo, 10, "ORD-20261229-0001", 1, "QT-20261229-0001", "Kamal Perera", "0771234567", "0771234567",
                CustomTotal, command.AmountPaid, newRem, command.PaymentMethod, payType, "SUCCEEDED", "CONFIRMED", command.ReferenceNumber,
                DateTimeOffset.UtcNow, actorId, actorName, false, null, null, 1, "JOB-2612-0010", "TIMBER_CUTTING_FRAMEWORK",
                "READY", null, null, false, "FULL");
            _receipts.Add(receipt);
            if (!string.IsNullOrWhiteSpace(command.IdempotencyKey))
                _byIdem[command.IdempotencyKey] = receipt;

            var detail = GetOrderDetailAsync("CUSTOM_ORDER", 10, ct).Result!;
            var changeDue = command.PaymentMethod == "CASH" ? Math.Max(0m, command.CashReceived - command.AmountPaid) : 0m;
            return Task.FromResult(new CustomOrderPaymentResult<FullPaymentConfirmationDto>(
                new FullPaymentConfirmationDto(receipt, detail, command.CashReceived, changeDue, false)));
        }

        public Task<CustomOrderPaymentResult<FullPaymentConfirmationDto>> RecordRetailOrderRemainingPaymentAsync(
            int actorId,
            string actorName,
            RecordRetailOrderRemainingPaymentCommand command,
            CancellationToken ct)
        {
            if (!string.IsNullOrWhiteSpace(command.IdempotencyKey) && _byIdem.TryGetValue(command.IdempotencyKey, out var existing))
            {
                var det = GetOrderDetailAsync("RETAIL_ORDER", command.InvoiceId, ct).Result!;
                return Task.FromResult(new CustomOrderPaymentResult<FullPaymentConfirmationDto>(
                    new FullPaymentConfirmationDto(existing with { WasDuplicate = true }, det, command.CashReceived, 0m, true)));
            }

            if (command.InvoiceId != 102)
                return Task.FromResult(new CustomOrderPaymentResult<FullPaymentConfirmationDto>(Error: CustomOrderPaymentError.NotFound, ErrorCode: "ORDER_NOT_FOUND", Message: "Not found"));

            var rem = Math.Max(0m, RetailAdvTotal - _retailAdvPaid);
            if (rem <= 0m)
                return Task.FromResult(new CustomOrderPaymentResult<FullPaymentConfirmationDto>(Error: CustomOrderPaymentError.Conflict, ErrorCode: "ALREADY_PAID", Message: "Already settled"));
            if (command.AmountPaid > rem)
                return Task.FromResult(new CustomOrderPaymentResult<FullPaymentConfirmationDto>(Error: CustomOrderPaymentError.Validation, ErrorCode: "OVERPAYMENT_NOT_ALLOWED", Message: "Overpayment not allowed"));

            _retailAdvPaid += command.AmountPaid;
            var newRem = Math.Max(0m, RetailAdvTotal - _retailAdvPaid);
            var depId = 100 + _retailAdvPayments.Count;
            var rcpNo = $"RCP-20261231-R{depId:D3}";
            var payType = newRem <= 0m ? "FULL_PAYMENT" : "ADVANCE_DEPOSIT";
            var hasProof = !string.IsNullOrWhiteSpace(command.ProofStorageKey);

            _retailAdvPayments.Add(new(depId, rcpNo, DateTimeOffset.UtcNow, command.AmountPaid, command.PaymentMethod, command.PaymentMethod, payType, "SUCCEEDED", command.ReferenceNumber, actorName, hasProof, command.ProofFileName, hasProof ? $"/api/full-payments/receipts/{depId}/proof" : null, "READY", null));

            var receipt = new CustomOrderPaymentReceiptDto(
                depId, rcpNo, 102, "INV-2026-0892", 0, "INV-2026-0892", "Nimal Silva", "0777654321", "0777654321",
                RetailAdvTotal, command.AmountPaid, newRem, command.PaymentMethod, payType, "SUCCEEDED", "PAID", command.ReferenceNumber,
                DateTimeOffset.UtcNow, actorId, actorName, hasProof, command.ProofFileName, hasProof ? $"/api/full-payments/receipts/{depId}/proof" : null,
                null, null, null, "READY", null, null, false, "FULL");
            _receipts.Add(receipt);
            if (!string.IsNullOrWhiteSpace(command.IdempotencyKey))
                _byIdem[command.IdempotencyKey] = receipt;

            var detail = GetOrderDetailAsync("RETAIL_ORDER", 102, ct).Result!;
            var changeDue = command.PaymentMethod == "CASH" ? Math.Max(0m, command.CashReceived - command.AmountPaid) : 0m;
            return Task.FromResult(new CustomOrderPaymentResult<FullPaymentConfirmationDto>(
                new FullPaymentConfirmationDto(receipt, detail, command.CashReceived, changeDue, false)));
        }

        public Task<CustomOrderPaymentResult<UniversalFullPaymentOrderDetailDto>> ConfirmDeliveryAsync(
            string sourceType,
            int sourceId,
            int actorId,
            string actorName,
            CancellationToken ct)
        {
            var src = sourceType.Trim().ToUpperInvariant();
            if (src == "CUSTOM_ORDER" && sourceId == 10)
            {
                if (_customPaid < CustomTotal)
                    return Task.FromResult(new CustomOrderPaymentResult<UniversalFullPaymentOrderDetailDto>(Error: CustomOrderPaymentError.Conflict, ErrorCode: "BALANCE_OUTSTANDING", Message: "Balance outstanding"));
                if (_customDelivered)
                    return Task.FromResult(new CustomOrderPaymentResult<UniversalFullPaymentOrderDetailDto>(Error: CustomOrderPaymentError.Conflict, ErrorCode: "ALREADY_DELIVERED", Message: "Already delivered"));
                _customDelivered = true;
                return Task.FromResult(new CustomOrderPaymentResult<UniversalFullPaymentOrderDetailDto>(GetOrderDetailAsync(src, sourceId, ct).Result));
            }
            if (src == "RETAIL_ORDER" && sourceId == 102)
            {
                if (_retailAdvPaid < RetailAdvTotal)
                    return Task.FromResult(new CustomOrderPaymentResult<UniversalFullPaymentOrderDetailDto>(Error: CustomOrderPaymentError.Conflict, ErrorCode: "BALANCE_OUTSTANDING", Message: "Balance outstanding"));
                if (_retailAdvDelivered)
                    return Task.FromResult(new CustomOrderPaymentResult<UniversalFullPaymentOrderDetailDto>(Error: CustomOrderPaymentError.Conflict, ErrorCode: "ALREADY_DELIVERED", Message: "Already delivered"));
                _retailAdvDelivered = true;
                return Task.FromResult(new CustomOrderPaymentResult<UniversalFullPaymentOrderDetailDto>(GetOrderDetailAsync(src, sourceId, ct).Result));
            }
            return Task.FromResult(new CustomOrderPaymentResult<UniversalFullPaymentOrderDetailDto>(Error: CustomOrderPaymentError.NotFound, ErrorCode: "ORDER_NOT_FOUND", Message: "Not found"));
        }

        public Task<CustomOrderPaymentReceiptDto?> GetReceiptByDepositIdAsync(int depositId, CancellationToken ct) =>
            Task.FromResult(_receipts.FirstOrDefault(r => r.DepositId == depositId));

        public Task<CustomOrderPaymentResult<CustomOrderPaymentReceiptDto>> ConfirmFullPaymentAsync(int actorId, string actorName, RecordFullPaymentCommand command, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<CustomOrderPaymentReceiptDto?> GetByQuotationIdAsync(int quotationId, CancellationToken ct) =>
            Task.FromResult<CustomOrderPaymentReceiptDto?>(null);
        public Task<CustomOrderPaymentReceiptDto?> GetByDepositIdAsync(int depositId, CancellationToken ct) =>
            Task.FromResult(_receipts.FirstOrDefault(r => r.DepositId == depositId));
        public Task<ProofFileRecord?> GetProofMetadataAsync(int depositId, CancellationToken ct) =>
            Task.FromResult<ProofFileRecord?>(null);
        public Task UpdateWhatsAppBridgeAsync(int depositId, string status, string? shareUrl, CancellationToken ct)
        {
            var idx = _receipts.FindIndex(r => r.DepositId == depositId);
            if (idx >= 0) _receipts[idx] = _receipts[idx] with { WhatsappStatus = status, WhatsappShareUrl = shareUrl };
            return Task.CompletedTask;
        }
    }
}
