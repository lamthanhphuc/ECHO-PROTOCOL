using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using EchoProtocol.Api.Controllers;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Legal;
using EchoProtocol.Api.Services;
using EchoProtocol.Api.Services.Interfaces;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace EchoProtocol.Api.Tests;

public sealed class AgreementHttpTests
{
    private const string Secret = "agreement-http-test-signing-key-at-least-32-bytes";
    public static TheoryData<string, string> ProtectedRoutes => new()
    {
        { "/api/player/me", "GET" }, { "/api/player/me/avatar", "GET" },
        { "/api/player/me/avatar", "PUT" }, { "/api/player/me/avatar", "DELETE" },
        { "/api/player/cosmetics/reconcile", "POST" }, { "/api/player/cosmetics/equip", "POST" },
        { "/api/inventory/me", "GET" }, { "/api/inventory/loadout", "GET" },
        { "/api/inventory/equip", "POST" }, { "/api/inventory/unequip", "POST" },
        { "/api/shop/purchase", "POST" }, { "/api/shop/purchases", "GET" },
        { "/api/profiles/ai/me", "GET" }, { "/api/leaderboards", "GET" },
        { "/api/salvage/checkpoints/latest", "GET" }, { "/api/salvage/checkpoints", "POST" },
        { "/api/payments/orders", "GET" },
        { "/api/payments/orders/123", "GET" }, { "/api/payments/orders", "POST" },
        { "/api/payments/orders/123/checkout", "POST" }, { "/api/rooms", "POST" },
        { "/api/matches/123", "GET" }, { "/api/match-authority/123", "POST" },
        { "/api/telemetry/batch", "POST" }, { "/api/scenarios/resolve", "POST" }
    };

