using EchoProtocol.Api.Configurations;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.DTOs.Admin;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Health;
using EchoProtocol.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace EchoProtocol.Api.Tests;

public sealed partial class MatchResultPostgreSqlIntegrationTests
{
    [Fact, Trait("Category", "ControlledBootstrapPostgreSql")]
    public async Task ConcurrentBootstrapsPreserveCatalogOverridesAndSceneRegistration()
    {
        await using var scope = await PostgresScope.CreateAsync();
        var manifest = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,
            "Content", "AEDV02", "Rev02SceneManifest.json"));
        async Task Bootstrap()
        {
            await using var db = scope.CreateDbContext();
            await ShopCatalogSeeder.SeedProductionCatalogAsync(db, TimeProvider.System, NullLogger.Instance);
            await AEDV02SceneRegistry.RegisterPilotAsync(db, manifest, DateTime.UtcNow);
            await new ProfileTuningService(db, Options.Create(new PlayerAIProfileSettings()),
                Options.Create(new TeamProfileSettings()), TimeProvider.System).EnsureReleaseBaselineAsync(default);
        }

        await Task.WhenAll(Bootstrap(), Bootstrap());
        await using var verify = scope.CreateDbContext();
        var count = await verify.ShopItems.CountAsync();
        var scanner = await verify.ShopItems.SingleAsync(x => x.ItemName == "Field Scanner");
        scanner.ItemName = "Scanner QA";
        scanner.Description = "Updated description";
        scanner.Price = 123;
        scanner.RequiredLevel = 5;
        scanner.IsActive = false;
        await verify.SaveChangesAsync();
        var registration = await verify.AEDV02SceneContents.AsNoTracking().SingleAsync();
        var profilePolicy = await verify.ProfileTuningVersions.AsNoTracking().SingleAsync();
        Assert.StartsWith("AI_PROFILE_ADMIN_RELEASE01_", profilePolicy.Version);

        await Bootstrap();
        await verify.Entry(scanner).ReloadAsync();
        Assert.Equal(("Scanner QA", "Updated description"), (scanner.ItemName, scanner.Description));
        Assert.Equal((123, 5, false), (scanner.Price, scanner.RequiredLevel, scanner.IsActive));
        Assert.Equal(count, await verify.ShopItems.CountAsync());
        var unchanged = await verify.AEDV02SceneContents.AsNoTracking().SingleAsync();
        Assert.Equal(registration.RegisteredAtUtc, unchanged.RegisteredAtUtc);
        Assert.Equal(registration.Fingerprint, unchanged.Fingerprint);
        Assert.Equal(profilePolicy.Version, (await verify.ProfileTuningVersions.AsNoTracking().SingleAsync()).Version);
    }

    [Fact, Trait("Category", "ControlledBootstrapPostgreSql")]
    public async Task PaymentPackageMigrationPreservesExistingOrdersAndSerializesEdits()
    {
        await using var scope = await PostgresScope.CreateAsync("20261211230000_AllowKickAcknowledgement");
        await using var db = scope.CreateDbContext();
        var seed = new AdminSeedSettings { Username = "package-admin", Email = "pack@echo.invalid",
            Password = Guid.NewGuid().ToString("N") };
        await DbInitializer.InitializeAsync(db, Options.Create(seed), new BCryptPasswordHasher(), NullLogger.Instance);
        var actor = await db.Users.Select(x => x.Id).SingleAsync();
        var order = new PaymentOrder
        {
            PaymentOrderId = Guid.NewGuid(), UserId = actor, Provider = "PAYOS", Purpose = "WALLET_CREDIT",
            ProductReference = "WALLET_COIN_500", Amount = 20000, Currency = "VND",
            WalletCreditAmount = 500, FulfillmentKind = Enums.PaymentFulfillmentKind.WALLET_CREDIT,
            Status = Enums.PaymentOrderStatus.CREATED, IdempotencyKey = "pre-migration",
            RequestFingerprint = new string('a', 64), CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
        };
        db.PaymentOrders.Add(order);
        await db.SaveChangesAsync();
        await db.Database.MigrateAsync();
        Assert.Empty(await db.PaymentPackageVersions.ToListAsync());
        var options = Options.Create(new PaymentCatalogSettings
        {
            AllowedProviders = ["PAYOS"],
            Products = [new PaymentProductSettings { ProductReference = order.ProductReference, DisplayName = "Original",
                Currency = "VND", Amount = 20000, Purpose = "WALLET_CREDIT", FulfillmentKind = "WALLET_CREDIT",
                WalletCreditAmount = 500, IsActive = true, ExpiresAfterMinutes = 30 }]
        });
        async Task<Microsoft.AspNetCore.Mvc.IActionResult> Edit(int credits)
        {
            await using var writer = scope.CreateDbContext();
            var api = new Controllers.AdminPaymentPackagesController(writer, options, TimeProvider.System);
            var http = new Microsoft.AspNetCore.Http.DefaultHttpContext();
            http.User = new(new System.Security.Claims.ClaimsIdentity([
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, actor.ToString())], "Bearer"));
            api.ControllerContext = new() { HttpContext = http };
            return await api.Save(new() { ProductReference = order.ProductReference, DisplayName = "Revised",
                ExpectedRevision = 0, Amount = 30000, WalletCredit = credits, IsActive = true }, default);
        }
        var edits = await Task.WhenAll(Edit(700), Edit(800));
        Assert.Single(edits.OfType<Microsoft.AspNetCore.Mvc.OkObjectResult>());
        Assert.Single(edits.OfType<Microsoft.AspNetCore.Mvc.ConflictObjectResult>());
        Assert.Single(await db.PaymentPackageVersions.ToListAsync());
        var saved = await db.PaymentOrders.AsNoTracking().SingleAsync();
        Assert.Equal((order.PaymentOrderId, 20000m, 500), (saved.PaymentOrderId, saved.Amount, saved.WalletCreditAmount!.Value));
    }

    [Fact, Trait("Category", "ControlledBootstrapPostgreSql")]
    public async Task AdminLogoutIsVisibleAcrossApiInstances()
    {
        await using var scope = await PostgresScope.CreateAsync();
        await using var db = scope.CreateDbContext();
        var seed = new AdminSeedSettings { Username = "session-admin", Email = "session@echo.invalid",
            Password = Guid.NewGuid().ToString("N") };
        var hasher = new BCryptPasswordHasher();
        await DbInitializer.InitializeAsync(db, Options.Create(seed), hasher, NullLogger.Instance);
        var settings = Options.Create(new JwtSettings
        {
            Issuer = "test", Audience = "test", SecretKey = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)),
            ExpiryMinutes = 60, RefreshTokenExpiryDays = 14
        });
        var auth = new AuthService(db, hasher, new JwtTokenService(settings), settings);
        async Task<System.Security.Claims.ClaimsPrincipal> Login()
        {
            var login = await auth.LoginAsync(new() { Username = seed.Username, Password = seed.Password });
            Assert.True(login.IsSuccess);
            var token = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ReadJwtToken(login.Data!.AccessToken);
            return new(new System.Security.Claims.ClaimsIdentity(token.Claims, "Bearer"));
        }
        var first = await Login();
        var second = await Login();
        await using var reader = scope.CreateDbContext();
        Assert.True(await JwtTokenService.IsSessionActiveAsync(first, reader, default));
        await auth.LogoutCurrentAsync(Guid.Parse(first.FindFirst(JwtTokenService.AdminFamilyClaim)!.Value), default);
        Assert.False(await JwtTokenService.IsSessionActiveAsync(first, reader, default));
        Assert.True(await JwtTokenService.IsSessionActiveAsync(second, reader, default));
    }

    [Fact, Trait("Category", "ControlledBootstrapPostgreSql")]
    public async Task RepeatAdminBootstrapPreservesExistingWalletAndRejectsPlayerCollision()
    {
        await using var scope = await PostgresScope.CreateAsync();
        await using var db = scope.CreateDbContext();
        var options = Options.Create(new AdminSeedSettings
        {
            Username = "bootstrap-admin",
            Email = "bootstrap-admin@echo.invalid",
            Password = "isolated-test-only",
            InitialWalletBalance = 10
        });
        var hasher = new BCryptPasswordHasher();
        Task Seed() => DbInitializer.InitializeAsync(db, options, hasher, NullLogger.Instance);
        await Seed();
        var admin = await db.Users.Include(x => x.Wallet).SingleAsync();
        var passwordHash = admin.PasswordHash;
        options.Value.Password = "different-isolated-test";
        options.Value.InitialWalletBalance = 50;
        await Seed();
        Assert.Equal(passwordHash, admin.PasswordHash);
        Assert.Equal(10, admin.Wallet!.Balance);

        options.Value.Username = "bootstrap-player";
        db.Users.Add(new User
        {
            Username = options.Value.Username,
            Email = "player@echo.invalid",
            PasswordHash = "isolated",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        options.Value.Email = "player@echo.invalid";
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(Seed);
        Assert.Equal(2, await db.Users.CountAsync());
    }

    [Fact, Trait("Category", "ControlledBootstrapPostgreSql")]
    public async Task SchemaReadinessAndIntegrityUpgradePreserveIndependentLifecycleColumns()
    {
        const string previous = "20261201145736_PinSalvageRunRules";
        await using var scope = await PostgresScope.CreateAsync(previous);
        await using var db = scope.CreateDbContext();
        var check = new SchemaHealthCheck(db);
        Assert.Equal(HealthStatus.Unhealthy, (await check.CheckHealthAsync(new())).Status);

        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync();
        Assert.Equal(HealthStatus.Healthy, (await check.CheckHealthAsync(new())).Status);
        await migrator.MigrateAsync(previous);
        // The synthetic fixture now has the historically observed guard and an independent ledger entry.
        const string observed = "20261207061836_AddMatchConfigurationLifecycle";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion") VALUES ({observed}, '8.0.0')
            """);
        const string snapshot = "{}";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "RemoteFixedBalanceVersions"
                ("Version", "MapId", "Difficulty", "ProtocolVersion", "SnapshotJson", "ContentHash", "IsActive",
                 "CreatedAtUtc", "HasBeenActivated", "IsArchived")
            VALUES ('synthetic-pre-existing', 'SciFi', 'NORMAL', 'RFB-1', {snapshot}, {new string('f', 64)}, false,
                 {DateTime.UtcNow}, true, true)
            """);

        await migrator.MigrateAsync();
        await migrator.MigrateAsync();
        Assert.Equal(HealthStatus.Healthy, (await check.CheckHealthAsync(new())).Status);

        Task<bool> LifecycleValuesStillPresent() => db.Database.SqlQueryRaw<bool>("""
            SELECT "HasBeenActivated" AND "IsArchived" AS "Value" FROM "RemoteFixedBalanceVersions"
            """).SingleAsync();
        Assert.True(await LifecycleValuesStillPresent());
        Assert.Contains(observed, await db.Database.GetAppliedMigrationsAsync());
        Assert.True((await db.RemoteFixedBalanceVersions.SingleAsync()).IsArchived);
        await db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE "RemoteFixedBalanceVersions" ALTER COLUMN "IsArchived" SET DEFAULT true
            """);
        Assert.Equal(HealthStatus.Unhealthy, (await check.CheckHealthAsync(new())).Status);
        await db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE "RemoteFixedBalanceVersions" ALTER COLUMN "IsArchived" SET DEFAULT false
            """);
        await migrator.MigrateAsync(previous);
        Assert.True(await LifecycleValuesStillPresent());
        Assert.Equal(HealthStatus.Unhealthy, (await check.CheckHealthAsync(new())).Status);
    }

    [Fact, Trait("Category", "ControlledBootstrapPostgreSql")]
    public async Task ReconciliationFreezesPriorBaselineRowsAndPreservesTheOriginalSnapshot()
    {
        await using var scope = await PostgresScope.CreateAsync("20261201145736_PinSalvageRunRules");
        await using var db = scope.CreateDbContext();
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO "RemoteFixedBalanceVersions"
                ("Version", "MapId", "Difficulty", "ProtocolVersion", "SnapshotJson", "ContentHash", "IsActive", "CreatedAtUtc")
            VALUES ('pre-release', 'SciFi', 'NORMAL', 'RFB-1', 'original', 'original-hash', true, CURRENT_TIMESTAMP)
            """);
        await db.GetService<IMigrator>().MigrateAsync();
        var stored = await db.RemoteFixedBalanceVersions.AsNoTracking().SingleAsync();
        Assert.True(stored.IsActive && stored.HasBeenActivated);
        Assert.False(stored.IsArchived);
        Assert.Equal(("original", "original-hash"), (stored.SnapshotJson, stored.ContentHash));
        Assert.DoesNotContain("20261207061836_AddMatchConfigurationLifecycle", await db.Database.GetAppliedMigrationsAsync());
    }

    [Fact, Trait("Category", "ControlledBootstrapPostgreSql")]
    public async Task DraftLifecycleUsesSnapshotVersionsAndKeepsArchivedConfigurationsReadable()
    {
        await using var scope = await PostgresScope.CreateAsync();
        await using var db = scope.CreateDbContext();
        var service = new RemoteFixedBalanceAdminService(db, TimeProvider.System, Options.Create(new MatchAuthoritySettings()));
        var admin = Guid.NewGuid();
        const string version = "RELEASE01-DRAFT";
        var json = RemoteFixedBalanceTests.ValidSnapshot;
        var created = await service.CreateVersionAsync(admin, new()
            { Version = version, MapId = "SciFi", Difficulty = "NORMAL", SnapshotJson = json }, default);
        Assert.True(created.IsSuccess, created.Message);
        var originalHash = created.Data!.ContentHash;
        var edited = await service.EditDraftAsync(admin, version, new()
            { ExpectedContentHash = originalHash, SnapshotJson = json + "\n" }, default);
        Assert.True(edited.IsSuccess, edited.Message);
        var afterHash = edited.Data!.ContentHash;
        Assert.NotEqual(originalHash, afterHash);
        Assert.False((await service.DeleteDraftAsync(admin, version, new() { ExpectedContentHash = originalHash }, default)).IsSuccess);
        Assert.True((await service.ActivateVersionAsync(admin, version, new()
            { Reason = "Publish fixture", ExpectedContentHash = afterHash }, default)).IsSuccess);
        Assert.False((await service.DeleteDraftAsync(admin, version, new() { ExpectedContentHash = afterHash }, default)).IsSuccess);
        Assert.True((await service.DeactivateVersionAsync(admin, version, new()
            { ExpectedActiveVersion = version, Reason = "Deactivate fixture" }, default)).IsSuccess);
        Assert.True((await service.ArchiveVersionAsync(admin, version, new() { Reason = "Archive fixture" }, default)).IsSuccess);
        Assert.False((await service.ActivateVersionAsync(admin, version, new() { Reason = "Try reactivation" }, default)).IsSuccess);
        Assert.Empty((await service.GetVersionsAsync(new RemoteFixedVersionsQuery(), default)).Data!.Items);
        var retained = Assert.Single((await service.GetVersionsAsync(new() { IncludeArchived = true }, default)).Data!.Items);
        Assert.True(retained.HasBeenActivated && retained.IsArchived);
        var details = (await service.GetVersionAsync(version, default)).Data!;
        Assert.Equal(json + "\n", details.SnapshotJson);
        Assert.Equal(afterHash, details.ContentHash);
    }
}
