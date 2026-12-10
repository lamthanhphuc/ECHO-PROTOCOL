using EchoProtocol.Api.Common;
using EchoProtocol.Api.Configurations;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.DTOs.Admin;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace EchoProtocol.Api.Tests;

public sealed class RemoteFixedBalanceAdminTests
{
    [Theory]
    [InlineData("SciFi")]
    [InlineData("Scene_A")]
    [InlineData("Scene_B")]
    [InlineData(MatchContentCatalog.SalvageMap)]
    public async Task DraftEditsAndDeletesAreBlockedAfterActivation(string map)
    {
        await using var h = await Harness.CreateAsync();
        var admin = Guid.NewGuid();
        var rules = SalvageRunRules.Day30Defaults();
        var original = map == MatchContentCatalog.SalvageMap ? rules.Serialize() : RemoteFixedBalanceTests.ValidSnapshot;
        if (map == "Scene_B")
        {
            original = original.Replace("RFB-1", "RFB-2").TrimEnd()[..^1] +
                ",\"gameplay\":[],\"content\":{\"gameVersion\":\"0.1.1\",\"mode\":\"PURGE\",\"monster\":\"LIZARD\",\"route\":\"SCENE_B_AUTHORED\"}}";
        }
        var edited = map == MatchContentCatalog.SalvageMap
            ? new SalvageRunRules { DaySeconds = rules.DaySeconds + 60 }.Serialize() :
            original.Replace("\"maxHealth\": 100", "\"maxHealth\": 110");
        var draft = (await h.Service.CreateVersionAsync(admin, Request("PUBLISH", map, json: original), default)).Data!;
        Assert.False(draft.HasBeenActivated);

        var save = await h.Service.EditDraftAsync(admin, draft.Version,
            new() { ExpectedContentHash = draft.ContentHash, SnapshotJson = edited }, default);
        Assert.True(save.IsSuccess, save.Message);
        var hash = save.Data!.ContentHash;
        Assert.NotEqual(draft.ContentHash, hash);
        Assert.Equal(ErrorCodes.Conflict, (await h.Service.DeleteDraftAsync(admin, draft.Version,
            new() { ExpectedContentHash = draft.ContentHash }, default)).ErrorCode);

        var disposable = (await h.Service.CreateVersionAsync(admin, Request("DISCARD", map, json: original), default)).Data!;
        Assert.True((await h.Service.DeleteDraftAsync(admin, disposable.Version,
            new() { ExpectedContentHash = disposable.ContentHash }, default)).IsSuccess);
        Assert.Equal(ErrorCodes.NotFound, (await h.Service.GetVersionAsync(disposable.Version, default)).ErrorCode);

        Assert.True((await h.Service.ActivateVersionAsync(admin, draft.Version,
            new() { Reason = "Publish for test", ExpectedContentHash = hash }, default)).IsSuccess);
        Assert.True((await h.Service.DeactivateVersionAsync(admin, draft.Version,
            new() { Reason = "Retire", ExpectedActiveVersion = draft.Version }, default)).IsSuccess);
        Assert.Equal(ErrorCodes.Conflict, (await h.Service.EditDraftAsync(admin, draft.Version,
            new() { ExpectedContentHash = hash, SnapshotJson = original }, default)).ErrorCode);
        Assert.Equal(ErrorCodes.Conflict, (await h.Service.DeleteDraftAsync(admin, draft.Version,
            new() { ExpectedContentHash = hash }, default)).ErrorCode);
    }