    // These endpoint probes exercise the production authentication/authorization/gate pipeline.
    // Actual purchase-history owner filtering is tested separately through its real controller/service.
    [Theory, MemberData(nameof(ProtectedRoutes))]
    public async Task ProtectedHttpRequiresCurrentAcceptanceAndPreservesAuthentication(string path, string method)
    {
        await using var db = Database(); var owner = Guid.NewGuid();
        using var server = Server(db, probes: true); using var client = server.CreateClient();
        async Task<HttpResponseMessage> Send() => await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send()).StatusCode);
        client.DefaultRequestHeaders.Authorization = Token(owner, expired: true);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send()).StatusCode);
        client.DefaultRequestHeaders.Authorization = Token(owner);
        var missing = await Send(); Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
        Assert.Contains("AGREEMENT_REQUIRED", await missing.Content.ReadAsStringAsync());
        db.UserAgreementAcceptances.Add(Acceptance(owner, "old")); await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await Send()).StatusCode);
        db.UserAgreementAcceptances.Add(Acceptance(Guid.NewGuid(), AgreementCatalog.Version)); await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await Send()).StatusCode);
        db.UserAgreementAcceptances.Add(Acceptance(owner, AgreementCatalog.Version)); await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await Send()).StatusCode);
    }

    [Fact]
    public async Task BootstrapProviderAndAdminKeepIndependentHttpAuthorization()
    {
        await using var db = Database(); using var server = Server(db, probes: true); using var client = server.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/payments/webhooks/payos", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/admin/probe")).StatusCode);
        client.DefaultRequestHeaders.Authorization = Token(Guid.NewGuid());
        Assert.Equal(HttpStatusCode.NoContent, (await client.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/admin/probe")).StatusCode);
        client.DefaultRequestHeaders.Authorization = Token(Guid.NewGuid(), admin: true);
        Assert.Equal(HttpStatusCode.NoContent, (await client.GetAsync("/api/admin/probe")).StatusCode);
        Assert.Empty(db.UserAgreementAcceptances);
    }

    [Fact]
    public async Task RealAgreementHttpAllowsReviewAcceptAndRenewalWithoutGateLoop()
    {
        await using var db = Database(); var owner = Guid.NewGuid();
        db.UserAgreementAcceptances.Add(Acceptance(owner, "old")); await db.SaveChangesAsync();
        using var server = Server(db); using var client = server.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/agreements/documents")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/agreements/status")).StatusCode);
        client.DefaultRequestHeaders.Authorization = Token(owner);
        Assert.Contains("\"accepted\":false", await client.GetStringAsync("/api/agreements/status"));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/shop/purchases")).StatusCode);
        var request = new AcceptAgreementRequest(AgreementCatalog.Version, AgreementCatalog.Hash, "vi", true,true,true,true,true,true);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/agreements/accept", request with { AdultConfirmed = false })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/agreements/accept", request with { PrivacyNoticeAcknowledged = false })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/api/agreements/accept", request with { ContentSha256 = "old" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/agreements/accept", request)).StatusCode);
        Assert.Contains("\"accepted\":true", await client.GetStringAsync("/api/agreements/status"));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/shop/purchases")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/agreements/accept", request)).StatusCode);
        Assert.Single(db.UserAgreementAcceptances.Where(a => a.UserId == owner && a.BundleVersion == AgreementCatalog.Version));
    }

    [Fact]
    public async Task RealPurchaseHistoryHttpDeniesUnauthenticatedAndIsolatesClaimOwner()
    {
        await using var db = Database(); var owner = Guid.NewGuid(); var foreign = Guid.NewGuid();
        db.UserAgreementAcceptances.Add(Acceptance(owner, AgreementCatalog.Version));
        db.UserAgreementAcceptances.Add(Acceptance(foreign, AgreementCatalog.Version));
        var item = new ShopItem { ItemId = Guid.NewGuid(), ItemName = "Foreign fixture item" };
        db.ShopItems.Add(item);
        db.PurchaseTransactions.Add(new PurchaseTransaction { PurchaseId = Guid.NewGuid(), UserId = foreign,
            ShopItemId = item.ItemId, ShopItem = item, PriceAtPurchase = 100, CreatedAtUtc = DateTime.UtcNow });
        await db.SaveChangesAsync();
        using var server = Server(db); using var client = server.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/shop/purchases")).StatusCode);
        client.DefaultRequestHeaders.Authorization = Token(owner, true);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/shop/purchases")).StatusCode);
        client.DefaultRequestHeaders.Authorization = Token(owner);
        var result = await client.GetStringAsync($"/api/shop/purchases?userId={foreign}");
        Assert.Single(await db.PurchaseTransactions.Where(p => p.UserId == foreign).ToListAsync());
        Assert.Contains("\"totalItems\":0", result); Assert.DoesNotContain(foreign.ToString(), result);
        client.DefaultRequestHeaders.Authorization = Token(foreign);
        var own = await client.GetStringAsync($"/api/shop/purchases?userId={owner}");
        Assert.Contains("\"totalItems\":1", own); Assert.Contains("Foreign fixture item", own);
    }

    private static AppDbContext Database() => new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    internal static UserAgreementAcceptance Acceptance(Guid user, string version) => new() {
        UserId = user, BundleVersion = version, ContentSha256 = AgreementCatalog.Hash, DocumentVersions = AgreementCatalog.DocumentVersions,
        Locale = "vi", AcceptedAtUtc = DateTime.UtcNow, AdultConfirmed = true, WarningAcknowledged = true,
        TermsAccepted = true, PrivacyNoticeAcknowledged = true, CommunityAccepted = true, TransactionsAccepted = true };
    internal static AuthenticationHeaderValue Token(Guid owner, bool expired = false, bool admin = false)
    {
        var now = DateTime.UtcNow;
        var token = new JwtSecurityToken("agreement-tests", "agreement-tests",
            [new Claim(ClaimTypes.NameIdentifier, owner.ToString()), new Claim(ClaimTypes.Role, admin ? "ADMIN" : "PLAYER")], now.AddMinutes(-10), now.AddMinutes(expired ? -5 : 5),
            new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Secret)), SecurityAlgorithms.HmacSha256));
        return new("Bearer", new JwtSecurityTokenHandler().WriteToken(token));
    }
    internal static TestServer Server(AppDbContext db, bool probes = false) => new(new WebHostBuilder().ConfigureServices(s => {
        s.AddLogging(); s.AddSingleton(db);
        s.AddControllers().AddApplicationPart(typeof(AgreementsController).Assembly);
        s.AddScoped<IPurchaseService>(_ => new PurchaseService(db, TimeProvider.System));
        s.AddScoped<IShopCatalogService>(_ => new ShopCatalogService(db));
        s.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o => o.TokenValidationParameters = new() {
            ValidateIssuer = true, ValidIssuer = "agreement-tests", ValidateAudience = true, ValidAudience = "agreement-tests",
            ValidateIssuerSigningKey = true, IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Secret)),
            ValidateLifetime = true, ClockSkew = TimeSpan.Zero });
        s.AddAuthorization();
    }).Configure(app => {
        app.UseRouting(); app.UseAuthentication(); app.UseAuthorization(); app.UseMiddleware<AgreementGateMiddleware>();
        app.UseEndpoints(e => {
            if (!probes) e.MapControllers();
            else foreach (var route in ProtectedRoutes)
                e.MapMethods((string)route[0], [(string)route[1]], c => { c.Response.StatusCode = 204; return Task.CompletedTask; }).RequireAuthorization();
            if (probes)
            {
                e.MapGet("/api/auth/me", c => { c.Response.StatusCode = 204; return Task.CompletedTask; }).RequireAuthorization();
                e.MapPost("/api/payments/webhooks/payos", c => { c.Response.StatusCode = 204; return Task.CompletedTask; }).AllowAnonymous();
                e.MapGet("/api/admin/probe", c => { c.Response.StatusCode = 204; return Task.CompletedTask; })
                    .RequireAuthorization(new Microsoft.AspNetCore.Authorization.AuthorizeAttribute { Roles = "ADMIN" });
            }
        });
    }));
}
