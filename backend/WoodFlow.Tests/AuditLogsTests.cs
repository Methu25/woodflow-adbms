using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using WoodFlow.Api.Controllers;
using WoodFlow.Api.Security;
using WoodFlow.Application.Interfaces;
using WoodFlow.Infrastructure.Repositories;
using Xunit;

namespace WoodFlow.Tests;

public sealed class AuditLogsTests
{
    [Fact]
    public void DetailsExcludeUnknownAndNestedFields()
    {
        var values = AuditLogsRepository.ApprovedValues("users",
            """{"role":"OWNER","password_hash":"hidden","username":{"secret":"hidden"}}""");
        Assert.Equal("OWNER", Assert.Single(values!).Value);
        Assert.Empty(AuditLogsRepository.ApprovedValues("unknown", """{"role":"OWNER"}""")!);
    }

    [Theory]
    [InlineData("POS_INVOICE_VOIDED")]
    [InlineData("POS_INVOICE_REFUNDED")]
    public void ReversalDetailsExposeOnlyApprovedScalarFields(string action)
    {
        const string before = """{"status":"PAID","totalAmount":125}""";
        const string after = """{"status":"REFUNDED","refundAmount":25,"restoredUnits":1,"reason":"private","extra":42}""";
        var oldValues = AuditLogsRepository.ApprovedValues("showroom_invoices", before, action)!;
        Assert.Equal(2, oldValues.Count);
        Assert.Equal("PAID", oldValues["status"]);
        Assert.Equal("125", oldValues["totalAmount"]);
        var newValues = AuditLogsRepository.ApprovedValues("showroom_invoices", after, action)!;
        Assert.Equal(3, newValues.Count);
        Assert.Equal("REFUNDED", newValues["status"]);
        Assert.Equal("25", newValues["refundAmount"]);
        Assert.Equal("1", newValues["restoredUnits"]);
        Assert.Empty(AuditLogsRepository.ApprovedValues("showroom_invoices", after, "POS_INVOICE_CREATED")!);
    }

    [Theory]
    [InlineData("OWNER", "?page=2&pageSize=5&entity=users&actor=Sam&action=UPDATE&from=2026-01-01&to=2026-01-02", 200)]
    [InlineData("ASSISTANT", "", 403)]
    [InlineData("OWNER", "?pageSize=51", 400)]
    [InlineData("OWNER", "?from=2026-02-01&to=2026-01-01", 400)]
    public async Task ListEnforcesOwnerPolicyAndValidatesQuery(string role, string query, int status)
    {
        var repo = new Reader();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication("test").AddCookie("test", options =>
            options.Events.OnRedirectToAccessDenied = ctx => {
                ctx.Response.StatusCode = 403;
                return Task.CompletedTask;
            });
        builder.Services.AddAuthorization(AuthorizationPolicies.Configure);
        builder.Services.AddControllers().AddApplicationPart(typeof(AuditLogsController).Assembly);
        builder.Services.AddSingleton<IAuditLogsRepository>(repo);
        await using var app = builder.Build();
        app.UseAuthentication();
        app.Use(async (context, next) => {
            context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], "test"));
            await next();
        });
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        using var client = app.GetTestClient();
        using var response = await client.GetAsync("/api/audit-logs" + query);
        Assert.Equal((HttpStatusCode)status, response.StatusCode);
        if (status == 200)
        {
            Assert.Equal(2, repo.Query!.Page);
            Assert.Equal(5, repo.Query.PageSize);
            Assert.Equal("Sam", repo.Query.Actor);
            Assert.Equal("users", repo.Query.Entity);
            Assert.Equal("UPDATE", repo.Query.Action);
            Assert.Contains("\"recordId\":\"9007199254740993\"", await response.Content.ReadAsStringAsync());
            Assert.Contains("\"actorId\":null", await response.Content.ReadAsStringAsync());
        }
        else Assert.Null(repo.Query);
    }

    private sealed class Reader : IAuditLogsRepository
    {
        public AuditLogQuery? Query { get; private set; }
        public Task<AuditPage> ListAsync(AuditLogQuery query, CancellationToken ct)
        {
            Query = query;
            return Task.FromResult(new AuditPage([new("1", null, null, null, "INSERT", "users", "9007199254740993", null, null)], false));
        }
    }
}