    [Theory]
    [InlineData("SciFi")]
    [InlineData("Scene_A")]
    [InlineData("Scene_B")]
    [InlineData(MatchContentCatalog.SalvageMap)]
    public async Task PublishAndRollbackKeepTheVersionUsedByExistingMatches(string map)
    {
        await using var h = await Harness.CreateAsync();
        var admin = Guid.NewGuid();
        bool salvage = MatchContentCatalog.IsSalvage(map);
        var originalJson = salvage ? SalvageRunRules.Day30Defaults().Serialize() : RemoteFixedBalanceTests.ValidSnapshot;
        if (map == "Scene_B")
            originalJson = originalJson.Replace("RFB-1", "RFB-2").TrimEnd()[..^1] +
                ",\"gameplay\":[],\"content\":{\"gameVersion\":\"0.1.1\",\"mode\":\"PURGE\",\"monster\":\"LIZARD\",\"route\":\"SCENE_B_AUTHORED\"}}";
        var replacementJson = salvage ? new SalvageRunRules { DaySeconds = 660 }.Serialize()
            : originalJson.Replace("\"maxHealth\": 100", "\"maxHealth\": 110");
        var created = await h.Service.CreateVersionAsync(admin, Request("ORIGINAL", map, json: originalJson), default);
        Assert.True(created.IsSuccess, created.Message);
        var original = created.Data!;
        Assert.True((await h.Service.ActivateVersionAsync(admin, original.Version,
            new() { Reason = "Original rules" }, default)).IsSuccess);

        var host = Guid.NewGuid();
        var matchId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        h.Db.Users.Add(new() { Id = host, Username = "old-host", Email = "old@example.test" });
        h.Db.MatchAuthorityBindings.Add(new()
        {
            MatchId = matchId, HostUserId = host, MaxPlayers = 2, Status = Enums.MatchAuthorityStatus.InMatch,
            MapId = map, Difficulty = "NORMAL", CreatedAtUtc = now, UpdatedAtUtc = now, LeaseExpiresAtUtc = now.AddMinutes(5),
            ResolutionMode = salvage ? null : "FIXED", BalanceSource = salvage ? null : "REMOTE_FIXED",
            BalanceProtocolVersion = salvage ? null : original.ProtocolVersion,
            BalanceVersion = salvage ? null : original.Version, BalanceHash = salvage ? null : original.ContentHash,
            SalvageRulesVersion = salvage ? original.Version : null
        });
        const string checkpoint = "{\"cycle\":5}";
        if (salvage)
            h.Db.SalvageCheckpoints.Add(new() { MatchId = matchId, OwnerId = host, Revision = 5, StateJson = checkpoint, SavedAtUtc = now });
        await h.Db.SaveChangesAsync();

        var invalid = await h.Service.PublishRevisionAsync(admin, original.Version,
            new() { ExpectedContentHash = original.ContentHash, SnapshotJson = salvage ? "{\"daySeconds\":0}" : "{}" }, default);
        Assert.False(invalid.IsSuccess);
        Assert.True((await h.Service.GetVersionAsync(original.Version, default)).Data!.IsActive);

        var published = await h.Service.PublishRevisionAsync(admin, original.Version,
            new() { ExpectedContentHash = original.ContentHash, SnapshotJson = replacementJson }, default);
        Assert.True(published.IsSuccess, published.Message);
        var revision = published.Data!;
        Assert.NotEqual(original.Version, revision.Version);
        Assert.True(revision.IsActive);
        Assert.True(revision.CanRollback);
        Assert.Equal(original.Version, revision.PreviousActiveVersion);
        var stale = await h.Service.PublishRevisionAsync(admin, original.Version,
            new() { ExpectedContentHash = original.ContentHash, SnapshotJson = replacementJson }, default);
        Assert.Equal(ErrorCodes.Conflict, stale.ErrorCode);

        var hidden = await h.Service.ArchiveVersionAsync(admin, original.Version,
            new() { ExpectedActiveVersion = revision.Version, ExpectedContentHash = original.ContentHash, Reason = "Hide" }, default);
        Assert.True(hidden.IsSuccess, hidden.Message);
        Assert.Equal(revision.Version, hidden.Data!.ActiveVersion);
        Assert.DoesNotContain((await h.Service.GetVersionsAsync(new() { MapId = map }, default)).Data!.Items,
            item => item.Version == original.Version);
        var hiddenOriginal = (await h.Service.GetVersionAsync(original.Version, default)).Data!;
        Assert.True(hiddenOriginal.IsArchived);
        Assert.Equal(original.SnapshotJson, hiddenOriginal.SnapshotJson);
        Assert.Equal(original.ContentHash, hiddenOriginal.ContentHash);

        var rollback = await h.Service.RollbackVersionAsync(admin, revision.Version,
            new() { ExpectedContentHash = revision.ContentHash, ExpectedPreviousVersion = original.Version }, default);
        Assert.True(rollback.IsSuccess, rollback.Message);
        Assert.Equal(original.Version, rollback.Data!.ActiveVersion);
        var restored = (await h.Service.GetVersionAsync(original.Version, default)).Data!;
        Assert.True(restored.IsActive);
        Assert.False(restored.IsArchived);
        var running = await h.Db.MatchAuthorityBindings.AsNoTracking().SingleAsync();
        Assert.Equal(original.Version, salvage ? running.SalvageRulesVersion : running.BalanceVersion);
        if (salvage)
            Assert.Equal(checkpoint, (await h.Db.SalvageCheckpoints.AsNoTracking().SingleAsync()).StateJson);
        else
            Assert.Equal(original.ContentHash, running.BalanceHash);
    }

