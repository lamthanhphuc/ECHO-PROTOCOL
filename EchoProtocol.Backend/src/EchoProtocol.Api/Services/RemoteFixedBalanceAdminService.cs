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
        var error = ValidateDraftSnapshot(request.SnapshotJson, map, difficulty, out var snapshot);
        if (error != null) return Invalid<RemoteFixedVersionDetailResponse>(error);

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

    public Task<ServiceResult<RemoteFixedActivationResponse>> ArchiveVersionAsync(
        Guid adminUserId, string version, ChangeRemoteFixedActivationRequest request, CancellationToken ct) =>
        ChangeActivationAsync(adminUserId, version, request, false, ct, archive: true);

    public Task<ServiceResult<RemoteFixedVersionDetailResponse>> EditDraftAsync(
        Guid adminUserId, string version, UpdateRemoteFixedDraftRequest request, CancellationToken ct) =>
        ChangeDraftAsync(adminUserId, version, request.ExpectedContentHash, request.SnapshotJson, ct);

    public Task<ServiceResult<RemoteFixedVersionDetailResponse>> DeleteDraftAsync(
        Guid adminUserId, string version, RemoteFixedDraftRequest request, CancellationToken ct) =>
        ChangeDraftAsync(adminUserId, version, request.ExpectedContentHash, null, ct);

    public async Task<ServiceResult<RemoteFixedVersionDetailResponse>> PublishRevisionAsync(
        Guid adminUserId, string version, UpdateRemoteFixedDraftRequest request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var source = await LockVersionAsync(version, ct);
        if (source == null)
            return ServiceResult<RemoteFixedVersionDetailResponse>.Failure("Version not found.", ErrorCodes.NotFound);
        if (!source.IsActive || source.ContentHash != request.ExpectedContentHash)
            return Conflict<RemoteFixedVersionDetailResponse>("Bản đang áp dụng đã thay đổi. Hãy tải lại.");

        var error = ValidateDraftSnapshot(request.SnapshotJson, source.MapId, source.Difficulty, out var snapshot)
            ?? ValidateActivationSnapshot(snapshot, source.MapId);
        if (error != null) return Invalid<RemoteFixedVersionDetailResponse>(error);

        var hash = RemoteFixedBalanceContract.ComputeHash(snapshot);
        if (hash == source.ContentHash)
            return ServiceResult<RemoteFixedVersionDetailResponse>.Success(await ToDetailAsync(source, ct));

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var revision = new RemoteFixedBalanceVersion
        {
            Version = $"cfg-{now:yyyyMMddHHmmss}-{Guid.NewGuid():N}",
            MapId = source.MapId, Difficulty = source.Difficulty, ProtocolVersion = source.ProtocolVersion,
            SnapshotJson = snapshot, ContentHash = hash, IsActive = true, HasBeenActivated = true, CreatedAtUtc = now
        };
        await DeactivateAsync(source, ct);
        db.RemoteFixedBalanceVersions.Add(revision);
        db.RemoteFixedBalanceAuditEntries.Add(Audit("ACTIVATE", revision, adminUserId, source.Version, revision.Version,
            "Cập nhật cấu hình cho trận mới", now));
        await db.SaveChangesAsync(ct);
        var detail = await ToDetailAsync(revision, ct);
        await transaction.CommitAsync(ct);
        return ServiceResult<RemoteFixedVersionDetailResponse>.Success(detail);
    }

    public async Task<ServiceResult<RemoteFixedActivationResponse>> RollbackVersionAsync(
        Guid adminUserId, string version, RollbackRemoteFixedVersionRequest request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var active = await LockVersionAsync(version, ct);
        if (active == null)
            return ServiceResult<RemoteFixedActivationResponse>.Failure("Version not found.", ErrorCodes.NotFound);
        if (!active.IsActive || active.ContentHash != request.ExpectedContentHash)
            return Conflict<RemoteFixedActivationResponse>("Bản đang áp dụng đã thay đổi. Hãy tải lại.");

        var last = await LastActivationAsync(active, ct);
        if (last == null || last.PreviousVersion != request.ExpectedPreviousVersion)
            return Conflict<RemoteFixedActivationResponse>("Bản trước đó đã thay đổi hoặc không còn khả dụng. Hãy tải lại.");

        RemoteFixedBalanceVersion? previous = null;
        if (last.PreviousVersion != null)
        {
            previous = await db.RemoteFixedBalanceVersions.SingleOrDefaultAsync(item =>
                item.Version == last.PreviousVersion && item.MapId == active.MapId &&
                item.Difficulty == active.Difficulty && item.ProtocolVersion == active.ProtocolVersion, ct);
            if (previous == null)
                return Conflict<RemoteFixedActivationResponse>("Không còn tìm thấy bản áp dụng trước đó.");
            var error = ValidateStoredSnapshot(previous) ?? ValidateActivationSnapshot(previous.SnapshotJson, previous.MapId);
            if (error != null) return Invalid<RemoteFixedActivationResponse>(error);
        }

        await DeactivateAsync(active, ct);
        if (previous != null)
        {
            previous.IsActive = true;
            previous.HasBeenActivated = true;
            previous.IsArchived = false;
        }
        var reason = string.IsNullOrWhiteSpace(request.Reason) ? "Quay lại bản trước cho trận mới" : request.Reason.Trim();
        db.RemoteFixedBalanceAuditEntries.Add(Audit("ROLLBACK", active, adminUserId, active.Version, previous?.Version,
            reason, timeProvider.GetUtcNow().UtcDateTime));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ServiceResult<RemoteFixedActivationResponse>.Success(new()
        {
            PreviousActiveVersion = active.Version, ActiveVersion = previous?.Version, Changed = true
        });
    }

    private async Task<ServiceResult<RemoteFixedVersionDetailResponse>> ChangeDraftAsync(
        Guid adminUserId, string version, string expectedHash, string? snapshotJson, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var target = await LockVersionAsync(version, ct);
        if (target == null)
            return ServiceResult<RemoteFixedVersionDetailResponse>.Failure("Version not found.", ErrorCodes.NotFound);
        if (target.IsActive || target.HasBeenActivated || target.IsArchived ||
            await db.MatchAuthorityBindings.AnyAsync(x => x.BalanceVersion == version || x.SalvageRulesVersion == version, ct))
            return Conflict<RemoteFixedVersionDetailResponse>("Chỉ có thể sửa hoặc xóa bản nháp chưa từng áp dụng.");
        if (!string.Equals(target.ContentHash, expectedHash, StringComparison.Ordinal))
            return Conflict<RemoteFixedVersionDetailResponse>("Bản nháp đã thay đổi. Hãy tải lại trang.");

        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (snapshotJson == null)
        {
            db.RemoteFixedBalanceVersions.Remove(target);
            db.RemoteFixedBalanceAuditEntries.Add(Audit("DELETE", target, adminUserId, version, null, "Draft deleted", now));
        }
        else
        {
            var error = ValidateDraftSnapshot(snapshotJson, target.MapId, target.Difficulty, out var snapshot);
            if (error != null) return Invalid<RemoteFixedVersionDetailResponse>(error);
            target.SnapshotJson = snapshot;
            target.ContentHash = RemoteFixedBalanceContract.ComputeHash(snapshot);
            db.RemoteFixedBalanceAuditEntries.Add(Audit("UPDATE", target, adminUserId, version, version, "Draft updated", now));
        }

        await db.SaveChangesAsync(ct);
        var detail = await ToDetailAsync(target, ct);
        await transaction.CommitAsync(ct);
        return ServiceResult<RemoteFixedVersionDetailResponse>.Success(detail);
    }

    private string? ValidateDraftSnapshot(string json, string map, string difficulty, out string snapshot)
    {
        snapshot = json;
        if (MatchContentCatalog.IsSalvage(map))
        {
            var rules = SalvageRunRules.Read(json);
            if (rules == null || difficulty != "NORMAL") return "Invalid gameplay balance snapshot for this map.";
            rules.FixedProgression = true;
            snapshot = rules.Serialize();
        }
        else if (!RemoteFixedBalanceContract.IsValidSnapshot(json, map, allowRetiredFields: false))
            return "Invalid gameplay balance snapshot for this map.";
        else if (RemoteFixedBalanceContract.GameVersion(json) is { } build && !settings.Value.RemoteFixedGameVersions.Contains(build))
            return "Unity build is outside the registered compatibility list.";
        return null;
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
            GameplayTestEnabled = settings.Value.EnableRemoteFixed,
            MatchDataPolicy = RemoteFixedBalanceContract.Standard,
            ProtocolVersion = RemoteFixedBalanceContract.ProtocolVersion,
            SupportedMaps = Maps
        });

    private async Task<ServiceResult<RemoteFixedActivationResponse>> ChangeActivationAsync(
        Guid adminUserId, string version, ChangeRemoteFixedActivationRequest request, bool activate, CancellationToken ct,
        bool archive = false)
    {
        var reason = request.Reason.Trim();
        if (reason.Length is < 1 or > 500) return Invalid<RemoteFixedActivationResponse>("Reason is required and must not exceed 500 characters.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var target = await LockVersionAsync(version, ct);
        if (target == null) return ServiceResult<RemoteFixedActivationResponse>.Failure("Remote Fixed version not found.", ErrorCodes.NotFound);
        if (request.ExpectedContentHash != null && !string.Equals(target.ContentHash, request.ExpectedContentHash, StringComparison.Ordinal))
            return Conflict<RemoteFixedActivationResponse>("Cấu hình đã thay đổi. Hãy tải lại trang.");
        if (activate && target.IsArchived && !request.RestoreArchived)
            return Conflict<RemoteFixedActivationResponse>("Confirm restoration of the archived version.");
        if (archive && !target.HasBeenActivated && !target.IsActive)
            return Conflict<RemoteFixedActivationResponse>("Bản chưa từng kích hoạt có thể được xóa như bản nháp.");
        var error = archive ? null : ValidateStoredSnapshot(target);
        if (activate) error ??= ValidateActivationSnapshot(target.SnapshotJson, target.MapId);
        if (error != null) return Invalid<RemoteFixedActivationResponse>(error);

        var active = await db.RemoteFixedBalanceVersions.SingleOrDefaultAsync(x =>
            x.MapId == target.MapId && x.Difficulty == target.Difficulty &&
            x.ProtocolVersion == target.ProtocolVersion && x.IsActive, ct);
        var expected = string.IsNullOrWhiteSpace(request.ExpectedActiveVersion) ? null : request.ExpectedActiveVersion.Trim();
        if (!string.Equals(active?.Version, expected, StringComparison.Ordinal))
            return Conflict<RemoteFixedActivationResponse>("Active version changed. Refresh and try again.");

        if (activate && active?.Version == target.Version)
            return ServiceResult<RemoteFixedActivationResponse>.Success(new() { PreviousActiveVersion = target.Version, ActiveVersion = target.Version, Changed = false });
        if (!activate && !archive && active?.Version != target.Version)
            return Conflict<RemoteFixedActivationResponse>("Only the active version can be deactivated.");

        var previous = active?.Version;
        if (archive && target.IsArchived)
            return ServiceResult<RemoteFixedActivationResponse>.Success(new() { PreviousActiveVersion = previous, ActiveVersion = previous, Changed = false });
        if (active != null && (activate || active.Version == target.Version))
            await DeactivateAsync(active, ct);
        if (activate)
        {
            target.IsActive = true;
            target.HasBeenActivated = true;
            target.IsArchived = false;
            await db.SaveChangesAsync(ct);
        }
        if (archive) target.IsArchived = true;
        var now = timeProvider.GetUtcNow().UtcDateTime;
        db.RemoteFixedBalanceAuditEntries.Add(Audit(archive ? "ARCHIVE" : activate ? "ACTIVATE" : "DEACTIVATE",
            target, adminUserId, previous, activate || archive ? target.Version : null, reason, now));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ServiceResult<RemoteFixedActivationResponse>.Success(new()
        {
            PreviousActiveVersion = previous,
            ActiveVersion = activate ? target.Version : active?.IsActive == true ? active.Version : null,
            Changed = true
        });
    }

    private async Task DeactivateAsync(RemoteFixedBalanceVersion active, CancellationToken ct)
    {
        active.IsActive = false;
        active.HasBeenActivated = true;
        await db.SaveChangesAsync(ct);
    }

    private static string? ValidateStoredSnapshot(RemoteFixedBalanceVersion target)
    {
        var valid = MatchContentCatalog.IsSalvage(target.MapId) && target.ProtocolVersion == SalvageRunRules.Protocol
            ? SalvageRunRules.Read(target.SnapshotJson) != null
            : RemoteFixedBalanceContract.IsValidSnapshot(target.SnapshotJson, target.MapId);
        return valid && RemoteFixedBalanceContract.ComputeHash(target.SnapshotJson) == target.ContentHash
            ? null : "Stored snapshot or hash is invalid.";
    }

    private string? ValidateActivationSnapshot(string snapshot, string map)
    {
        if (MatchContentCatalog.IsSalvage(map)) return null;
        return RemoteFixedBalanceContract.GameVersion(snapshot) is { } build && !settings.Value.RemoteFixedGameVersions.Contains(build)
            ? "Unity build is outside the registered compatibility list." : null;
    }

    private Task<RemoteFixedBalanceAuditEntry?> LastActivationAsync(RemoteFixedBalanceVersion active, CancellationToken ct) =>
        db.RemoteFixedBalanceAuditEntries.AsNoTracking().Where(entry => entry.TargetVersion == active.Version &&
            entry.MapId == active.MapId && entry.Difficulty == active.Difficulty && entry.ProtocolVersion == active.ProtocolVersion &&
            (entry.Action == "ACTIVATE" || entry.Action == "ROLLBACK"))
            .OrderByDescending(entry => entry.CreatedAtUtc).ThenByDescending(entry => entry.Id).FirstOrDefaultAsync(ct);

    private async Task<RemoteFixedBalanceVersion?> LockVersionAsync(string version, CancellationToken ct)
    {
        var original = await db.RemoteFixedBalanceVersions.AsNoTracking().SingleOrDefaultAsync(x => x.Version == version, ct);
        if (original == null) return null;
        var scope = (original.MapId, original.Difficulty, original.ProtocolVersion, original.CreatedAtUtc);
        if (db.Database.IsNpgsql())
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({scope.MapId + "\n" + scope.Difficulty + "\n" + scope.ProtocolVersion}, 0))", ct);
        var target = db.RemoteFixedBalanceVersions.Local.FirstOrDefault(x => x.Version == version) ??
            db.RemoteFixedBalanceVersions.Attach(original).Entity;
        var entry = db.Entry(target);
        await entry.ReloadAsync(ct);
        return entry.State == EntityState.Detached ||
            scope != (target.MapId, target.Difficulty, target.ProtocolVersion, target.CreatedAtUtc) ? null : target;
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
        ContentHash = x.ContentHash, IsActive = x.IsActive, HasBeenActivated = x.HasBeenActivated || x.IsActive,
        IsArchived = x.IsArchived, CreatedAtUtc = x.CreatedAtUtc
    };

    private async Task<RemoteFixedVersionDetailResponse> ToDetailAsync(RemoteFixedBalanceVersion x, CancellationToken ct)
    {
        var activeVersion = await db.RemoteFixedBalanceVersions.AsNoTracking()
            .Where(item => item.MapId == x.MapId && item.Difficulty == x.Difficulty &&
                item.ProtocolVersion == x.ProtocolVersion && item.IsActive)
            .Select(item => item.Version).SingleOrDefaultAsync(ct);
        var previous = x.IsActive && activeVersion == x.Version ? await LastActivationAsync(x, ct) : null;
        return new RemoteFixedVersionDetailResponse
        {
            Version = x.Version, MapId = x.MapId, Difficulty = x.Difficulty, ProtocolVersion = x.ProtocolVersion,
            ContentHash = x.ContentHash, IsActive = x.IsActive, HasBeenActivated = x.HasBeenActivated || x.IsActive,
            IsArchived = x.IsArchived, CreatedAtUtc = x.CreatedAtUtc,
            SnapshotJson = x.SnapshotJson, ActiveVersion = activeVersion,
            CanRollback = previous != null, PreviousActiveVersion = previous?.PreviousVersion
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
