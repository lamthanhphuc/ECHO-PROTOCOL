using EchoProtocol.Api.Common;
using EchoProtocol.Api.DTOs.Admin;
using EchoProtocol.Api.Enums;
using EchoProtocol.Api.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using EchoProtocol.Api.Services;
using EchoProtocol.Api.DTOs.MatchResults;
using System.Security.Claims;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.Data.Telemetry;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace EchoProtocol.Api.Controllers;

[ApiController]
[Authorize(Roles = nameof(UserRole.ADMIN))]
[Route("api/admin")]
public sealed class AdminController(
    IAdminQueryService service,
    ILogger<AdminController> logger) : ControllerBase
{
    [HttpGet("dashboard")]
    public async Task<IActionResult> Dashboard([FromServices] AdminDashboardService dashboard, CancellationToken ct,
        [FromQuery] int? days = null)
    {
        if (days is { } period && period is not (1 or 7 or 30 or 90))
            return BadRequest(ApiResponse<object>.Fail("Chọn khoảng thời gian 1, 7, 30 hoặc 90 ngày.", ErrorCodes.ValidationError));
        return Ok(ApiResponse<AdminDashboardResponse>.Ok(await dashboard.GetAsync(ct, days)));
    }

    private static readonly string[] ExplainedProfileJobErrors =
    [
        "MATCH_RESULT_PENDING", "MATCH_AUTHORITY_PENDING", "TERMINAL_TELEMETRY_MISSING",
        "TERMINAL_TELEMETRY_CONFLICT", ErrorCodes.AIProfilePolicyNotConfigured,
        ErrorCodes.AIProfileLineageVersionConflict, ErrorCodes.AIProfileImmutableScoreConflict,
        "PLAYER_PROFILE_PENDING", "TEAM_PROFILE_PENDING", "MATCH_OR_TELEMETRY_PENDING",
        "AI_PROFILE_APPLY_CONFLICT", "PostgresException", ErrorCodes.AIProfileSourceInvalid,
        ErrorCodes.AIProfileSourcePending, ErrorCodes.AIProfileSourceChanged, ErrorCodes.TeamProfileSourceChanged,
        "TEAM_PROFILE_INVALID", "PROFILE_ROSTER_CONFLICT", "START_TELEMETRY_MISSING", "PROFILE_STREAM_INCOMPLETE",
        "PROFILE_INELIGIBLE", "PARTIAL_SCORES"
    ];

    [HttpGet("profile-jobs")]
    public async Task<IActionResult> ProfileJobs([FromQuery] AdminProfileJobsQuery query,
        [FromServices] AppDbContext db, [FromServices] TimeProvider clock, CancellationToken ct)
    {
        if (query.Page < 1 || query.PageSize is < 1 or > 100 ||
            (long)(query.Page - 1) * query.PageSize > int.MaxValue ||
            query.MinAttempts < 0 || query.Reason?.Length > 200 ||
            query.Status is not (null or "" or "failed" or "expired" or "waiting" or "invalid" or "ineligible"))
            return BadRequest(ApiResponse<object>.Fail("Bộ lọc hồ sơ AI không hợp lệ.", ErrorCodes.ValidationError));

        var now = clock.GetUtcNow().UtcDateTime;
        var overdue = now.AddMinutes(-5);
        var jobs =
            from job in MatchEligibility.ProductionJobs(db).AsNoTracking()
            join team in db.TeamProfiles on job.MatchId equals team.MatchId into teams
            from team in teams.DefaultIfEmpty()
            let invalid = job.Status == "COMPLETED" && team.ProcessingStatus == TeamProfileProcessingStatus.Invalid
            let excluded = job.Status == "COMPLETED" && team.ProcessingStatus == TeamProfileProcessingStatus.Ineligible
            let expired = job.Status == "PROCESSING" && job.LeaseExpiresAtUtc < now
            let waiting = (job.Status == "PENDING" || job.Status == "PROCESSING") &&
                (job.LastError == "TERMINAL_TELEMETRY_MISSING" || job.LastError == "START_TELEMETRY_MISSING" ||
                 job.LastError == "PROFILE_STREAM_INCOMPLETE") &&
                db.MatchResults.Any(r => r.MatchId == job.MatchId && r.EndedAtUtc <= overdue)
            where job.Status == "FAILED" || job.Status == "INVALID" || job.Status == "INELIGIBLE" ||
                  expired || waiting || invalid || excluded
            select new
            {
                job.MatchId, job.Attempts,
                Status = expired ? "EXPIRED" : waiting ? "WAITING" : invalid ? "INVALID" : excluded ? "INELIGIBLE" : job.Status,
                LastError = invalid ? "TEAM_PROFILE_INVALID" : excluded ? "PROFILE_INELIGIBLE"
                    : (job.Status == "FAILED" || job.Status == "INVALID") &&
                      db.MatchScores.Any(s => s.MatchId == job.MatchId) ? "PARTIAL_SCORES" : job.LastError
            };
        if (!string.IsNullOrEmpty(query.Status))
        {
            var status = query.Status.ToUpperInvariant();
            jobs = jobs.Where(row => row.Status == status);
        }

        var storedReasons = await jobs.Where(job => job.LastError != "").Select(job => job.LastError)
            .Distinct().ToArrayAsync(ct);
        var reasons = storedReasons.Select(reason => ExplainedProfileJobErrors.Contains(reason) ? reason : "other")
            .Distinct().Order().ToArray();
        if (query.Reason == "other")
            jobs = jobs.Where(job => job.LastError != "" && !ExplainedProfileJobErrors.Contains(job.LastError));
        else if (!string.IsNullOrWhiteSpace(query.Reason))
            jobs = jobs.Where(job => job.LastError == query.Reason);
        if (query.MinAttempts is { } attempts)
            jobs = jobs.Where(job => job.Attempts >= attempts);

        var total = await jobs.CountAsync(ct);
        var items = await (
            from job in jobs
            join match in db.MatchAuthorityBindings.AsNoTracking() on job.MatchId equals match.MatchId into linked
            from match in linked.DefaultIfEmpty()
            orderby match == null || match.EndedAtUtc == null,
                match == null ? (DateTime?)null : match.EndedAtUtc descending, job.MatchId
            select new AdminProfileJobResponse(job.MatchId, match == null ? null : match.FusionSessionName,
                match == null ? null : match.MapId, match == null ? null : match.EndedAtUtc, match != null,
                job.Status, job.Attempts, job.LastError))
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToArrayAsync(ct);
        return Ok(ApiResponse<AdminProfileJobsResponse>.Ok(
            new(items, query.Page, (int)Math.Ceiling(total / (double)query.PageSize), total, reasons)));
    }

    [HttpGet("game-activity")]
    public async Task<IActionResult> GameActivity([FromServices] AppDbContext db, [FromServices] TimeProvider clock,
        CancellationToken ct, [FromQuery] int days = 30)
    {
        if (days is not (1 or 7 or 30 or 90))
            return BadRequest(ApiResponse<object>.Fail("Khoảng ngày không hợp lệ.", ErrorCodes.ValidationError));
        var report = await GameActivityService.ReadAsync(db, clock.GetUtcNow().UtcDateTime, days, ct);
        return Ok(ApiResponse<AdminEngagementResponse>.Ok(report));
    }

    [HttpGet("game-activity/matches")]
    public async Task<IActionResult> GameMatchAnalytics([FromServices] AppDbContext db, [FromServices] TimeProvider clock,
        CancellationToken ct, [FromQuery] int days = 30, [FromQuery] string? map = null, [FromQuery] string? difficulty = null)
    {
        if (days is not (1 or 7 or 30 or 90)
            || map != null && !MatchContentCatalog.IsSalvage(map) && !MatchContentCatalog.Entries.Any(entry => entry.Map == map)
            || difficulty != null && !MatchContentCatalog.Difficulties.Contains(difficulty))
            return BadRequest(ApiResponse<object>.Fail("Bộ lọc chưa hợp lệ.", ErrorCodes.ValidationError));
        var report = await AdminMatchAnalyticsReport.ReadAsync(db, clock.GetUtcNow().UtcDateTime, days, map, difficulty, ct);
        return Ok(ApiResponse<AdminMatchAnalyticsResponse>.Ok(report));
    }

    [HttpGet("game-activity/quality")]
    public async Task<IActionResult> GameQuality([FromServices] AppDbContext db, [FromServices] TimeProvider clock,
        CancellationToken ct, [FromQuery] int days = 30, [FromQuery] string? version = null, [FromQuery] Guid? build = null)
    {
        if (days is not (1 or 7 or 30 or 90) || version?.Length > 32)
            return BadRequest(ApiResponse<object>.Fail("Bộ lọc chưa hợp lệ.", ErrorCodes.ValidationError));
        return Ok(ApiResponse<AdminGameQualityResponse>.Ok(
            await GameQualityReport.ReadAsync(db, clock.GetUtcNow().UtcDateTime, days, version, ct, build)));
    }

    [HttpGet("finance")]
    public async Task<IActionResult> Finance([FromServices] AppDbContext db, [FromServices] TimeProvider clock,
        [FromQuery] int days = 30, [FromQuery] Guid? userId = null, CancellationToken ct = default,
        [FromQuery] bool details = false)
    {
        if (days is not (1 or 7 or 30 or 90))
            return BadRequest(ApiResponse<object>.Fail("Chọn khoảng thời gian 1, 7, 30 hoặc 90 ngày.", ErrorCodes.ValidationError));
        return Ok(ApiResponse<object>.Ok(await AdminFinanceReport.GetAsync(db, clock.GetUtcNow().UtcDateTime, days, userId, ct, details)));
    }

    [HttpGet("remote-fixed/game-defaults")]
    public async Task<IActionResult> UnityBalanceDefaults(
        [FromServices] Microsoft.Extensions.Options.IOptions<Configurations.MatchAuthoritySettings> settings,
        CancellationToken ct)
    {
        var path = settings.Value.UnityBalanceDefaultsManifestPath;
        if (string.IsNullOrWhiteSpace(path))
            path = Path.Combine(AppContext.BaseDirectory, "Content", "UnityBalanceDefaults.json");
        try
        {
            await using var stream = System.IO.File.OpenRead(path);
            if (stream.Length > 64 * 1024)
                return Ok(ApiResponse<object>.Ok(new { available = false }));
            using var document = await System.Text.Json.JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var root = document.RootElement;
            if (root.ValueKind != System.Text.Json.JsonValueKind.Object ||
                !root.TryGetProperty("schema", out var schema) || schema.ValueKind != System.Text.Json.JsonValueKind.String ||
                schema.GetString() != "UNITY_BALANCE_DEFAULTS_V1" ||
                !root.TryGetProperty("gameVersion", out var gameVersion) ||
                gameVersion.ValueKind != System.Text.Json.JsonValueKind.String || string.IsNullOrWhiteSpace(gameVersion.GetString()) ||
                !root.TryGetProperty("profiles", out var profiles) || profiles.ValueKind != System.Text.Json.JsonValueKind.Array)
                return Ok(ApiResponse<object>.Ok(new { available = false }));
            return Ok(ApiResponse<object>.Ok(new { available = true, gameVersion = gameVersion.GetString(), profiles = profiles.Clone() }));
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            logger.LogWarning(ex, "Unity balance defaults manifest could not be loaded");
            return Ok(ApiResponse<object>.Ok(new { available = false }));
        }
    }
    [HttpGet("balance-analytics")]
    public Task<IActionResult> BalanceAnalytics([FromServices] AdminBalanceAnalyticsService analytics, CancellationToken ct,
        int days = 30, string? map = null, string? difficulty = null, int? teamSize = null, string? baseline = null, bool testOnly = false) =>
        Execute(() => analytics.GetAsync(days, map, difficulty, teamSize, baseline, testOnly, ct), ct);

    [HttpGet("users/{userId:guid}/ai-history")]
    public Task<IActionResult> PlayerAIHistory(Guid userId, [FromServices] AdminBalanceAnalyticsService analytics,
        CancellationToken ct, int page = 1) =>
        Execute(() => analytics.PlayerAsync(userId, page, ct), ct);

    [HttpGet("economy")]
    public Task<IActionResult> Economy([FromServices] EconomyAdminService economy, CancellationToken ct,
        [FromQuery] bool rewardAudit = false, [FromQuery] bool itemUsage = false,
        [FromQuery] int batchPage = 1, [FromQuery] Guid? batchItemId = null) =>
        WithAdmin(id => economy.GetAsync(id, ct, rewardAudit, itemUsage, batchPage, batchItemId), ct);

    [HttpGet("economy/history")]
    public Task<IActionResult> EconomyHistory([FromQuery] EconomyHistoryQuery query,
        [FromServices] EconomyAdminService economy, CancellationToken ct) =>
        WithAdmin(_ => economy.GetHistoryAsync(query, ct), ct);

    [HttpGet("users/{userId:guid}/inventory")]
    public Task<IActionResult> UserInventory(Guid userId, [FromServices] EconomyAdminService economy, CancellationToken ct) =>
        Execute(() => economy.GetUserInventoryAsync(userId, ct), ct);

    [HttpPost("users/{userId:guid}/inventory")]
    public Task<IActionResult> ChangeUserInventory(Guid userId, ChangeInventoryGrant request,
        [FromServices] EconomyAdminService economy, CancellationToken ct) =>
        WithAdmin(id => economy.ChangeInventoryGrantAsync(id, userId, request, ct), ct);

    [HttpGet("users/{userId:guid}/experience")]
    public Task<IActionResult> UserProgression(Guid userId, CancellationToken ct) =>
        Execute(() => service.GetProgressionAsync(userId, ct), ct);

    [HttpPost("users/{userId:guid}/experience")]
    public Task<IActionResult> GrantExperience(Guid userId, AdminGrantExperienceRequest request, CancellationToken ct) =>
        WithAdmin(id => service.GrantExperienceAsync(id, userId, request, ct), ct);

    [HttpPost("economy/rewards/preview")]
    public IActionResult PreviewRewards(RewardPreviewRequest request)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out _)) return Unauthorized();
        var preview = RewardPreview.Calculate(request);
        return preview == null
            ? BadRequest(ApiResponse<object>.Fail("Thông số mô phỏng không hợp lệ.", ErrorCodes.ValidationError))
            : Ok(ApiResponse<RewardPreviewResult>.Ok(preview));
    }

    [HttpPost("economy/rewards")]
    public Task<IActionResult> SaveRewards(Entities.RewardConfiguration request, [FromServices] EconomyAdminService economy, CancellationToken ct) =>
        WithAdmin(id => economy.SaveRewardsAsync(id, request, ct), ct);

    [HttpPost("economy/tool-rentals")]
    public Task<IActionResult> UpdateToolRental(UpdateToolRental request, [FromServices] EconomyAdminService economy, CancellationToken ct) =>
        WithAdmin(id => economy.UpdateToolRentalAsync(id, request, ct), ct);

    [HttpGet("announcements")]
    public Task<IActionResult> Announcements([FromServices] GameAnnouncementService announcements, CancellationToken ct) =>
        Execute(() => announcements.GetAdminAsync(ct), ct);

    [HttpPost("announcements")]
    public Task<IActionResult> CreateAnnouncement(SaveGameAnnouncement request, [FromServices] GameAnnouncementService announcements, CancellationToken ct) =>
        WithAdmin(id => announcements.SaveAsync(null, id, request, ct), ct);

    [HttpPost("announcements/{announcementId:guid}")]
    public Task<IActionResult> UpdateAnnouncement(Guid announcementId, SaveGameAnnouncement request,
        [FromServices] GameAnnouncementService announcements, CancellationToken ct) =>
        WithAdmin(id => announcements.SaveAsync(announcementId, id, request, ct), ct);

    [HttpGet("shop-promotions")]
    public Task<IActionResult> ShopPromotions([FromServices] EconomyAdminService economy, CancellationToken ct) =>
        Execute(() => economy.GetPromotionsAsync(ct), ct);

    [HttpPost("shop-promotions")]
    public Task<IActionResult> CreateShopPromotion(SaveShopPromotion request, [FromServices] EconomyAdminService economy, CancellationToken ct) =>
        WithAdmin(id => economy.SavePromotionAsync(null, id, request, ct), ct);

    [HttpPost("shop-promotions/{promotionId:guid}")]
    public Task<IActionResult> UpdateShopPromotion(Guid promotionId, SaveShopPromotion request,
        [FromServices] EconomyAdminService economy, CancellationToken ct) =>
        WithAdmin(id => economy.SavePromotionAsync(promotionId, id, request, ct), ct);

    [HttpGet("event-gifts")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public Task<IActionResult> EventGifts([FromServices] EventGiftService gifts, CancellationToken ct) =>
        Execute(() => gifts.GetAdminAsync(ct), ct);

    [HttpGet("event-gifts/report")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> EventGiftReport([FromServices] EventGiftService gifts,
        [FromQuery] int days = 30, CancellationToken ct = default)
    {
        if (days is not (1 or 7 or 30 or 90))
            return BadRequest(ApiResponse<object>.Fail("Chọn khoảng thời gian 1, 7, 30 hoặc 90 ngày.", ErrorCodes.ValidationError));
        return await Execute(() => gifts.GetAdminReportAsync(days, ct), ct);
    }

    [HttpPost("event-gifts")]
    public Task<IActionResult> CreateEventGift(SaveEventGift request, [FromServices] EventGiftService gifts, CancellationToken ct) =>
        WithAdmin(id => gifts.SaveAsync(null, id, request, ct), ct);

    [HttpPost("event-gifts/{eventId:guid}")]
    public Task<IActionResult> UpdateEventGift(Guid eventId, SaveEventGift request, [FromServices] EventGiftService gifts, CancellationToken ct) =>
        WithAdmin(id => gifts.SaveAsync(eventId, id, request, ct), ct);

    [HttpPost("economy/sale-batches")]
    public Task<IActionResult> CreateSaleBatch(CreateShopSaleBatch request, [FromServices] EconomyAdminService economy, CancellationToken ct) =>
        WithAdmin(id => economy.CreateSaleBatchAsync(id, request, ct), ct);

    [HttpPost("economy/sale-batches/{id:guid}/end")]
    public Task<IActionResult> EndSaleBatch(Guid id, EndShopSaleBatch request, [FromServices] EconomyAdminService economy, CancellationToken ct) =>
        WithAdmin(admin => economy.EndSaleBatchAsync(admin, id, request, ct), ct);

    [HttpPost("economy/items")]
    public Task<IActionResult> CreateShopItem(CreateShopListing request, [FromServices] EconomyAdminService economy, CancellationToken ct) =>
        WithAdmin(id => economy.CreateItemAsync(id, request, ct), ct);

    [HttpPost("economy/items/{itemId:guid}/details")]
    public Task<IActionResult> EditShopItem(Guid itemId, EditShopListing request, [FromServices] EconomyAdminService economy, CancellationToken ct) =>
        WithAdmin(id => economy.EditItemAsync(id, itemId, request, ct), ct);

    [HttpPost("economy/items/{itemId:guid}/availability")]
    public Task<IActionResult> ChangeShopAvailability(Guid itemId, ChangeShopAvailability request,
        [FromServices] EconomyAdminService economy, CancellationToken ct) =>
        WithAdmin(id => economy.ChangeAvailabilityAsync(id, itemId, request, ct), ct);

    [HttpPost("economy/prices/apply")]
    public Task<IActionResult> ApplyPrice(ProposeShopPrice request, [FromServices] EconomyAdminService economy, CancellationToken ct) =>
        WithAdmin(id => economy.ApplyPriceAsync(id, request, ct), ct);

    [HttpPost("economy/prices")]
    public Task<IActionResult> ProposePrice(ProposeShopPrice request, [FromServices] EconomyAdminService economy, CancellationToken ct) =>
        WithAdmin(id => economy.ProposeAsync(id, request, ct), ct);

    [HttpPost("economy/prices/{proposalId:guid}/review")]
    public Task<IActionResult> ReviewPrice(Guid proposalId, ReviewShopPrice request, [FromServices] EconomyAdminService economy, CancellationToken ct) =>
        WithAdmin(id => economy.ReviewAsync(id, proposalId, request, ct), ct);
    [HttpGet("adaptive")]
    public Task<IActionResult> AdaptiveConfiguration([FromQuery] string? compatibility,
        [FromServices] AdaptiveConfigurationService adaptive, CancellationToken ct) =>
        Execute(() => adaptive.GetAsync(compatibility, ct), ct);

    [HttpPost("adaptive")]
    public Task<IActionResult> PublishAdaptiveConfiguration(PublishAdaptiveConfiguration request,
        [FromServices] AdaptiveConfigurationService adaptive, CancellationToken ct) =>
        request.Compatibility == Configurations.MatchAuthoritySettings.CurrentGameVersion
            ? WithAdmin(id => adaptive.PublishAsync(id, request, ct), ct)
            : Task.FromResult<IActionResult>(BadRequest(ApiResponse<object>.Fail("Unsupported Unity build", ErrorCodes.ValidationError)));

    [HttpPost("adaptive/preview")]
    public Task<IActionResult> PreviewAdaptiveConfiguration(PreviewAdaptiveConfiguration request,
        [FromServices] AdaptiveConfigurationService adaptive, CancellationToken ct) =>
        request.Compatibility == Configurations.MatchAuthoritySettings.CurrentGameVersion
            ? Execute(() => adaptive.PreviewAsync(request, ct), ct)
            : Task.FromResult<IActionResult>(BadRequest(ApiResponse<object>.Fail("Unsupported Unity build", ErrorCodes.ValidationError)));

    [HttpGet("matches/{matchId:guid}/adaptive")]
    public Task<IActionResult> MatchAdaptive(Guid matchId, [FromServices] AdaptiveMatchAuditService audit, CancellationToken ct) =>
        Execute(() => audit.GetAsync(matchId, ct), ct);

    [HttpGet("ai-profile")]
    public Task<IActionResult> ProfileTuning([FromServices] ProfileTuningService tuning, CancellationToken ct) =>
        Execute(() => tuning.GetAsync(ct), ct);

    [HttpPost("ai-profile")]
    public Task<IActionResult> PublishProfileTuning(PublishProfileTuning request,
        [FromServices] ProfileTuningService tuning, CancellationToken ct) =>
        WithAdmin(id => tuning.PublishAsync(id, request, ct), ct);

    [HttpPost("ai-profile/preview")]
    public Task<IActionResult> PreviewProfileTuning(PreviewProfileTuning request,
        [FromServices] ProfileTuningService tuning, CancellationToken ct) =>
        Execute(() => tuning.PreviewAsync(request, ct), ct);

    [HttpPost("matches/{matchId:guid}/reprocess-profiles")]
    public Task<IActionResult> ReprocessProfiles(Guid matchId, [FromServices] ProfileTuningService tuning,
        [FromServices] ITelemetryEventRepository telemetry, CancellationToken ct) =>
        WithAdmin(async _ =>
        {
            var events = await telemetry.LoadAcceptedMatchEventsAsync(matchId, ct);
            if ((await tuning.ReviewReprocessAsync(matchId, events, ct)).Block is not null)
                return ServiceResult<object>.Failure("Dữ liệu trận chưa đủ điều kiện xử lý lại.", ErrorCodes.Conflict);
            return await tuning.RequeueAsync(matchId, ct);
        }, ct);

    [HttpGet("remote-fixed/status")]
    public Task<IActionResult> RemoteFixedStatus([FromServices] RemoteFixedBalanceAdminService remoteFixed, CancellationToken ct) =>
        Execute(() => Task.FromResult(remoteFixed.GetStatus()), ct);

    [HttpGet("remote-fixed/gameplay-fields")]
    public IActionResult RemoteGameplayFields() => Ok(ApiResponse<RemoteGameplayTuning.Field[]>.Ok(RemoteGameplayTuning.EditableFields));

    [HttpGet("salvage/default-rules")]
    public IActionResult SalvageDefaultRules() => Ok(ApiResponse<SalvageRunRules>.Ok(SalvageRunRules.Day30Defaults()));

    [HttpGet("match-content")]
    public IActionResult MatchContent([FromServices] Microsoft.Extensions.Options.IOptions<EchoProtocol.Api.Configurations.MatchAuthoritySettings> settings) =>
        Ok(ApiResponse<object>.Ok(new { MatchContentCatalog.Entries, MatchContentCatalog.Difficulties, GameVersions = settings.Value.RemoteFixedGameVersions }));

    [HttpGet("remote-fixed/versions")]
    public Task<IActionResult> RemoteFixedVersions([FromQuery] RemoteFixedVersionsQuery query,
        [FromServices] RemoteFixedBalanceAdminService remoteFixed, CancellationToken ct) =>
        Execute(() => remoteFixed.GetVersionsAsync(query, ct), ct);

    [HttpGet("remote-fixed/versions/{version}")]
    public Task<IActionResult> RemoteFixedVersion(string version,
        [FromServices] RemoteFixedBalanceAdminService remoteFixed, CancellationToken ct) =>
        Execute(() => remoteFixed.GetVersionAsync(version, ct), ct);

    [HttpPost("remote-fixed/versions")]
    public Task<IActionResult> CreateRemoteFixedVersion([FromBody] CreateRemoteFixedVersionRequest request,
        [FromServices] RemoteFixedBalanceAdminService remoteFixed, CancellationToken ct) =>
        WithAdmin(adminId => remoteFixed.CreateVersionAsync(adminId, request, ct), ct);

    [HttpPost("remote-fixed/versions/{version}/edit")]
    public Task<IActionResult> EditRemoteFixedDraft(string version, [FromBody] UpdateRemoteFixedDraftRequest request,
        [FromServices] RemoteFixedBalanceAdminService remoteFixed, CancellationToken ct) =>
        WithAdmin(adminId => remoteFixed.EditDraftAsync(adminId, version, request, ct), ct);

    [HttpPost("remote-fixed/versions/{version}/publish")]
    public Task<IActionResult> PublishRemoteFixedRevision(string version, [FromBody] UpdateRemoteFixedDraftRequest request,
        [FromServices] RemoteFixedBalanceAdminService remoteFixed, CancellationToken ct) =>
        WithAdmin(adminId => remoteFixed.PublishRevisionAsync(adminId, version, request, ct), ct);

    [HttpPost("remote-fixed/versions/{version}/rollback")]
    public Task<IActionResult> RollbackRemoteFixedVersion(string version, [FromBody] RollbackRemoteFixedVersionRequest request,
        [FromServices] RemoteFixedBalanceAdminService remoteFixed, CancellationToken ct) =>
        WithAdmin(adminId => remoteFixed.RollbackVersionAsync(adminId, version, request, ct), ct);

    [HttpPost("remote-fixed/versions/{version}/delete")]
    public Task<IActionResult> DeleteRemoteFixedDraft(string version, [FromBody] RemoteFixedDraftRequest request,
        [FromServices] RemoteFixedBalanceAdminService remoteFixed, CancellationToken ct) =>
        WithAdmin(adminId => remoteFixed.DeleteDraftAsync(adminId, version, request, ct), ct);

    [HttpPost("remote-fixed/versions/{version}/archive")]
    public Task<IActionResult> ArchiveRemoteFixedVersion(string version, [FromBody] ChangeRemoteFixedActivationRequest request,
        [FromServices] RemoteFixedBalanceAdminService remoteFixed, CancellationToken ct) =>
        WithAdmin(adminId => remoteFixed.ArchiveVersionAsync(adminId, version, request, ct), ct);

    [HttpPost("remote-fixed/versions/{version}/activate")]
    public Task<IActionResult> ActivateRemoteFixedVersion(string version, [FromBody] ChangeRemoteFixedActivationRequest request,
        [FromServices] RemoteFixedBalanceAdminService remoteFixed, CancellationToken ct) =>
        WithAdmin(adminId => remoteFixed.ActivateVersionAsync(adminId, version, request, ct), ct);

    [HttpPost("remote-fixed/versions/{version}/deactivate")]
    public Task<IActionResult> DeactivateRemoteFixedVersion(string version, [FromBody] ChangeRemoteFixedActivationRequest request,
        [FromServices] RemoteFixedBalanceAdminService remoteFixed, CancellationToken ct) =>
        WithAdmin(adminId => remoteFixed.DeactivateVersionAsync(adminId, version, request, ct), ct);

    [HttpGet("remote-fixed/history")]
    public Task<IActionResult> RemoteFixedHistory([FromQuery] RemoteFixedVersionsQuery query,
        [FromServices] RemoteFixedBalanceAdminService remoteFixed, CancellationToken ct) =>
        Execute(() => remoteFixed.GetHistoryAsync(query, ct), ct);

    [HttpGet("matches/{matchId:guid}/recovery")]
    public async Task<IActionResult> InspectRecovery(Guid matchId, [FromServices] AppDbContext db, CancellationToken ct)
    {
        var match = await db.MatchAuthorityBindings.AsNoTracking().Include(item => item.Players)
            .Include(item => item.Result).SingleOrDefaultAsync(item => item.MatchId == matchId, ct);
        if (match == null) return NotFound(ApiResponse<object>.Fail("Match not found", ErrorCodes.MatchNotFound));
        return Ok(ApiResponse<object>.Ok(new
        {
            match.MatchId, match.HostUserId, match.Status, match.StartedAtUtc, match.LeaseExpiresAtUtc,
            players = match.Players.Where(player => player.Participated).Select(player => new
                { player.UserId, disconnected = player.DisconnectedAtUtc.HasValue }),
            result = match.Result == null ? null : new
                { match.Result.Outcome, match.Result.RewardStatus, match.Result.RecoveryAudit, match.Result.EndedAtUtc }
        }, "Recovery review context"));
    }
    [HttpGet("matches/logs")]
    public async Task<IActionResult> MatchLogs([FromQuery] AdminMatchesQuery query,
        [FromServices] AppDbContext db, CancellationToken ct)
    {
        if (query.Page < 1 || query.PageSize is < 1 or > 100 ||
            (long)(query.Page - 1) * query.PageSize > int.MaxValue)
            return BadRequest(ApiResponse<object>.Fail("Invalid pagination", ErrorCodes.ValidationError));

        if (query.StartedFrom?.Date == DateTime.MinValue || query.EndedFrom?.Date == DateTime.MinValue ||
            query.StartedTo?.Date == DateTime.MaxValue.Date || query.EndedTo?.Date == DateTime.MaxValue.Date)
            return BadRequest(ApiResponse<object>.Fail("Ngày nằm ngoài phạm vi hỗ trợ.", ErrorCodes.ValidationError));

        var now = DateTime.UtcNow;
        var liveMatches = AdminDashboardService.LiveMatches(db, now);
        var matches = query.LiveOnly ? liveMatches : db.MatchAuthorityBindings.AsNoTracking();
        var through = query.ObservedAtUtc?.UtcDateTime ?? now;
        switch (query.ReportScope)
        {
            case null: break;
            case "operations":
                matches = matches.StartedThrough(through);
                break;
            case "officialStarts":
                matches = matches.MapStarts(through);
                break;
            case "officialResults":
                var results = AdminMatchScope.OfficialResults(db, through);
                matches = matches.Where(match => results.Any(result => result.MatchId == match.MatchId));
                break;
            default:
                return BadRequest(ApiResponse<object>.Fail("Invalid report scope", ErrorCodes.ValidationError));
        }
        if (query.OperationState is { } state)
        {
            if (query.ReportScope != "operations" || state is not ("inProgress" or "expired" or "unclassified"))
                return BadRequest(ApiResponse<object>.Fail("Invalid operation state", ErrorCodes.ValidationError));
            var states = AdminDashboardService.OperationStates(db, matches, through);
            matches = matches.Where(item => states.Any(row => row.MatchId == item.MatchId && row.State == state));
        }
        if (query.MatchId is { } matchId)
            matches = matches.Where(item => item.MatchId == matchId);
        if (query.RoomInstanceId is { } roomInstanceId)
            matches = matches.Where(item => item.RoomSessionId == roomInstanceId);
        if (query.RoomCode is { } roomCode && !string.IsNullOrWhiteSpace(roomCode))
        {
            var search = roomCode.Trim().ToLowerInvariant();
            matches = matches.Where(item => (item.FusionSessionName != null && item.FusionSessionName.ToLower().Contains(search))
                || db.RoomSessions.Any(room => room.Id == item.RoomSessionId && room.FusionSessionName.ToLower().Contains(search)));
        }
        if (query.ActiveRoomOnly)
        {
            matches = matches.Where(item => db.RoomSessions.Any(room => room.Id == item.RoomSessionId
                && room.CurrentMatchId == item.MatchId && room.MatchPublished
                && room.ClosedAtUtc == null && room.ActivatedAtUtc != null && room.LeaseExpiresAtUtc > now));
        }
        if (query.UserId is { } userId)
            matches = matches.Where(item => item.Players.Any(player => player.UserId == userId));
        if (query.Status is { } status)
            matches = matches.Where(item => item.Status == status &&
                (status == MatchAuthorityStatus.Ended || liveMatches.Any(live => live.MatchId == item.MatchId)));
        if (query.FlaggedOnly)
            matches = matches.Where(item => db.AdminModerationActions
                .Where(entry => entry.TargetId == item.MatchId && (entry.Action == "FLAG_MATCH" || entry.Action == "CLEAR_MATCH"))
                .OrderByDescending(entry => entry.CreatedAtUtc).ThenByDescending(entry => entry.Id)
                .Select(entry => entry.Action).FirstOrDefault() == "FLAG_MATCH");
        if (query.MissingResultOnly)
            matches = AdminDashboardService.WithoutResult(matches);

        static string[] Values(string? value) => (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var maps = Values(query.Maps);
        var difficulties = Values(query.Difficulties);
        var playerCounts = Values(query.PlayerCounts).Select(value => int.TryParse(value, out var count) ? count : -1).Where(count => count >= 0).ToArray();
        var statuses = Values(query.Statuses).Select(value => Enum.TryParse<MatchAuthorityStatus>(value, true, out var statusValue) ? statusValue : (MatchAuthorityStatus)(-1)).ToArray();
        var outcomes = Values(query.Outcomes).Select(value => Enum.TryParse<MatchOutcome>(value, true, out var outcomeValue) ? outcomeValue : (MatchOutcome)(-1)).ToArray();
        if (maps.Length > 0) matches = matches.Where(item => item.MapId != null && maps.Contains(item.MapId));
        if (difficulties.Length > 0) matches = matches.Where(item => item.Difficulty != null && difficulties.Contains(item.Difficulty));
        if (playerCounts.Length > 0) matches = matches.Where(item => playerCounts.Contains(item.Result == null ? item.Players.Count() : item.Result.PlayerCount));
        if (statuses.Length > 0) matches = matches.Where(item => statuses.Contains(item.Status) &&
            (item.Status == MatchAuthorityStatus.Ended || liveMatches.Any(live => live.MatchId == item.MatchId)));
        if (outcomes.Length > 0) matches = matches.Where(item => item.Result != null && outcomes.Contains(item.Result.Outcome));
        if (query.StartedFrom is { } startedFrom) { var boundary = DateTime.SpecifyKind(startedFrom.Date.AddHours(-7), DateTimeKind.Utc); matches = matches.Where(item => item.StartedAtUtc >= boundary); }
        if (query.StartedTo is { } startedTo) { var boundary = DateTime.SpecifyKind(startedTo.Date.AddDays(1).AddHours(-7), DateTimeKind.Utc); matches = matches.Where(item => item.StartedAtUtc < boundary); }
        if (query.EndedFrom is { } endedFrom)
        {
            var boundary = DateTime.SpecifyKind(endedFrom.Date.AddHours(-7), DateTimeKind.Utc);
            matches = query.ReportScope == "officialResults"
                ? matches.Where(item => item.Result!.EndedAtUtc >= boundary)
                : matches.Where(item => item.EndedAtUtc >= boundary);
        }
        if (query.EndedTo is { } endedTo)
        {
            var boundary = DateTime.SpecifyKind(endedTo.Date.AddDays(1).AddHours(-7), DateTimeKind.Utc);
            matches = query.ReportScope == "officialResults"
                ? matches.Where(item => item.Result!.EndedAtUtc < boundary)
                : matches.Where(item => item.EndedAtUtc < boundary);
        }

        var totalItems = await matches.CountAsync(ct);
        var items = await matches.OrderByDescending(item => item.CreatedAtUtc)
            .ThenByDescending(item => item.MatchId)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize)
            .Select(item => new AdminMatchResponse
            {
                MatchId = item.MatchId,
                RoomSessionId = item.RoomSessionId,
                FusionSessionName = item.FusionSessionName,
                HostUserId = item.HostUserId,
                HostUsername = item.HostUser == null ? "" : item.HostUser.Username,
                MapId = item.MapId,
                Difficulty = item.Difficulty,
                Status = item.Status,
                IsLive = liveMatches.Any(live => live.MatchId == item.MatchId),
                WasStopped = item.Status == MatchAuthorityStatus.Ended && db.AdminModerationActions
                    .Any(entry => entry.TargetId == item.MatchId && entry.Action == "STOP_MATCH"),
                Outcome = item.Result == null ? null : item.Result.Outcome,
                DurationSeconds = item.Result == null ? null : item.Result.DurationSeconds,
                RewardStatus = item.Result == null ? null : item.Result.RewardStatus,
                PlayerCount = item.Result == null ? item.Players.Count() : item.Result.PlayerCount,
                ConnectedCount = item.Players.Count(player => player.DisconnectedAtUtc == null),
                IsFlagged = db.AdminModerationActions
                    .Where(entry => entry.TargetId == item.MatchId && (entry.Action == "FLAG_MATCH" || entry.Action == "CLEAR_MATCH"))
                    .OrderByDescending(entry => entry.CreatedAtUtc).ThenByDescending(entry => entry.Id)
                    .Select(entry => entry.Action).FirstOrDefault() == "FLAG_MATCH",
                LeaseExpiresAtUtc = item.LeaseExpiresAtUtc,
                StartedAtUtc = item.StartedAtUtc,
                EndedAtUtc = query.ReportScope == "officialResults" ? item.Result!.EndedAtUtc : item.EndedAtUtc
            }).ToArrayAsync(ct);
        return Ok(ApiResponse<AdminPagedResponse<AdminMatchResponse>>.Ok(new()
        {
            Items = items, Page = query.Page, PageSize = query.PageSize,
            TotalItems = totalItems,
            TotalPages = (int)Math.Ceiling(totalItems / (double)query.PageSize)
        }));
    }
    [HttpGet("matches/{matchId:guid}")]
    public async Task<IActionResult> MatchDetail(Guid matchId, [FromServices] AppDbContext db, CancellationToken ct,
        [FromServices] IMemoryCache? cache = null, [FromServices] TimeProvider? clock = null)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var liveMatches = AdminDashboardService.LiveMatches(db, now);
        var match = await db.MatchAuthorityBindings.AsNoTracking()
            .Where(item => item.MatchId == matchId)
            .Select(item => new AdminMatchResponse
            {
                MatchId = item.MatchId,
                RoomSessionId = item.RoomSessionId,
                FusionSessionName = item.FusionSessionName,
                HostUserId = item.HostUserId,
                HostUsername = item.HostUser == null ? "" : item.HostUser.Username,
                BalanceSource = item.BalanceSource,
                BalanceVersion = item.BalanceVersion,
                SalvageRulesVersion = item.SalvageRulesVersion,
                MapId = item.MapId,
                Difficulty = item.Difficulty,
                Status = item.Status,
                IsLive = liveMatches.Any(live => live.MatchId == item.MatchId),
                WasStopped = item.Status == MatchAuthorityStatus.Ended && db.AdminModerationActions
                    .Any(entry => entry.TargetId == item.MatchId && entry.Action == "STOP_MATCH"),
                Outcome = item.Result == null ? null : item.Result.Outcome,
                DurationSeconds = item.Result == null ? null : item.Result.DurationSeconds,
                RewardStatus = item.Result == null ? null : item.Result.RewardStatus,
                PlayerCount = item.Result == null ? item.Players.Count() : item.Result.PlayerCount,
                ConnectedCount = item.Players.Count(player => player.DisconnectedAtUtc == null),
                IsFlagged = db.AdminModerationActions
                    .Where(entry => entry.TargetId == item.MatchId && (entry.Action == "FLAG_MATCH" || entry.Action == "CLEAR_MATCH"))
                    .OrderByDescending(entry => entry.CreatedAtUtc).ThenByDescending(entry => entry.Id)
                    .Select(entry => entry.Action).FirstOrDefault() == "FLAG_MATCH",
                LeaseExpiresAtUtc = item.LeaseExpiresAtUtc,
                StartedAtUtc = item.StartedAtUtc,
                EndedAtUtc = item.EndedAtUtc
            }).SingleOrDefaultAsync(ct);
        if (match is null) return NotFound(ApiResponse<object>.Fail("Match not found", ErrorCodes.MatchNotFound));
        var players = await db.MatchPlayerBindings.AsNoTracking()
            .Where(item => item.MatchId == matchId)
            .OrderBy(item => item.BoundAtUtc)
            .Select(item => new AdminMatchPlayerResponse
            {
                UserId = item.UserId,
                Username = item.User == null ? "" : item.User.Username,
                DisplayName = item.User == null || item.User.PlayerProfile == null ? null : item.User.PlayerProfile.DisplayName,
                FusionActorNumber = item.FusionActorNumber,
                Participated = item.Participated,
                HadGameplayDisconnect = item.HadGameplayDisconnect,
                BoundAtUtc = item.BoundAtUtc,
                LastSeenAtUtc = item.LastSeenAtUtc,
                DisconnectedAtUtc = item.DisconnectedAtUtc,
                KickedAtUtc = item.KickedAtUtc
            }).ToArrayAsync(ct);
        if (match.IsLive && match.RoomSessionId is Guid roomId && cache is not null)
        {
            var cutoff = now.AddSeconds(-15);
            foreach (var player in players)
            {
                if (player.DisconnectedAtUtc != null || player.KickedAtUtc != null) continue;
                var key = new RoomSignalKey(roomId, matchId, player.UserId);
                if (!cache.TryGetValue(key, out DateTime signal) || signal < player.LastSeenAtUtc) continue;
                player.LastRoomSignalAtUtc = signal;
                player.HasRecentRoomSignal = signal > cutoff;
            }
        }
        const int connectionEventLimit = 100;
        var connectionEvents = await db.MatchConnectionEvents.AsNoTracking().Where(item => item.MatchId == matchId)
            .OrderByDescending(item => item.RecordedAtUtc).ThenBy(item => item.UserId).ThenBy(item => item.EventId)
            .Take(connectionEventLimit + 1)
            .Select(item => new { item.EventId, item.UserId, item.Kind, item.RecordedAtUtc }).ToArrayAsync(ct);
        return Ok(ApiResponse<AdminMatchDetailResponse>.Ok(new()
        {
            Match = match,
            Players = players,
            ConnectionEvents = connectionEvents.Take(connectionEventLimit)
                .Select(item => new AdminMatchConnectionEvent(item.EventId, item.UserId, item.Kind.ToString(), item.RecordedAtUtc)).ToArray(),
            MoreConnectionEvents = connectionEvents.Length > connectionEventLimit
        }));
    }
    [HttpGet("moderation/{targetId:guid}")]
    public Task<IActionResult> ModerationHistory(Guid targetId,
        [FromServices] AdminModerationService moderation, CancellationToken ct) =>
        Execute(() => moderation.HistoryAsync(targetId, ct), ct);

    [HttpPost("moderation/{targetId:guid}")]
    public Task<IActionResult> Moderate(Guid targetId, [FromBody] AdminModerationRequest request,
        [FromServices] AdminModerationService moderation, CancellationToken ct) =>
        WithAdmin(adminId => moderation.ApplyAsync(adminId, targetId, request.Action, request.Reason, ct), ct);

    [HttpPost("matches/{matchId:guid}/players/{userId:guid}/kick")]
    public Task<IActionResult> KickPlayer(Guid matchId, Guid userId, [FromBody] AdminKickPlayerRequest request,
        [FromServices] AdminModerationService moderation, CancellationToken ct) =>
        WithAdmin(adminId => moderation.KickPlayerAsync(adminId, matchId, userId, request.ActionId, request.Reason, ct), ct);

    [HttpPost("rooms/{roomInstanceId:guid}/close")]
    public Task<IActionResult> CloseRoom(Guid roomInstanceId,
        [FromBody] EchoProtocol.Api.DTOs.MatchAuthority.CloseRoomRequest request,
        [FromServices] RoomSessionService rooms, CancellationToken ct) =>
        WithAdmin(adminId => rooms.CloseAsync(adminId, roomInstanceId, request, ct), ct);

    [HttpGet("rooms")]
    public Task<IActionResult> ListRooms([FromQuery] string? roomCode, [FromQuery] bool activeOnly,
        [FromServices] RoomSessionService rooms, CancellationToken ct) =>
        WithAdmin(adminId => rooms.ListForAdminAsync(adminId, ct, roomCode, activeOnly), ct);

    [HttpGet("rooms/activity")]
    public async Task<IActionResult> RoomActivity([FromServices] AppDbContext db, [FromServices] TimeProvider clock,
        CancellationToken ct, [FromQuery] int days = 30)
    {
        if (days is not (7 or 30 or 90))
            return BadRequest(ApiResponse<object>.Fail("Khoảng ngày không hợp lệ.", ErrorCodes.ValidationError));
        var report = await AdminRoomActivityReport.ReadAsync(db, clock.GetUtcNow().UtcDateTime, days, ct);
        return Ok(ApiResponse<AdminRoomActivityResponse>.Ok(report));
    }

    [HttpGet("rooms/{roomInstanceId:guid}")]
    public Task<IActionResult> GetRoom(Guid roomInstanceId, [FromServices] RoomSessionService rooms, CancellationToken ct) =>
        WithAdmin(adminId => rooms.GetForAdminAsync(adminId, roomInstanceId, ct), ct);
    [HttpPost("matches/{matchId:guid}/recover-result")]
    public async Task<IActionResult> RecoverResult(Guid matchId, [FromBody] RecoverMatchResultRequest request,
        [FromServices] MatchResultService results, [FromServices] IRewardService rewards,
        [FromServices] IMatchProfilePostProcessingService profiles,
        CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var adminId)) return Unauthorized();
        return await Execute(async () =>
        {
            var result = await results.RecoverAsync(adminId, matchId, request.Result, request.EndedAtUtc, request.Reason, ct);
            if (result.IsSuccess)
            {
                try { await profiles.EnqueueAsync(matchId, ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception exception)
                {
                    logger.LogError(exception, "Could not enqueue profiles for recovered match {MatchId}", matchId);
                }
                var reward = await rewards.ProcessAsync(matchId, ct);
                if (reward.IsSuccess) result.Data!.RewardStatus = reward.Data!.RewardStatus;
                else
                {
                    logger.LogWarning("Recovered match {MatchId} saved, but reward processing failed: {ErrorCode}", matchId, reward.ErrorCode);
                    return ServiceResult<EchoProtocol.Api.DTOs.MatchResults.MatchResultResponse>.Success(
                        result.Data!, "Result saved; rewards are pending. Retry this recovery request to process rewards again.");
                }
            }
            return result;
        }, ct);
    }
    [HttpGet("users")]
    public Task<IActionResult> Users(
        [FromQuery] AdminUsersQuery query,
        CancellationToken cancellationToken) => Execute(
            () => service.GetUsersAsync(query, cancellationToken), cancellationToken);

    [HttpGet("users/{userId:guid}")]
    public Task<IActionResult> UserDetail(
        Guid userId,
        CancellationToken cancellationToken) => Execute(
            () => service.GetUserAsync(userId, cancellationToken), cancellationToken);    [HttpPost("users/{userId:guid}/wallet/credit")]
    public Task<IActionResult> GrantCredits(
        Guid userId,
        [FromBody] AdminGrantCreditsRequest request,
        CancellationToken cancellationToken) => WithAdmin(
            adminId => service.GrantCreditsAsync(
                adminId,
                userId,
                request,
                cancellationToken),
            cancellationToken);


    [HttpGet("payments")]
    public Task<IActionResult> Payments(
        [FromQuery] AdminPaymentsQuery query,
        CancellationToken cancellationToken) => Execute(
            () => service.GetPaymentsAsync(query, cancellationToken), cancellationToken);

    [HttpGet("payments/{paymentOrderId:guid}")]
    public Task<IActionResult> PaymentDetail(
        Guid paymentOrderId,
        CancellationToken cancellationToken) => Execute(
            () => service.GetPaymentAsync(paymentOrderId, cancellationToken), cancellationToken);

    [HttpPost("payments/{paymentOrderId:guid}/retry-fulfillment")]
    public Task<IActionResult> RetryFulfillment(Guid paymentOrderId,
        [FromServices] PaymentRecoveryService recovery, CancellationToken cancellationToken) => Execute(
            () => recovery.RecoverAsync(paymentOrderId, cancellationToken), cancellationToken);

    [HttpGet("wallet-transactions/{id:guid}")]
    public Task<IActionResult> WalletTransaction(Guid id, [FromServices] AppDbContext db, CancellationToken ct) =>
        Execute(() => WalletHistory.DetailAsync(db, id, null, ct), ct);

    [HttpGet("wallet-transactions")]
    public Task<IActionResult> WalletTransactions(
        [FromQuery] AdminWalletTransactionsQuery query,
        CancellationToken cancellationToken) => Execute(
            () => service.GetWalletTransactionsAsync(query, cancellationToken), cancellationToken);

    [HttpGet("purchases")]
    public Task<IActionResult> Purchases(
        [FromQuery] AdminPurchasesQuery query,
        CancellationToken cancellationToken) => Execute(
            () => service.GetPurchasesAsync(query, cancellationToken), cancellationToken);

    private async Task<IActionResult> Execute<T>(
        Func<Task<ServiceResult<T>>> action,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await action();
            return result.IsSuccess
                ? Ok(ApiResponse<T>.Ok(result.Data!, result.Message))
                : StatusCode(
                    result.ErrorCode is ErrorCodes.NotFound or ErrorCodes.PaymentOrderNotFound
                        ? StatusCodes.Status404NotFound
                        : result.ErrorCode == "FORBIDDEN" ? StatusCodes.Status403Forbidden
                        : result.ErrorCode == ErrorCodes.Conflict
                            ? StatusCodes.Status409Conflict
                            : StatusCodes.Status400BadRequest,
                    ApiResponse<object>.Fail(result.Message, result.ErrorCode!));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Unexpected admin query failure");
            return StatusCode(
                StatusCodes.Status500InternalServerError,
                ApiResponse<object>.Fail(
                    "Internal server error", ErrorCodes.InternalServerError));
        }
    }

    private Task<IActionResult> WithAdmin<T>(Func<Guid, Task<ServiceResult<T>>> action, CancellationToken ct) =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var adminId)
            ? Execute(() => action(adminId), ct)
            : Task.FromResult<IActionResult>(Unauthorized());
}

public sealed class RecoverMatchResultRequest
{
    [System.ComponentModel.DataAnnotations.Required]
    public SubmitMatchResultRequest Result { get; set; } = new();
    public DateTime EndedAtUtc { get; set; }
    [System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.StringLength(1000, MinimumLength = 10)]
    public string Reason { get; set; } = string.Empty;
}

public sealed class AdminModerationRequest
{
    public string Action { get; set; } = "";
    public string Reason { get; set; } = "";
}