    [Fact]
    public async Task RollingBackTheFirstActivationRestoresGameDefaults()
    {
        await using var h = await Harness.CreateAsync();
        var admin = Guid.NewGuid();
        var original = (await h.Service.CreateVersionAsync(admin, Request("FIRST", "SciFi"), default)).Data!;
        Assert.True((await h.Service.ActivateVersionAsync(admin, original.Version, new() { Reason = "First activation" }, default)).IsSuccess);

        var rollback = await h.Service.RollbackVersionAsync(admin, original.Version,
            new() { ExpectedContentHash = original.ContentHash }, default);
        Assert.True(rollback.IsSuccess, rollback.Message);
        Assert.Null(rollback.Data!.ActiveVersion);
        Assert.False((await h.Service.GetVersionAsync(original.Version, default)).Data!.IsActive);
    }

    [Fact]
    public async Task ArchivingSalvageKeepsTheRulesForExistingCheckpoints()
    {
        await using var h = await Harness.CreateAsync();
        var admin = Guid.NewGuid();
        var map = MatchContentCatalog.SalvageMap;
        const string version = "PINNED-RULES";
        var snapshot = (await h.Service.CreateVersionAsync(admin,
            Request(version, map, json: SalvageRunRules.Day30Defaults().Serialize()), default)).Data!;
        Assert.True((await h.Service.ActivateVersionAsync(admin, version, new() { Reason = "Publish rules" }, default)).IsSuccess);

        var host = Guid.NewGuid();
        var match = Guid.NewGuid();
        var now = DateTime.UtcNow;
        h.Db.Users.Add(new() { Id = host, Username = "salvage-host", Email = "salvage@example.test" });
        h.Db.MatchAuthorityBindings.Add(new()
        {
            MatchId = match, HostUserId = host, MaxPlayers = 2, Status = Enums.MatchAuthorityStatus.InMatch,
            MapId = map, Difficulty = "NORMAL", SalvageRulesVersion = version, CreatedAtUtc = now,
            UpdatedAtUtc = now, LeaseExpiresAtUtc = now.AddMinutes(1)
        });
        h.Db.SalvageCheckpoints.Add(new()
        {
            MatchId = match, OwnerId = host, Revision = 3, StateJson = "{\"cycle\":2}", SavedAtUtc = now
        });
        await h.Db.SaveChangesAsync();

        var archive = await h.Service.ArchiveVersionAsync(admin, version,
            new() { Reason = "Archive used rules", ExpectedActiveVersion = version }, default);
        Assert.True(archive.IsSuccess, archive.Message);
        Assert.Null(archive.Data!.ActiveVersion);
        Assert.Empty((await h.Service.GetVersionsAsync(new() { MapId = map }, default)).Data!.Items);
        var archived = Assert.Single((await h.Service.GetVersionsAsync(new() { MapId = map, IncludeArchived = true }, default)).Data!.Items);
        Assert.True(archived.IsArchived);
        Assert.Equal(snapshot.ContentHash, archived.ContentHash);
        Assert.Equal(snapshot.SnapshotJson, (await h.Service.GetVersionAsync(version, default)).Data!.SnapshotJson);
        Assert.Equal(version, (await h.Db.MatchAuthorityBindings.AsNoTracking().SingleAsync()).SalvageRulesVersion);
        Assert.Equal("{\"cycle\":2}", (await h.Db.SalvageCheckpoints.AsNoTracking().SingleAsync()).StateJson);

        Assert.True((await h.Service.ActivateVersionAsync(admin, version, new() { Reason = "Roll back", RestoreArchived = true }, default)).IsSuccess);
        var active = Assert.Single((await h.Service.GetVersionsAsync(new() { MapId = map, ActiveOnly = true }, default)).Data!.Items);
        Assert.False(active.IsArchived);
        Assert.Equal(snapshot.ContentHash, active.ContentHash);
    }

