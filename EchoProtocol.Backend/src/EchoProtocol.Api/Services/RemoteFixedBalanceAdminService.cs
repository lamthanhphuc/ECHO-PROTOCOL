using System.Text.RegularExpressions;
using EchoProtocol.Api.Common;
using EchoProtocol.Api.Configurations;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.DTOs.Admin;
using EchoProtocol.Api.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace EchoProtocol.Api.Services;

public sealed partial class RemoteFixedBalanceAdminService(
    AppDbContext db,
    TimeProvider timeProvider,
    IOptions<MatchAuthoritySettings> settings)
{
    private static readonly string[] Maps = MatchContentCatalog.Entries.Select(x => x.Map).ToArray();
    private static readonly string[] Difficulties = MatchContentCatalog.Difficulties;

    public async Task<ServiceResult<AdminPagedResponse<RemoteFixedVersionResponse>>> GetVersionsAsync(
        RemoteFixedVersionsQuery query, CancellationToken ct)
    {
        var pagination = ValidateQuery(query, out var map, out var difficulty);
        if (pagination != null) return ServiceResult<AdminPagedResponse<RemoteFixedVersionResponse>>.Failure(pagination, ErrorCodes.ValidationError);

        var versions = db.RemoteFixedBalanceVersions.AsNoTracking();
        if (!query.IncludeArchived) versions = versions.Where(x => !x.IsArchived);
        if (query.ActiveOnly) versions = versions.Where(x => x.IsActive);
        versions = map != null ? versions.Where(x => x.MapId == map)
            : versions.Where(x => x.MapId != MatchContentCatalog.SalvageMap);
        if (difficulty != null) versions = versions.Where(x => x.Difficulty == difficulty);
        return ServiceResult<AdminPagedResponse<RemoteFixedVersionResponse>>.Success(
            await PageAsync(versions.OrderByDescending(x => x.CreatedAtUtc).ThenBy(x => x.Version)
                .Select(x => ToResponse(x)), query, ct));
    }

    public async Task<ServiceResult<RemoteFixedVersionDetailResponse>> GetVersionAsync(string version, CancellationToken ct)
    {
        var item = await db.RemoteFixedBalanceVersions.AsNoTracking().SingleOrDefaultAsync(x => x.Version == version, ct);
        return item == null
            ? ServiceResult<RemoteFixedVersionDetailResponse>.Failure("Remote Fixed version not found.", ErrorCodes.NotFound)
            : ServiceResult<RemoteFixedVersionDetailResponse>.Success(await ToDetailAsync(item, ct));
    }

    public async Task<ServiceResult<RemoteFixedVersionDetailResponse>> CreateVersionAsync(
        Guid adminUserId, CreateRemoteFixedVersionRequest request, CancellationToken ct)
    {
        var version = request.Version.Trim();
        if (string.Equals(version, "DEFAULT", StringComparison.OrdinalIgnoreCase)
            || string.Equals(version, SalvageRunRules.Day30Version, StringComparison.OrdinalIgnoreCase))
            return Invalid<RemoteFixedVersionDetailResponse>("Default là cấu hình có sẵn trong Unity.");
        var map = request.MapId.Trim();
        var difficulty = request.Difficulty.Trim().ToUpperInvariant();
        var salvage = MatchContentCatalog.IsSalvage(map);
        if (version.Length is < 1 or > 80 || !VersionPattern().IsMatch(version))
            return Invalid<RemoteFixedVersionDetailResponse>("Version must start with a letter or digit and contain only letters, digits, '.', '_' or '-'.");
        if (!Maps.Contains(map) && !salvage) return Invalid<RemoteFixedVersionDetailResponse>("Unsupported map.");
        if (!Difficulties.Contains(difficulty)) return Invalid<RemoteFixedVersionDetailResponse>("Unsupported difficulty.");
        var snapshot = ValidateDraftSnapshot(map, request.SnapshotJson, out var error);
        if ((salvage && difficulty != "NORMAL") || snapshot == null)
            return Invalid<RemoteFixedVersionDetailResponse>(error ?? "Salvage requires NORMAL difficulty.");

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await db.RemoteFixedBalanceVersions.AnyAsync(x => x.Version == version, ct))
            return Conflict<RemoteFixedVersionDetailResponse>("Version already exists.");

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var item = new RemoteFixedBalanceVersion
        {
            Version = version, MapId = map, Difficulty = difficulty,
            ProtocolVersion = salvage ? SalvageRunRules.Protocol : RemoteFixedBalanceContract.ProtocolVersion,
            SnapshotJson = snapshot,
            ContentHash = RemoteFixedBalanceContract.ComputeHash(snapshot),
            IsActive = false, CreatedAtUtc = now
        };
        db.RemoteFixedBalanceVersions.Add(item);
        db.RemoteFixedBalanceAuditEntries.Add(Audit("CREATE", item, adminUserId, null, item.Version, "Version created", now));
        try
        {
            await db.SaveChangesAsync(ct);
            var detail = await ToDetailAsync(item, ct);
            await transaction.CommitAsync(ct);
            return ServiceResult<RemoteFixedVersionDetailResponse>.Success(detail, "Version created inactive.");
        }
        catch (DbUpdateException exception) when (
            exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Conflict<RemoteFixedVersionDetailResponse>("Version already exists.");
        }
    }

    public Task<ServiceResult<RemoteFixedActivationResponse>> ActivateVersionAsync(
        Guid adminUserId, string version, ChangeRemoteFixedActivationRequest request, CancellationToken ct) =>
        ChangeActivationAsync(adminUserId, version, request, true, ct);

    public Task<ServiceResult<RemoteFixedActivationResponse>> DeactivateVersionAsync(
        Guid adminUserId, string version, ChangeRemoteFixedActivationRequest request, CancellationToken ct) =>
        ChangeActivationAsync(adminUserId, version, request, false, ct);

    public Task<ServiceResult<RemoteFixedVersionDetailResponse>> EditDraftAsync(Guid adminUserId,
        string version, UpdateRemoteFixedDraftRequest request, CancellationToken ct) =>
        ChangeLifecycleAsync(adminUserId, version, request.ExpectedContentHash, "Draft updated", "EDIT", request.SnapshotJson, ct);

    public Task<ServiceResult<RemoteFixedVersionDetailResponse>> DeleteDraftAsync(Guid adminUserId,
        string version, RemoteFixedDraftRequest request, CancellationToken ct) =>
        ChangeLifecycleAsync(adminUserId, version, request.ExpectedContentHash, "Draft deleted", "DELETE", null, ct);

    public Task<ServiceResult<RemoteFixedVersionDetailResponse>> ArchiveAsync(Guid adminUserId,
        string version, ChangeRemoteFixedActivationRequest request, CancellationToken ct) =>
        ChangeLifecycleAsync(adminUserId, version, request.ExpectedContentHash, request.Reason, "ARCHIVE", null, ct);

    private async Task<ServiceResult<RemoteFixedVersionDetailResponse>> ChangeLifecycleAsync(Guid adminUserId,
        string version, string? expectedHash, string reason, string action, string? snapshot, CancellationToken ct)
    {
        reason = reason.Trim();
        if (reason.Length is < 1 or > 500)
            return Invalid<RemoteFixedVersionDetailResponse>("Reason is required and must not exceed 500 characters.");

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var target = await FindForChangeAsync(version, ct);
        if (target == null)
            return ServiceResult<RemoteFixedVersionDetailResponse>.Failure("Remote Fixed version not found.", ErrorCodes.NotFound);
        if ((action != "ARCHIVE" || expectedHash is { Length: > 0 }) && expectedHash != target.ContentHash)
            return Conflict<RemoteFixedVersionDetailResponse>("Snapshot changed. Refresh and try again.");
        if (action == "ARCHIVE")
        {
            if (target.IsActive || !target.HasBeenActivated)
                return Conflict<RemoteFixedVersionDetailResponse>("Only an inactive published version can be archived.");
            if (target.IsArchived)
                return ServiceResult<RemoteFixedVersionDetailResponse>.Success(await ToDetailAsync(target, ct));
            target.IsArchived = true;
        }
        else
        {
            if (target.IsActive || target.HasBeenActivated || target.IsArchived ||
                await db.MatchAuthorityBindings.AnyAsync(x =>
                    x.BalanceVersion == target.Version || x.SalvageRulesVersion == target.Version, ct))
                return Conflict<RemoteFixedVersionDetailResponse>("The configuration is published or pinned.");
            if (action == "DELETE") db.RemoteFixedBalanceVersions.Remove(target);
            else
            {
                var replacement = ValidateDraftSnapshot(target.MapId, snapshot, out var error);
                if (replacement == null) return Invalid<RemoteFixedVersionDetailResponse>(error!);
                target.SnapshotJson = replacement;
                target.ContentHash = RemoteFixedBalanceContract.ComputeHash(replacement);
            }
        }

        db.RemoteFixedBalanceAuditEntries.Add(Audit(action, target, adminUserId, target.Version,
            action == "DELETE" ? null : target.Version, reason, timeProvider.GetUtcNow().UtcDateTime));
        try
        {
            await db.SaveChangesAsync(ct);
            var detail = await ToDetailAsync(target, ct);
            await transaction.CommitAsync(ct);
            return ServiceResult<RemoteFixedVersionDetailResponse>.Success(detail);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException pg &&
            (pg.SqlState == PostgresErrorCodes.ForeignKeyViolation || pg.MessageText == "REMOTE_FIXED_VERSION_IMMUTABLE"))
        {
            return Conflict<RemoteFixedVersionDetailResponse>("The configuration became immutable. Refresh and try again.");
        }
    }

    public async Task<ServiceResult<AdminPagedResponse<RemoteFixedAuditResponse>>> GetHistoryAsync(
        RemoteFixedVersionsQuery query, CancellationToken ct)
    {
        var pagination = ValidateQuery(query, out var map, out var difficulty);
        if (pagination != null) return ServiceResult<AdminPagedResponse<RemoteFixedAuditResponse>>.Failure(pagination, ErrorCodes.ValidationError);
        var history = db.RemoteFixedBalanceAuditEntries.AsNoTracking();
        history = map != null ? history.Where(x => x.MapId == map)
            : history.Where(x => x.MapId != MatchContentCatalog.SalvageMap);
        if (difficulty != null) history = history.Where(x => x.Difficulty == difficulty);
        return ServiceResult<AdminPagedResponse<RemoteFixedAuditResponse>>.Success(
            await PageAsync(history.OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.Id)
                .Select(x => new RemoteFixedAuditResponse
                {
                    Id = x.Id, Action = x.Action, MapId = x.MapId, Difficulty = x.Difficulty,
                    PreviousVersion = x.PreviousVersion, TargetVersion = x.TargetVersion,
                    AdminUserId = x.AdminUserId, Reason = x.Reason, CreatedAtUtc = x.CreatedAtUtc
                }), query, ct));
    }

    public ServiceResult<RemoteFixedStatusResponse> GetStatus() =>
        ServiceResult<RemoteFixedStatusResponse>.Success(new()
        {
            RemoteFixedEnabled = settings.Value.EnableRemoteFixed,
            GameplayTestEnabled = settings.Value.EnableRemoteFixedGameplayTest,
            MatchDataPolicy = RemoteFixedBalanceContract.Standard,
            ProtocolVersion = RemoteFixedBalanceContract.ProtocolVersion,
            SupportedMaps = Maps
        });

    private async Task<ServiceResult<RemoteFixedActivationResponse>> ChangeActivationAsync(
        Guid adminUserId, string version, ChangeRemoteFixedActivationRequest request, bool activate, CancellationToken ct)
    {
        var reason = request.Reason.Trim();
        if (reason.Length is < 1 or > 500) return Invalid<RemoteFixedActivationResponse>("Reason is required and must not exceed 500 characters.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var target = await FindForChangeAsync(version, ct);
        if (target == null) return ServiceResult<RemoteFixedActivationResponse>.Failure("Remote Fixed version not found.", ErrorCodes.NotFound);
        if (activate && target.IsArchived)
            return Conflict<RemoteFixedActivationResponse>("Archived versions cannot be activated.");
        if (request.ExpectedContentHash is { Length: > 0 } expectedHash && expectedHash != target.ContentHash)
            return Conflict<RemoteFixedActivationResponse>("Snapshot changed. Refresh and try again.");
        var salvage = target.ProtocolVersion == SalvageRunRules.Protocol && MatchContentCatalog.IsSalvage(target.MapId);
        if ((salvage ? SalvageRunRules.Read(target.SnapshotJson) == null
                : !RemoteFixedBalanceContract.IsValidSnapshot(target.SnapshotJson, target.MapId)) ||
            !string.Equals(RemoteFixedBalanceContract.ComputeHash(target.SnapshotJson), target.ContentHash, StringComparison.Ordinal))
            return Invalid<RemoteFixedActivationResponse>("Stored snapshot or hash is invalid.");
        if (activate && !salvage && RemoteFixedBalanceContract.UsesGameplayTuning(target.SnapshotJson) &&
            !settings.Value.EnableRemoteFixedGameplayTest)
            return Invalid<RemoteFixedActivationResponse>("RFB-2 activation requires an enabled gameplay test environment.");
        if (activate && !salvage && RemoteFixedBalanceContract.GameVersion(target.SnapshotJson) is { } build &&
            !settings.Value.RemoteFixedGameVersions.Contains(build))
            return Invalid<RemoteFixedActivationResponse>("Unity build is outside the registered compatibility list.");

        var active = await db.RemoteFixedBalanceVersions.SingleOrDefaultAsync(x =>
            x.MapId == target.MapId && x.Difficulty == target.Difficulty &&
            x.ProtocolVersion == target.ProtocolVersion && x.IsActive, ct);
        var expected = string.IsNullOrWhiteSpace(request.ExpectedActiveVersion) ? null : request.ExpectedActiveVersion.Trim();
        if (!string.Equals(active?.Version, expected, StringComparison.Ordinal))
            return Conflict<RemoteFixedActivationResponse>("Active version changed. Refresh and try again.");

        if (activate && active?.Version == target.Version)
            return ServiceResult<RemoteFixedActivationResponse>.Success(new() { PreviousActiveVersion = target.Version, ActiveVersion = target.Version, Changed = false });
        if (!activate && active?.Version != target.Version)
            return Conflict<RemoteFixedActivationResponse>("Only the active version can be deactivated.");

        var previous = active?.Version;
        if (active != null)
        {
            active.IsActive = false;
            await db.SaveChangesAsync(ct);
        }
        if (activate)
        {
            target.IsActive = true;
            target.HasBeenActivated = true;
            await db.SaveChangesAsync(ct);
        }
        var now = timeProvider.GetUtcNow().UtcDateTime;
        db.RemoteFixedBalanceAuditEntries.Add(Audit(activate ? "ACTIVATE" : "DEACTIVATE", target, adminUserId,
            previous, activate ? target.Version : null, reason, now));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ServiceResult<RemoteFixedActivationResponse>.Success(new()
        {
            PreviousActiveVersion = previous, ActiveVersion = activate ? target.Version : null, Changed = true
        });
    }

    private async Task<RemoteFixedBalanceVersion?> FindForChangeAsync(string version, CancellationToken ct)
    {
        var target = await db.RemoteFixedBalanceVersions.SingleOrDefaultAsync(x => x.Version == version, ct);
        if (target != null && db.Database.IsNpgsql())
        {
            var scope = target.MapId + "\n" + target.Difficulty + "\n" + target.ProtocolVersion;
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({scope}, 0))", ct);
            await db.Entry(target).ReloadAsync(ct);
            if (db.Entry(target).State == EntityState.Detached) return null;
        }
        return target;
    }

    private string? ValidateDraftSnapshot(string map, string? snapshot, out string? error)
    {
        error = "Invalid gameplay balance snapshot for this map.";
        if (MatchContentCatalog.IsSalvage(map))
        {
            var rules = SalvageRunRules.Read(snapshot);
            if (rules == null) return null;
            rules.FixedProgression = true;
            error = null;
            return rules.Serialize();
        }
        if (snapshot == null || !RemoteFixedBalanceContract.IsValidSnapshot(snapshot, map, allowRetiredFields: false))
            return null;
        if (RemoteFixedBalanceContract.GameVersion(snapshot) is { } build && !settings.Value.RemoteFixedGameVersions.Contains(build))
        {
            error = "Unity build is outside the registered compatibility list.";
            return null;
        }
        error = null;
        return snapshot;
    }

    private static string? ValidateQuery(RemoteFixedVersionsQuery query, out string? map, out string? difficulty)
    {
        map = string.IsNullOrWhiteSpace(query.MapId) ? null : query.MapId.Trim();
        difficulty = string.IsNullOrWhiteSpace(query.Difficulty) ? null : query.Difficulty.Trim().ToUpperInvariant();
        if (query.Page < 1 || query.PageSize is < 1 or > 100 ||
            (long)(query.Page - 1) * query.PageSize > int.MaxValue) return "Invalid pagination.";
        if (map != null && !Maps.Contains(map) && !MatchContentCatalog.IsSalvage(map)) return "Unsupported map.";
        if (difficulty != null && !Difficulties.Contains(difficulty)) return "Unsupported difficulty.";
        return null;
    }

    private static async Task<AdminPagedResponse<T>> PageAsync<T>(IQueryable<T> query, AdminPagedQuery page, CancellationToken ct)
    {
        var total = await query.CountAsync(ct);
        return new()
        {
            Items = await query.Skip((page.Page - 1) * page.PageSize).Take(page.PageSize).ToListAsync(ct),
            Page = page.Page, PageSize = page.PageSize, TotalItems = total,
            TotalPages = (int)Math.Ceiling(total / (double)page.PageSize)
        };
    }

    private static RemoteFixedVersionResponse ToResponse(RemoteFixedBalanceVersion x) => new()
    {
        Version = x.Version, MapId = x.MapId, Difficulty = x.Difficulty, ProtocolVersion = x.ProtocolVersion,
        ContentHash = x.ContentHash, IsActive = x.IsActive, CreatedAtUtc = x.CreatedAtUtc,
        HasBeenActivated = x.HasBeenActivated, IsArchived = x.IsArchived
    };

    private async Task<RemoteFixedVersionDetailResponse> ToDetailAsync(RemoteFixedBalanceVersion x, CancellationToken ct)
    {
        var activeVersion = await db.RemoteFixedBalanceVersions.AsNoTracking()
            .Where(item => item.MapId == x.MapId && item.Difficulty == x.Difficulty &&
                item.ProtocolVersion == x.ProtocolVersion && item.IsActive)
            .Select(item => item.Version).SingleOrDefaultAsync(ct);
        return new RemoteFixedVersionDetailResponse
        {
            Version = x.Version, MapId = x.MapId, Difficulty = x.Difficulty, ProtocolVersion = x.ProtocolVersion,
            ContentHash = x.ContentHash, IsActive = x.IsActive, CreatedAtUtc = x.CreatedAtUtc,
            HasBeenActivated = x.HasBeenActivated, IsArchived = x.IsArchived,
            SnapshotJson = x.SnapshotJson, ActiveVersion = activeVersion
        };
    }

    private static RemoteFixedBalanceAuditEntry Audit(string action, RemoteFixedBalanceVersion item, Guid adminUserId,
        string? previous, string? target, string reason, DateTime now) => new()
    {
        Id = Guid.NewGuid(), Action = action, MapId = item.MapId, Difficulty = item.Difficulty,
        ProtocolVersion = item.ProtocolVersion, PreviousVersion = previous, TargetVersion = target,
        AdminUserId = adminUserId, Reason = reason, CreatedAtUtc = now
    };

    private static ServiceResult<T> Invalid<T>(string message) => ServiceResult<T>.Failure(message, ErrorCodes.ValidationError);
    private static ServiceResult<T> Conflict<T>(string message) => ServiceResult<T>.Failure(message, ErrorCodes.Conflict);

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();
}