    [Fact]
    public async Task SalvageRulesHaveIndependentActivationAndCanRollBack()
    {
        await using var h = await Harness.CreateAsync();
        var user = Guid.NewGuid();
        foreach (var version in new[] { "SALVAGE-A", "SALVAGE-B" })
        {
            var created = await h.Service.CreateVersionAsync(user, new()
            {
                Version = version, MapId = MatchContentCatalog.SalvageMap, Difficulty = "NORMAL",
                SnapshotJson = new SalvageRunRules().Serialize()
            }, default);
            Assert.True(created.IsSuccess);
            Assert.False(created.Data!.IsActive);
        }
        Assert.True((await h.Service.ActivateVersionAsync(user, "SALVAGE-A", new() { Reason = "First rules" }, default)).IsSuccess);
        Assert.True((await h.Service.ActivateVersionAsync(user, "SALVAGE-B",
            new() { Reason = "Change rules", ExpectedActiveVersion = "SALVAGE-A" }, default)).IsSuccess);
        Assert.True((await h.Service.ActivateVersionAsync(user, "SALVAGE-A",
            new() { Reason = "Rollback", ExpectedActiveVersion = "SALVAGE-B" }, default)).IsSuccess);
        var active = await h.Service.GetVersionsAsync(new() { MapId = MatchContentCatalog.SalvageMap, ActiveOnly = true }, default);
        Assert.Equal("SALVAGE-A", Assert.Single(active.Data!.Items).Version);
        Assert.Empty((await h.Service.GetVersionsAsync(new(), default)).Data!.Items);
    }

    [Fact] public async Task CreateValidVersionStartsInactive()
    {
        await using var h = await Harness.CreateAsync();
        var result = await h.Create("RFB-001");
        Assert.True(result.IsSuccess); Assert.False(result.Data!.IsActive);
        Assert.Equal("CREATE", (await h.Db.RemoteFixedBalanceAuditEntries.SingleAsync()).Action);
    }

    [Fact] public async Task CreateComputesCorrectHash()
    {
        await using var h = await Harness.CreateAsync();
        var adminId = Guid.NewGuid();
        Assert.True((await h.Service.CreateVersionAsync(adminId, Request("RFB-001"), default)).IsSuccess);
        Assert.True((await h.Service.ActivateVersionAsync(adminId, "RFB-001", new()
        {
            ExpectedActiveVersion = string.Empty,
            Reason = "Initial approved version"
        }, default)).IsSuccess);

        var created = await h.Service.CreateVersionAsync(adminId, Request("RFB-002"), default);

        Assert.True(created.IsSuccess, created.Message);
        h.Db.ChangeTracker.Clear();
        var draft = await h.Db.RemoteFixedBalanceVersions.AsNoTracking()
            .SingleAsync(item => item.Version == "RFB-002");
        Assert.True(RemoteFixedBalanceContract.IsValidSnapshot(draft.SnapshotJson, draft.MapId));
        Assert.Equal(RemoteFixedBalanceContract.ComputeHash(draft.SnapshotJson), draft.ContentHash);
        Assert.False(draft.IsActive);
        Assert.Equal("RFB-001", await h.Db.RemoteFixedBalanceVersions.AsNoTracking()
            .Where(item => item.IsActive).Select(item => item.Version).SingleAsync());
    }

    [Fact] public async Task RejectInvalidSnapshot()
    {
        await using var h = await Harness.CreateAsync();
        var result = await h.Create("RFB-001", "{}");
        Assert.Equal(ErrorCodes.ValidationError, result.ErrorCode);
    }

    [Fact]
    public async Task InvalidDraftCannotReplaceActiveVersion()
    {
        await using var h = await Harness.CreateAsync();
        var adminId = Guid.NewGuid();
        var created = await h.Service.CreateVersionAsync(
            adminId, Request("RFB-001"), default);
        Assert.True(created.IsSuccess, created.Message);

        var activated = await h.Service.ActivateVersionAsync(
            adminId,
            "RFB-001",
            new ChangeRemoteFixedActivationRequest
            {
                ExpectedActiveVersion = string.Empty,
                Reason = "Initial approved version"
            },
            default);
        Assert.True(activated.IsSuccess, activated.Message);

        var invalidDraft = await h.Service.CreateVersionAsync(
            adminId, Request("RFB-002", json: "{}"), default);
        Assert.False(invalidDraft.IsSuccess);
        Assert.Equal(ErrorCodes.ValidationError, invalidDraft.ErrorCode);

        h.Db.ChangeTracker.Clear();
        var active = await h.Db.RemoteFixedBalanceVersions
            .SingleAsync(item => item.IsActive);
        Assert.Equal("RFB-001", active.Version);
        Assert.Equal(2, await h.Db.RemoteFixedBalanceAuditEntries.CountAsync());
        var activationAudit = await h.Db.RemoteFixedBalanceAuditEntries
            .SingleAsync(item => item.Action == "ACTIVATE");
        Assert.Equal(adminId, activationAudit.AdminUserId);
        Assert.Equal("Initial approved version", activationAudit.Reason);
    }

    [Fact]
    public async Task PreviouslyValidDraftCannotActivateAfterGameVersionIsRemovedFromAllowlist()
    {
        var settings = new MatchAuthoritySettings
        {
            EnableRemoteFixed = true,
            RemoteFixedGameVersions = ["0.1.0"]
        };
        await using var h = await Harness.CreateAsync(settings);
        var adminId = Guid.NewGuid();

        Assert.True((await h.Service.CreateVersionAsync(adminId, Request("RFB-001"), default)).IsSuccess);
        Assert.True((await h.Service.ActivateVersionAsync(adminId, "RFB-001", new()
        {
            ExpectedActiveVersion = string.Empty,
            Reason = "Initial approved version"
        }, default)).IsSuccess);

        var versionedSnapshot = RemoteFixedBalanceTests.ValidSnapshot.Replace("RFB-1", "RFB-2").TrimEnd();
        versionedSnapshot = versionedSnapshot[..^1] +
            ",\"gameplay\":[],\"content\":{\"gameVersion\":\"0.1.0\",\"mode\":\"EXPEDITION\",\"monster\":\"STALKER\",\"route\":\"DEFAULT_ROUTE\"}}";
        var draft = await h.Service.CreateVersionAsync(adminId,
            Request("RFB-002", json: versionedSnapshot), default);
        Assert.True(draft.IsSuccess, draft.Message);
        var auditCountBeforeRevalidation = await h.Db.RemoteFixedBalanceAuditEntries.CountAsync();

        settings.RemoteFixedGameVersions = ["0.1.1"];
        var activation = await h.Service.ActivateVersionAsync(adminId, "RFB-002", new()
        {
            ExpectedActiveVersion = "RFB-001",
            Reason = "Compatibility was withdrawn"
        }, default);

        Assert.False(activation.IsSuccess);
        Assert.Equal(ErrorCodes.ValidationError, activation.ErrorCode);
        h.Db.ChangeTracker.Clear();
        Assert.Equal("RFB-001", await h.Db.RemoteFixedBalanceVersions
            .Where(item => item.IsActive)
            .Select(item => item.Version)
            .SingleAsync());
        Assert.False((await h.Db.RemoteFixedBalanceVersions
            .SingleAsync(item => item.Version == "RFB-002")).IsActive);
        Assert.Equal(auditCountBeforeRevalidation,
            await h.Db.RemoteFixedBalanceAuditEntries.CountAsync());
    }

    [Fact] public async Task RejectUnknownMap()
    {
        await using var h = await Harness.CreateAsync();
        var result = await h.Service.CreateVersionAsync(Guid.NewGuid(), Request("RFB-001", "Unknown"), default);
        Assert.Equal(ErrorCodes.ValidationError, result.ErrorCode);
    }

    [Fact] public async Task RejectDuplicateVersion()
    {
        await using var h = await Harness.CreateAsync(); await h.Create("RFB-001");
        Assert.Equal(ErrorCodes.Conflict, (await h.Create("RFB-001")).ErrorCode);
    }

    [Fact] public async Task ListFiltersByMapAndDifficulty()
    {
        await using var h = await Harness.CreateAsync(); await h.Create("A");
        await h.Service.CreateVersionAsync(Guid.NewGuid(), Request("B", "Scene_A", "HARD"), default);
        var result = await h.Service.GetVersionsAsync(new() { MapId = "SciFi", Difficulty = "NORMAL" }, default);
        Assert.Equal("A", Assert.Single(result.Data!.Items).Version);
    }

    [Fact] public async Task ListPaginationIsDeterministic()
    {
        await using var h = await Harness.CreateAsync(); await h.Create("B"); await h.Create("A");
        var first = await h.Service.GetVersionsAsync(new() { Page = 1, PageSize = 1 }, default);
        var second = await h.Service.GetVersionsAsync(new() { Page = 2, PageSize = 1 }, default);
        Assert.Equal(["A", "B"], new[] { first.Data!.Items[0].Version, second.Data!.Items[0].Version });
    }

    [Fact] public async Task VersionDetailPreservesExactSnapshot()
    {
        await using var h = await Harness.CreateAsync(); await h.Create("RFB-001");
        Assert.Equal(RemoteFixedBalanceTests.ValidSnapshot, (await h.Service.GetVersionAsync("RFB-001", default)).Data!.SnapshotJson);
    }

    [Fact]
    public async Task DetailFindsActiveVersionBeyondFirstHundred()
    {
        await using var h = await Harness.CreateAsync();
        var snapshot = RemoteFixedBalanceTests.ValidSnapshot;
        var hash = RemoteFixedBalanceContract.ComputeHash(snapshot);
        var now = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        for (var i = 0; i < 101; i++)
            h.Db.RemoteFixedBalanceVersions.Add(new RemoteFixedBalanceVersion
            {
                Version = $"RFB-{i:000}", MapId = "SciFi", Difficulty = "NORMAL",
                ProtocolVersion = RemoteFixedBalanceContract.ProtocolVersion,
                SnapshotJson = snapshot, ContentHash = hash, IsActive = i == 0,
                CreatedAtUtc = now.AddMinutes(i)
            });
        await h.Db.SaveChangesAsync();

        var page = await h.Service.GetVersionsAsync(new()
        { MapId = "SciFi", Difficulty = "NORMAL", Page = 1, PageSize = 100 }, default);
        Assert.True(page.IsSuccess);
        Assert.DoesNotContain(page.Data!.Items, item => item.IsActive);
        var detail = await h.Service.GetVersionAsync("RFB-100", default);
        Assert.True(detail.IsSuccess);
        Assert.Equal("RFB-000", detail.Data!.ActiveVersion);
    }

    [Fact]
    public async Task PaginationOverflowIsRejected()
    {
        await using var h = await Harness.CreateAsync();
        var result = await h.Service.GetVersionsAsync(new() { Page = int.MaxValue, PageSize = 100 }, default);
        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCodes.ValidationError, result.ErrorCode);
    }

    private static CreateRemoteFixedVersionRequest Request(string version, string map = "SciFi", string difficulty = "NORMAL", string? json = null) =>
        new() { Version = version, MapId = map, Difficulty = difficulty, SnapshotJson = json ?? RemoteFixedBalanceTests.ValidSnapshot };

    private sealed class Harness : IAsyncDisposable
    {
        private readonly SqliteConnection connection;
        private Harness(
            SqliteConnection connection,
            AppDbContext db,
            MatchAuthoritySettings settings)
        {
            this.connection = connection; Db = db;
            Settings = settings;
            Service = new(db, TimeProvider.System, Options.Create(settings));
        }
        public AppDbContext Db { get; }
        public MatchAuthoritySettings Settings { get; }
        public RemoteFixedBalanceAdminService Service { get; }
        public Task<ServiceResult<RemoteFixedVersionDetailResponse>> Create(string version, string? json = null) =>
            Service.CreateVersionAsync(Guid.NewGuid(), Request(version, json: json), default);
        public static async Task<Harness> CreateAsync(MatchAuthoritySettings? settings = null)
        {
            var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
            var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
            await db.Database.EnsureCreatedAsync();
            return new(connection, db, settings ?? new MatchAuthoritySettings());
        }
        public async ValueTask DisposeAsync() { await Db.DisposeAsync(); await connection.DisposeAsync(); }
    }
}
