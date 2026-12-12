using EchoProtocol.Api.Common;
using EchoProtocol.Api.Configurations;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.DTOs.MatchAuthority;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using EchoProtocol.Api.Services.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EchoProtocol.Api.Services;

public sealed class MatchAuthorityService : IMatchAuthorityService
{
    private readonly AppDbContext _db;
    private readonly IMatchJoinProofService _proofs;
    private readonly MatchAuthoritySettings _settings;
    private readonly TimeProvider _timeProvider;
    private readonly AEDV02PilotSettings _pilot;
    private readonly bool _requireRewardIntegrityClient;

    public MatchAuthorityService(
        AppDbContext db,
        IMatchJoinProofService proofs,
        IOptions<MatchAuthoritySettings> settings,
        TimeProvider timeProvider,
        IOptions<AEDV02PilotSettings>? pilot = null,
        IHostEnvironment? environment = null)
    {
        _db = db;
        _proofs = proofs;
        _settings = settings.Value;
        _timeProvider = timeProvider;
        _pilot = pilot?.Value ?? new AEDV02PilotSettings();
        _requireRewardIntegrityClient = environment?.IsProduction() == true;
    }

    public async Task<ServiceResult<MatchAuthorityResponse>> CreateAsync(
        Guid hostUserId,
        CreateMatchAuthorityRequest request,
        CancellationToken cancellationToken)
    {
        if (await HasOtherActiveMatchAsync(
                hostUserId,
                excludedMatchId: null,
                cancellationToken))
        {
            return Failure<MatchAuthorityResponse>(
                "Account is already participating in another active match",
                ErrorCodes.AccountAlreadyInActiveMatch);
        }

        if (await GameAnnouncementService.IsMatchAdmissionPausedAsync(_db, UtcNow(), cancellationToken))
            return Failure<MatchAuthorityResponse>(GameAnnouncementService.MatchAdmissionPausedMessage, ErrorCodes.MatchAdmissionPaused);

        var sessionName = request.FusionSessionName.Trim();
        if (await _db.RoomSessions.AsNoTracking().AnyAsync(room => room.FusionSessionName == sessionName, cancellationToken))
            return Failure<MatchAuthorityResponse>("Fusion session is managed by RoomSession", ErrorCodes.MatchSessionConflict);
        var now = UtcNow();
        var alreadyActive = await _db.MatchAuthorityBindings.AnyAsync(
            item => item.FusionSessionName == sessionName
                && item.Status != MatchAuthorityStatus.Ended
                && item.LeaseExpiresAtUtc > now,
            cancellationToken);
        if (alreadyActive)
        {
            return Failure<MatchAuthorityResponse>(
                "An active authority binding already exists for this Fusion session",
                ErrorCodes.MatchSessionConflict);
        }

        var binding = new MatchAuthorityBinding
        {
            MatchId = Guid.NewGuid(),
            FusionSessionName = sessionName,
            HostUserId = hostUserId,
            MaxPlayers = request.MaxPlayers,
            Status = MatchAuthorityStatus.Lobby,
            LeaseExpiresAtUtc = now.AddSeconds(_settings.LeaseLifetimeSeconds),
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        _db.MatchAuthorityBindings.Add(binding);
        await _db.SaveChangesAsync(cancellationToken);
        return ServiceResult<MatchAuthorityResponse>.Success(Map(binding), "Match authority created");
    }

    public async Task<ServiceResult<JoinProofResponse>> IssueJoinProofAsync(
        Guid userId,
        Guid matchId,
        IssueJoinProofRequest request,
        CancellationToken cancellationToken)
    {
        var match = await _db.MatchAuthorityBindings.AsNoTracking()
            .SingleOrDefaultAsync(item => item.MatchId == matchId, cancellationToken);
        var stateFailure = ValidateJoinable(match, request.FusionSessionName.Trim());
        if (stateFailure is not null)
        {
            return Failure<JoinProofResponse>(stateFailure.Value.Message, stateFailure.Value.Code);
        }
        if (await IsRoomClosedAsync(match!, cancellationToken) || await IsRoomPublicationPendingAsync(match!, cancellationToken)
            || await WasKickedFromRoomAsync(match!, userId, cancellationToken))
            return Failure<JoinProofResponse>("Room is closed or publication is pending", ErrorCodes.MatchAuthorityForbidden);

        if (await HasOtherActiveMatchAsync(userId, matchId, cancellationToken))
        {
            return Failure<JoinProofResponse>(
                "Account is already participating in another active match",
                ErrorCodes.AccountAlreadyInActiveMatch);
        }

        if (match!.Status == MatchAuthorityStatus.InMatch)
        {
            var existingMember = await _db.MatchPlayerBindings.AsNoTracking()
                .SingleOrDefaultAsync(item => item.MatchId == matchId && item.UserId == userId, cancellationToken);

            if (existingMember?.KickedAtUtc is not null)
                return Failure<JoinProofResponse>("Player access was revoked", ErrorCodes.MatchAuthorityForbidden);

            if (existingMember?.Participated != true)
            {
                return Failure<JoinProofResponse>(
                    "Only existing roster members may reconnect",
                    ErrorCodes.MatchAlreadyEnded);
            }
        }

        var expiresAt = UtcNow().AddSeconds(_settings.JoinProofLifetimeSeconds);
        var payload = new MatchJoinProofPayload(
            Guid.NewGuid(), matchId, userId, request.FusionActorNumber,
            match!.FusionSessionName, expiresAt);
        return ServiceResult<JoinProofResponse>.Success(new JoinProofResponse
        {
            Proof = _proofs.Issue(payload),
            ExpiresAtUtc = expiresAt
        }, "Join proof issued");
    }

    public Task<ServiceResult<MatchPlayerBindingResponse>> BindPlayerAsync(Guid hostUserId, Guid matchId, BindMatchPlayerRequest request, CancellationToken cancellationToken) =>
        WithMatchLockAsync(matchId, () => BindPlayerAsyncCore(hostUserId, matchId, request, cancellationToken), cancellationToken);

    private async Task<ServiceResult<MatchPlayerBindingResponse>> BindPlayerAsyncCore(
        Guid hostUserId,
        Guid matchId,
        BindMatchPlayerRequest request,
        CancellationToken cancellationToken)
    {
        var match = await _db.MatchAuthorityBindings
            .Include(item => item.Players)
            .SingleOrDefaultAsync(item => item.MatchId == matchId, cancellationToken);
        var authorityFailure = ValidateActiveHost(match, hostUserId);
        if (authorityFailure is not null)
        {
            return Failure<MatchPlayerBindingResponse>(authorityFailure.Value.Message, authorityFailure.Value.Code);
        }
        if (await IsRoomClosedAsync(match!, cancellationToken) || await IsRoomPublicationPendingAsync(match!, cancellationToken))
            return Failure<MatchPlayerBindingResponse>("Room is closed or publication is pending", ErrorCodes.MatchAuthorityForbidden);

        if (!_proofs.TryValidate(request.JoinProof, out var proof)
            || proof is null
            || proof.MatchId != matchId
            || proof.FusionActorNumber != request.FusionActorNumber
            || !string.Equals(proof.FusionSessionName, match!.FusionSessionName, StringComparison.Ordinal))
        {
            return Failure<MatchPlayerBindingResponse>("Join proof is invalid or expired", ErrorCodes.JoinProofInvalid);
        }
        if (await WasKickedFromRoomAsync(match!, proof.UserId, cancellationToken))
            return Failure<MatchPlayerBindingResponse>("Player access was revoked for this room", ErrorCodes.MatchAuthorityForbidden);

        if (await HasOtherActiveMatchAsync(proof.UserId, matchId, cancellationToken))
        {
            return Failure<MatchPlayerBindingResponse>(
                "Account is already participating in another active match",
                ErrorCodes.AccountAlreadyInActiveMatch);
        }

        var actorBinding = match.Players.SingleOrDefault(
            item => item.FusionActorNumber == request.FusionActorNumber
                && item.DisconnectedAtUtc == null);
        var userBinding = match.Players.SingleOrDefault(
            item => item.UserId == proof.UserId);
        if (userBinding?.KickedAtUtc is not null)
            return Failure<MatchPlayerBindingResponse>("Player access was revoked", ErrorCodes.MatchAuthorityForbidden);
        if (match.Status == MatchAuthorityStatus.InMatch && userBinding?.Participated != true)
            return Failure<MatchPlayerBindingResponse>("Player is not in the started roster", ErrorCodes.MatchPlayerBindingConflict);

        if ((actorBinding is not null
                && actorBinding.UserId != proof.UserId)
            || (userBinding is not null
                && actorBinding is not null
                && userBinding.Id != actorBinding.Id)
            || (userBinding is not null
                && userBinding.DisconnectedAtUtc == null
                && userBinding.FusionActorNumber != request.FusionActorNumber))
        {
            return Failure<MatchPlayerBindingResponse>(
                "Fusion actor or backend user is already bound to another player",
                ErrorCodes.MatchPlayerBindingConflict);
        }

        var connectedCount = match.Players.Count(item => item.DisconnectedAtUtc is null);
        if ((userBinding is null || userBinding.DisconnectedAtUtc.HasValue) && connectedCount >= match.MaxPlayers)
        {
            return Failure<MatchPlayerBindingResponse>("Match capacity reached", ErrorCodes.MatchCapacityReached);
        }

        var now = UtcNow();
        var binding = userBinding ?? new MatchPlayerBinding
        {
            Id = Guid.NewGuid(),
            MatchId = matchId,
            UserId = proof.UserId,
            BoundAtUtc = now
        };
        binding.FusionActorNumber = request.FusionActorNumber;
        binding.JoinProofId = proof.ProofId;
        binding.LastSeenAtUtc = now;
        if (binding.DisconnectedAtUtc is { } disconnected && match.StartedAtUtc is { } started)
        {
            var offlineStart = disconnected > started ? disconnected : started;
            binding.GameplayDisconnectedMilliseconds = checked(binding.GameplayDisconnectedMilliseconds
                + Math.Max(0L, (long)(now - offlineStart).TotalMilliseconds));
            if (binding.Participated && disconnected >= started)
                AddConnectionEvent(matchId, binding.UserId, MatchConnectionKind.PlayerReconnected, now);
        }
        binding.DisconnectedAtUtc = null;
        if (userBinding is null)
        {
            _db.MatchPlayerBindings.Add(binding);
        }

        await _db.SaveChangesAsync(cancellationToken);
        return ServiceResult<MatchPlayerBindingResponse>.Success(Map(binding), "Player identity bound");
    }

    public Task<ServiceResult<MatchAuthorityResponse>> TakeoverAsync(Guid newHostUserId, Guid matchId, TakeoverMatchAuthorityRequest request, CancellationToken cancellationToken) =>
        WithMatchLockAsync(matchId, () => TakeoverAsyncCore(newHostUserId, matchId, request, cancellationToken),
            cancellationToken, lockRoom: true);

    private async Task<ServiceResult<MatchAuthorityResponse>> TakeoverAsyncCore(
        Guid newHostUserId,
        Guid matchId,
        TakeoverMatchAuthorityRequest request,
        CancellationToken cancellationToken)
    {
        var match = await _db.MatchAuthorityBindings
            .Include(item => item.Players)
            .SingleOrDefaultAsync(item => item.MatchId == matchId, cancellationToken);

        if (match is null)
        {
            return Failure<MatchAuthorityResponse>(
                "Match not found",
                ErrorCodes.MatchNotFound);
        }
        RoomSession? room = null;
        if (match.RoomSessionId is Guid roomId)
        {
            room = await _db.RoomSessions.SingleOrDefaultAsync(item => item.Id == roomId, cancellationToken);
            if (room is null || room.ClosedAtUtc is not null || room.CurrentMatchId != matchId)
                return Failure<MatchAuthorityResponse>("Room authority unavailable", ErrorCodes.MatchAuthorityForbidden);
        }

        if (match.Status == MatchAuthorityStatus.Ended)
        {
            return Failure<MatchAuthorityResponse>(
                "Match already ended",
                ErrorCodes.MatchAlreadyEnded);
        }

        var sessionName = request.FusionSessionName?.Trim() ?? string.Empty;
        if (!string.Equals(
                match.FusionSessionName,
                sessionName,
                StringComparison.Ordinal))
        {
            return Failure<MatchAuthorityResponse>(
                "Fusion session does not match",
                ErrorCodes.MatchSessionConflict);
        }

        var candidate = match.Players.SingleOrDefault(item =>
            item.UserId == newHostUserId
            && item.DisconnectedAtUtc == null
            && item.KickedAtUtc == null);

        if (candidate is null)
        {
            return Failure<MatchAuthorityResponse>(
                "Only a connected bound roster member can take over Host authority",
                ErrorCodes.MatchAuthorityForbidden);
        }

        var actorCollision = match.Players.SingleOrDefault(item =>
            item.Id != candidate.Id
            && item.FusionActorNumber == request.FusionActorNumber
            && item.DisconnectedAtUtc == null);

        if (actorCollision is not null
            && actorCollision.UserId != match.HostUserId)
        {
            return Failure<MatchAuthorityResponse>(
                "Migrated Host actor number is already owned by another connected player",
                ErrorCodes.MatchPlayerBindingConflict);
        }

        if (await HasOtherActiveMatchAsync(
                newHostUserId,
                matchId,
                cancellationToken))
        {
            return Failure<MatchAuthorityResponse>(
                "Account is already participating in another active match",
                ErrorCodes.AccountAlreadyInActiveMatch);
        }

        var now = UtcNow();

        var alreadyHost = match.HostUserId == newHostUserId;
        if (alreadyHost && match.LeaseExpiresAtUtc <= now)
        {
            return Failure<MatchAuthorityResponse>("Match authority lease expired", ErrorCodes.MatchLeaseExpired);
        }

        if (!alreadyHost && match.LeaseExpiresAtUtc > now)
        {
            return Failure<MatchAuthorityResponse>(
                "Current Host authority lease is still active",
                ErrorCodes.MatchAuthorityTakeoverNotReady);
        }
        if (room is not null && !await RoomSessionService.CanAssignHostAsync(_db, room, newHostUserId, now, cancellationToken))
            return Failure<MatchAuthorityResponse>("New Host already owns another room", ErrorCodes.Conflict);

        var previousHost = alreadyHost ? null : match.Players.SingleOrDefault(item =>
            item.UserId == match.HostUserId
            && item.DisconnectedAtUtc == null);

        if (previousHost is not null)
        {
            previousHost.DisconnectedAtUtc = now;
            previousHost.LastSeenAtUtc = now;
        }

        try
        {
            // With the PostgreSQL partial unique index, the old Host must be
            // persisted as disconnected before its actor number can be
            // assigned to the promoted Host. Keep both writes atomic.
            if (previousHost is not null
                && previousHost.FusionActorNumber
                    == request.FusionActorNumber
                && _db.Database.IsRelational())
            {
                await _db.SaveChangesAsync(
                    cancellationToken);
            }

            candidate.FusionActorNumber =
                request.FusionActorNumber;
            candidate.LastSeenAtUtc = now;

            match.HostUserId = newHostUserId;
            match.LeaseExpiresAtUtc =
                now.AddSeconds(_settings.LeaseLifetimeSeconds);
            match.UpdatedAtUtc = now;
            if (room is not null)
            {
                room.HostUserId = newHostUserId;
                room.LeaseExpiresAtUtc = match.LeaseExpiresAtUtc;
            }
            if (!alreadyHost && match.Status == MatchAuthorityStatus.InMatch)
            {
                if (previousHost?.Participated == true)
                    AddConnectionEvent(matchId, previousHost.UserId, MatchConnectionKind.PlayerDisconnected, now);
                AddConnectionEvent(matchId, newHostUserId, MatchConnectionKind.HostTransferred, now);
            }

            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Failure<MatchAuthorityResponse>(
                "Host authority changed concurrently; retry against current authority state",
                ErrorCodes.MatchAuthorityTakeoverNotReady);
        }
        catch (DbUpdateException exception) when (RoomSessionService.IsHostReservationConflict(exception))
        {
            return Failure<MatchAuthorityResponse>("New Host already owns another room", ErrorCodes.Conflict);
        }
        catch (DbUpdateException)
        {
            return Failure<MatchAuthorityResponse>(
                "Migrated Host actor remap conflicted with the active roster",
                ErrorCodes.MatchPlayerBindingConflict);
        }
        return ServiceResult<MatchAuthorityResponse>.Success(
            Map(match),
            alreadyHost ? "Host authority already assigned" : "Host authority transferred");
    }

    public Task<ServiceResult<MatchAuthorityResponse>> RelinquishAsync(
        Guid hostUserId,
        Guid matchId,
        CancellationToken cancellationToken) =>
        WithMatchLockAsync(matchId, () => RelinquishAsyncCore(hostUserId, matchId, cancellationToken), cancellationToken);

    private async Task<ServiceResult<MatchAuthorityResponse>> RelinquishAsyncCore(
        Guid hostUserId,
        Guid matchId,
        CancellationToken cancellationToken)
    {
        var match = await _db.MatchAuthorityBindings
            .Include(item => item.Players)
            .SingleOrDefaultAsync(
                item => item.MatchId == matchId,
                cancellationToken);

        var authorityFailure =
            ValidateActiveHost(match, hostUserId);

        if (authorityFailure is not null)
        {
            return Failure<MatchAuthorityResponse>(
                authorityFailure.Value.Message,
                authorityFailure.Value.Code);
        }

        var now = UtcNow();

        var hostPlayer =
            match!.Players.SingleOrDefault(item =>
                item.UserId == hostUserId
                && item.DisconnectedAtUtc == null);

        if (hostPlayer is not null)
        {
            hostPlayer.DisconnectedAtUtc = now;
            hostPlayer.LastSeenAtUtc = now;
        }

        match.LeaseExpiresAtUtc = now;
        match.UpdatedAtUtc = now;
        if (match.Players.All(item => item.DisconnectedAtUtc.HasValue))
        {
            match.Status = MatchAuthorityStatus.Ended;
            match.EndedAtUtc = now;
        }

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Failure<MatchAuthorityResponse>(
                "Host authority changed concurrently; relinquish was not applied",
                ErrorCodes.MatchAuthorityTakeoverNotReady);
        }

        return ServiceResult<MatchAuthorityResponse>.Success(
            Map(match),
            "Host authority relinquished");
    }

    public async Task<ServiceResult<MatchPlayerEntitlementsResponse>> GetPlayerEntitlementsAsync(
        Guid hostUserId,
        Guid matchId,
        int fusionActorNumber,
        CancellationToken cancellationToken)
    {
        var match = await _db.MatchAuthorityBindings.AsNoTracking()
            .Include(item => item.Players)
            .SingleOrDefaultAsync(item => item.MatchId == matchId, cancellationToken);
        var authorityFailure = ValidateActiveHost(match, hostUserId);
        if (authorityFailure is not null)
            return Failure<MatchPlayerEntitlementsResponse>(
                authorityFailure.Value.Message, authorityFailure.Value.Code);

        var player = match!.Players.SingleOrDefault(item =>
            item.FusionActorNumber == fusionActorNumber && item.DisconnectedAtUtc == null);
        if (player is null)
            return Failure<MatchPlayerEntitlementsResponse>(
                "Player is not bound to this match", ErrorCodes.MatchPlayerBindingConflict);

        var cutoff = match.Status == MatchAuthorityStatus.InMatch ? match.StartedAtUtc ?? UtcNow() : UtcNow();
        var itemIds = await _db.InventoryItems.AsNoTracking()
            .Where(item => item.UserId == player.UserId &&
                (item.ExpiresAtUtc == null || item.AcquiredAtUtc <= cutoff && item.ExpiresAtUtc > cutoff ||
                 _db.PurchaseTransactions.Any(purchase => purchase.UserId == player.UserId &&
                     purchase.ShopItemId == item.ShopItemId && purchase.CreatedAtUtc <= cutoff &&
                     purchase.ExpiresAtUtc > cutoff)))
            .Select(item => item.ShopItemId)
            .ToArrayAsync(cancellationToken);
        return ServiceResult<MatchPlayerEntitlementsResponse>.Success(new MatchPlayerEntitlementsResponse
        {
            UserId = player.UserId,
            ShopItemIds = itemIds
        });
    }

    public Task<ServiceResult<MatchAuthorityResponse>> RenewLeaseAsync(Guid hostUserId, Guid matchId, CancellationToken cancellationToken) =>
        WithMatchLockAsync(matchId, () => RenewLeaseAsyncCore(hostUserId, matchId, cancellationToken), cancellationToken);

    private async Task<ServiceResult<MatchAuthorityResponse>> RenewLeaseAsyncCore(
        Guid hostUserId,
        Guid matchId,
        CancellationToken cancellationToken)
    {
        var match = await _db.MatchAuthorityBindings
            .SingleOrDefaultAsync(item => item.MatchId == matchId, cancellationToken);
        var authorityFailure = ValidateActiveHost(match, hostUserId);
        if (authorityFailure is not null)
        {
            return Failure<MatchAuthorityResponse>(authorityFailure.Value.Message, authorityFailure.Value.Code);
        }

        var now = UtcNow();
        var renewedUntil = now.AddSeconds(_settings.LeaseLifetimeSeconds);
        if (match!.LeaseExpiresAtUtc < renewedUntil) match.LeaseExpiresAtUtc = renewedUntil;
        match.UpdatedAtUtc = now;
        await _db.SaveChangesAsync(cancellationToken);
        return ServiceResult<MatchAuthorityResponse>.Success(Map(match), "Match authority lease renewed");
    }

    public Task<ServiceResult<MatchAuthorityResponse>> StartAsync(
        Guid hostUserId,
        Guid matchId,
        CancellationToken cancellationToken) =>
        StartAsync(hostUserId, matchId, cancellationToken, null);

    public Task<ServiceResult<MatchAuthorityResponse>> StartAsync(Guid hostUserId, Guid matchId,
        CancellationToken cancellationToken, StartMatchAuthorityRequest? request) =>
        WithMatchLockAsync(matchId,
            () => StartCoreAsync(hostUserId, matchId, cancellationToken, request, null),
            cancellationToken);

    public Task<ServiceResult<MatchAuthorityResponse>> StartV2Async(
        Guid hostUserId,
        Guid matchId,
        StartMatchV2Request request,
        CancellationToken cancellationToken) =>
        WithMatchLockAsync(matchId,
            () => StartCoreAsync(hostUserId, matchId, cancellationToken, null, request),
            cancellationToken);

    private async Task<ServiceResult<MatchAuthorityResponse>> StartCoreAsync(Guid hostUserId, Guid matchId,
        CancellationToken cancellationToken, StartMatchAuthorityRequest? legacyRequest,
        StartMatchV2Request? v2Request)
    {
        var isV2 = v2Request is not null;
        var mapId = (v2Request?.MapId ?? legacyRequest?.MapId)?.Trim();
        var difficulty = (v2Request?.Difficulty ?? legacyRequest?.Difficulty)?.Trim().ToUpperInvariant();
        var mode = v2Request?.ResolutionMode?.Trim().ToUpperInvariant();
        if (mode == "ADAPTIVE" && (mapId != "SciFi" || difficulty != "NORMAL"))
            mode = "FIXED";
        var source = v2Request?.BalanceSource?.Trim().ToUpperInvariant();
        var autoSource = source == "AUTO";
        var protocol = v2Request?.BalanceProtocolVersion?.Trim();
        var prepare = v2Request?.PrepareBalance == true;
        var buildVersion = v2Request?.GameVersion?.Trim();
        var practice = (v2Request?.Practice ?? legacyRequest?.Practice) == true;

        MatchAuthorityBinding? match = await _db.MatchAuthorityBindings.Include(item => item.Players)
            .SingleOrDefaultAsync(item => item.MatchId == matchId, cancellationToken);
        bool purposeConflict = match?.MatchPurpose is not null &&
            practice != (match.MatchPurpose == MatchEligibility.Practice);
        if (match is not null && (await IsRoomClosedAsync(match, cancellationToken)
            || await IsRoomPublicationPendingAsync(match, cancellationToken)))
            return Failure<MatchAuthorityResponse>("Room is closed or publication is pending", ErrorCodes.MatchAuthorityForbidden);
        if (_requireRewardIntegrityClient && !practice && match?.Status == MatchAuthorityStatus.Lobby &&
            ValidateActiveHost(match, hostUserId) is null &&
            (v2Request?.SupportsRewardIntegrity ?? legacyRequest?.SupportsRewardIntegrity) != true)
            return Failure<MatchAuthorityResponse>(
                "Cập nhật ECHO PROTOCOL Windows từ trang tải chính thức để bắt đầu trận có thưởng. Update the Windows client before starting a rewarded match.",
                ErrorCodes.MatchClientUpdateRequired);
        if (isV2)
        {
            var existingFailure = ValidateActiveHost(match, hostUserId);
            if (existingFailure is not null)
                return Failure<MatchAuthorityResponse>(existingFailure.Value.Message, existingFailure.Value.Code);

            if (match!.Status == MatchAuthorityStatus.InMatch)
            {
                if (purposeConflict || match.MapId != mapId || match.Difficulty != difficulty
                    || (!prepare && match.ResolutionMode != mode)
                    || (match.BalanceBuildVersion != null && match.BalanceBuildVersion != buildVersion)
                    || (autoSource ? match.BalanceSource is not ("LOCAL" or "REMOTE_FIXED") : match.BalanceSource != source)
                    || match.BalanceProtocolVersion != protocol)
                    return Failure<MatchAuthorityResponse>(
                        "Locked match context differs from the request", ErrorCodes.MatchSessionConflict);

                return ServiceResult<MatchAuthorityResponse>.Success(Map(match), "Match already started");
            }
        }
        else if (match?.Status == MatchAuthorityStatus.InMatch && match.BalanceProtocolVersion is not null)
        {
            var existingFailure = ValidateActiveHost(match, hostUserId);
            if (existingFailure is not null)
                return Failure<MatchAuthorityResponse>(existingFailure.Value.Message, existingFailure.Value.Code);
            return Failure<MatchAuthorityResponse>(
                "Legacy request conflicts with locked V2 match context", ErrorCodes.MatchSessionConflict);
        }

        if ((mapId is null) != (difficulty is null)
            || (mapId is not null && !LeaderboardCatalog.IsKnownMap(mapId) && !MatchContentCatalog.IsSalvage(mapId))
            || (difficulty is not null && !LeaderboardCatalog.IsKnownDifficulty(difficulty)))
        {
            return Failure<MatchAuthorityResponse>(
                "Map and difficulty must be supplied together with supported values",
                ErrorCodes.ValidationError);
        }

        if (isV2 && (mapId is null || difficulty is null
            || mode is not ("FIXED" or "ADAPTIVE")
            || source is not ("LOCAL" or "REMOTE_FIXED" or "AUTO")
            || (prepare && (!autoSource || string.IsNullOrEmpty(buildVersion) || mode != "FIXED"))
            || (source is "REMOTE_FIXED" or "AUTO" && mode != "FIXED" && match?.BalanceBuildVersion == null)
            || (source == "REMOTE_FIXED" && (!MatchContentCatalog.Entries.Any(x => x.Map == mapId) ||
                (mapId == "Scene_B" && (v2Request?.SupportsGameplayTuning != true || string.IsNullOrWhiteSpace(v2Request.GameVersion)))))))
        {
            return Failure<MatchAuthorityResponse>(
                "Invalid Remote Fixed start context", ErrorCodes.ValidationError);
        }

        if (MatchContentCatalog.IsSalvage(mapId) && isV2 && (mode != "FIXED" || source != "LOCAL" || prepare))
            return Failure<MatchAuthorityResponse>("Salvage Core requires local fixed rules", ErrorCodes.ValidationError);

        var authorityFailure = ValidateActiveHost(match, hostUserId);
        if (authorityFailure is not null)
        {
            return Failure<MatchAuthorityResponse>(authorityFailure.Value.Message, authorityFailure.Value.Code);
        }
        if (purposeConflict)
            return Failure<MatchAuthorityResponse>("Locked match purpose differs from the request", ErrorCodes.MatchSessionConflict);

        if (match!.Status == MatchAuthorityStatus.InMatch)
        {
            if (isV2)
            {
                if (match.MapId != mapId || match.Difficulty != difficulty
                    || match.ResolutionMode != mode || match.BalanceSource != source
                    || match.BalanceProtocolVersion != protocol)
                    return Failure<MatchAuthorityResponse>(
                        "Locked match context differs from the request", ErrorCodes.MatchSessionConflict);
            }
            else if (match.BalanceProtocolVersion is not null ||
                     (mapId is not null && (match.MapId != mapId || match.Difficulty != difficulty)))
                return Failure<MatchAuthorityResponse>(
                    "Legacy request conflicts with locked match context", ErrorCodes.MatchSessionConflict);

            return ServiceResult<MatchAuthorityResponse>.Success(Map(match), "Match already started");
        }

        if (await GameAnnouncementService.IsMatchAdmissionPausedAsync(_db, UtcNow(), cancellationToken))
            return Failure<MatchAuthorityResponse>(GameAnnouncementService.MatchAdmissionPausedMessage, ErrorCodes.MatchAdmissionPaused);

        if (isV2 && protocol != RemoteFixedBalanceContract.ProtocolVersion)
            return Failure<MatchAuthorityResponse>(
                "Unsupported balance protocol version", ErrorCodes.ValidationError);

        if (match.Players.Count(item => item.DisconnectedAtUtc is null) < 1)
        {
            return Failure<MatchAuthorityResponse>(
                "At least one bound player is required to start",
                ErrorCodes.ValidationError);
        }

        RemoteFixedBalanceVersion? selected = null;
        bool pinned = match.BalanceBuildVersion != null;
        if (pinned)
        {
            if (!isV2 || !autoSource || match.MapId != mapId || match.Difficulty != difficulty ||
                match.BalanceBuildVersion != buildVersion || match.BalanceProtocolVersion != protocol)
                return Failure<MatchAuthorityResponse>("Locked balance context differs from the request", ErrorCodes.MatchSessionConflict);
            if (prepare)
                return ServiceResult<MatchAuthorityResponse>.Success(Map(match), "Balance already locked");
            if (mode != match.ResolutionMode && !(mode == "FIXED" && match.ResolutionMode == "ADAPTIVE" &&
                await _db.ScenarioDecisions.AnyAsync(x => x.MatchId == matchId && x.IsCurrent && x.UsedFixedFallback, cancellationToken)))
                return Failure<MatchAuthorityResponse>("Locked resolution mode differs from the request", ErrorCodes.MatchSessionConflict);
        }
        else if ((prepare || !string.IsNullOrEmpty(buildVersion)) &&
                 !_settings.RemoteFixedGameVersions.Contains(buildVersion!, StringComparer.Ordinal))
        {
            return Failure<MatchAuthorityResponse>("Unity build is no longer supported", ErrorCodes.BalanceSnapshotInvalid);
        }
        else if (source == "REMOTE_FIXED" || autoSource)
        {
            if (!_settings.EnableRemoteFixed && !autoSource)
                return Failure<MatchAuthorityResponse>("Remote Fixed is disabled", ErrorCodes.BalanceDisabled);

            if (_settings.EnableRemoteFixed)
                selected = await _db.RemoteFixedBalanceVersions.AsNoTracking().SingleOrDefaultAsync(item =>
                    item.IsActive && item.MapId == mapId && item.Difficulty == difficulty &&
                    item.ProtocolVersion == protocol, cancellationToken);
            if (selected is null && !autoSource)
                return Failure<MatchAuthorityResponse>("No active Remote Fixed Balance version", ErrorCodes.BalanceVersionUnavailable);

            source = selected is null ? "LOCAL" : "REMOTE_FIXED";
        }

        if (selected is not null)
        {
            if (!RemoteFixedBalanceContract.IsValidSnapshot(selected.SnapshotJson, mapId) ||
                !string.Equals(RemoteFixedBalanceContract.ComputeHash(selected.SnapshotJson),
                    selected.ContentHash, StringComparison.Ordinal))
                return Failure<MatchAuthorityResponse>("Remote Fixed Balance snapshot is invalid", ErrorCodes.BalanceSnapshotInvalid);
            var snapshotBuild = RemoteFixedBalanceContract.GameVersion(selected.SnapshotJson);
            bool requiresStandardRfb2 = RemoteFixedBalanceContract.UsesGameplayTuning(selected.SnapshotJson)
                && (v2Request is not { SupportsGameplayTuning: true, SupportsStandardRfb2: true });
            bool differentSupportedBuild = snapshotBuild is not null && snapshotBuild != buildVersion &&
                (snapshotBuild == "0.1.0" || _settings.RemoteFixedGameVersions.Contains(snapshotBuild, StringComparer.Ordinal)) &&
                _settings.RemoteFixedGameVersions.Contains(buildVersion!, StringComparer.Ordinal);
            if (autoSource && (requiresStandardRfb2 || differentSupportedBuild))
            {
                selected = null;
                source = "LOCAL";
            }
        }

        if (selected is not null)
        {
            if (RemoteFixedBalanceContract.UsesGameplayTuning(selected.SnapshotJson) &&
                v2Request is not { SupportsGameplayTuning: true, SupportsStandardRfb2: true })
                return Failure<MatchAuthorityResponse>("This balance version requires a game build with standard RFB-2 support", ErrorCodes.BalanceSnapshotInvalid);
            if ((prepare && !_settings.RemoteFixedGameVersions.Contains(buildVersion!, StringComparer.Ordinal)) ||
                (RemoteFixedBalanceContract.GameVersion(selected.SnapshotJson) is { } build &&
                 (build != v2Request?.GameVersion || !_settings.RemoteFixedGameVersions.Contains(build))))
                return Failure<MatchAuthorityResponse>("Unity build does not match the selected content version", ErrorCodes.BalanceSnapshotInvalid);
        }

        var now = UtcNow();
        if (!pinned)
        {
            match.MapId = mapId;
            match.Difficulty = difficulty;
            match.BalanceSource = source;
            match.BalanceProtocolVersion = protocol;
            match.BalanceVersion = selected?.Version;
            match.BalanceHash = selected?.ContentHash;
            match.MatchDataPolicy = MatchContentCatalog.IsSalvage(mapId)
                ? RemoteFixedBalanceContract.TestOnly : RemoteFixedBalanceContract.Standard;
        }
        match.MatchPurpose ??= practice ? MatchEligibility.Practice
            : match.MatchDataPolicy == RemoteFixedBalanceContract.TestOnly && !MatchContentCatalog.IsSalvage(mapId)
                ? MatchEligibility.Qa
                : MatchEligibility.Production;
        if (prepare)
        {
            var configuration = v2Request?.SupportsRelativeAdaptiveV02 == true && _pilot.Enabled &&
                mapId == "SciFi" && difficulty == "NORMAL"
                ? await AdaptiveConfigurationService.LatestAsync(_db, buildVersion!, cancellationToken) : null;
            var adaptive = configuration == null ? null : AdaptiveConfigurationService.Read(configuration);
            match.BalanceBuildVersion = buildVersion;
            match.ResolutionMode = adaptive?.Enabled == true ? "ADAPTIVE" : "FIXED";
            match.AdaptivePolicyConfigVersion = match.ResolutionMode == "ADAPTIVE" ? configuration!.Version : null;
            match.UpdatedAtUtc = now;
            await _db.SaveChangesAsync(cancellationToken);
            return ServiceResult<MatchAuthorityResponse>.Success(Map(match), "Balance locked");
        }
        match.ResolutionMode = mode;
        foreach (var player in match.Players)
        {
            player.Participated = player.DisconnectedAtUtc == null;
            player.GameplayDisconnectedMilliseconds = 0;
        }
        var rewardConfiguration = await _db.RewardConfigurations.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == RewardConfiguration.SharedId, cancellationToken)
            ?? new RewardConfiguration { PolicyKey = RewardPolicyV3.PolicyVersion };
        if (rewardConfiguration.PolicyKey is not ("REWARD_V1" or "REWARD_V2" or "REWARD_V3"))
            return Failure<MatchAuthorityResponse>("Unsupported reward policy", ErrorCodes.ValidationError);
        if (rewardConfiguration.PolicyKey == "REWARD_V3" && !rewardConfiguration.HasValidV3Settings())
            return Failure<MatchAuthorityResponse>("Invalid V3 reward configuration", ErrorCodes.ValidationError);
        // Older start requests have no authoritative map/difficulty. Preserve V2 for
        // those clients instead of creating a V3 match that cannot be rewarded.
        if (rewardConfiguration.PolicyKey == "REWARD_V3" && mapId is null)
        {
            rewardConfiguration.PolicyKey = RewardPolicyV2.PolicyVersion;
            rewardConfiguration.LossCapCreditsPerMinute = 2m;
            rewardConfiguration.LossExperiencePerMinute = 1;
        }
        match.RewardPolicyVersion = rewardConfiguration.PolicyKey;
        match.ProgressionPolicyVersion = rewardConfiguration.PolicyKey == "REWARD_V3"
            ? ProgressionPolicyV3.PolicyVersion : rewardConfiguration.PolicyKey == "REWARD_V2"
            ? "PROGRESSION_V2" : ProgressionPolicyV1.PolicyVersion;
        match.RewardConfigurationJson = System.Text.Json.JsonSerializer.Serialize(rewardConfiguration);
        if(MatchContentCatalog.IsSalvage(mapId))
        {
            bool daily = legacyRequest?.SupportsSalvageDaily == true;
            if (daily && legacyRequest?.SupportsSalvageRunRules == true)
            {
                match.SalvageRulesVersion = await _db.RemoteFixedBalanceVersions.AsNoTracking()
                    .Where(x => x.MapId == MatchContentCatalog.SalvageMap && x.ProtocolVersion == SalvageRunRules.Protocol && x.IsActive)
                    .Select(x => x.Version).SingleOrDefaultAsync(cancellationToken) ?? SalvageRunRules.Day30Version;
            }
            match.RewardPolicyVersion = daily ? SalvageDailyRewardPolicy.PolicyVersion : SalvageRewardPolicy.PolicyVersion;
            match.ProgressionPolicyVersion = daily ? SalvageDailyProgressionPolicy.PolicyVersion : SalvageProgressionPolicy.PolicyVersion;
            match.RewardConfigurationJson = daily
                ? "{\"policy\":\"SALVAGE_DAILY_V2\",\"creditsPerDay\":15,\"xpPerDay\":35,\"maximumCredits\":200,\"maximumXp\":500,\"minimumSecondsPerDay\":120}"
                : "{\"policy\":\"SALVAGE_REWARD_V1\",\"creditsPerLevel\":40,\"xpPerLevel\":100,\"maximumPaidLevels\":5,\"minimumSecondsPerLevel\":180}";
        }
        if (match.MatchPurpose == MatchEligibility.Production &&
            _settings.AllowRewardedDemos &&
            (_settings.RewardedDemosWithoutExpiry ||
             (_settings.RewardedDemosUntilUtc is { } demoEnds && now < demoEnds.UtcDateTime)))
            MatchEligibility.AllowDemoRewards(match);

        match.Status = MatchAuthorityStatus.InMatch;
        match.StartedAtUtc ??= now;
        // Unity scene loading can pause host heartbeats; resume the normal lease on the next renewal.
        match.LeaseExpiresAtUtc = now.AddSeconds(_settings.LeaseLifetimeSeconds * 2);
        var pendingPreMatch = await _db.AEDV02Decisions.Where(x => x.MatchId == matchId && x.HostUserId == hostUserId &&
            x.DecisionPoint == "PRE_MATCH" && x.ApprovalStatus == "APPROVED" && x.ApplyStatus == "PENDING").ToListAsync(cancellationToken);
        foreach (var decision in pendingPreMatch) decision.ExpiresAtUtc = match.LeaseExpiresAtUtc;
        match.UpdatedAtUtc = now;
        await _db.SaveChangesAsync(cancellationToken);
        return ServiceResult<MatchAuthorityResponse>.Success(Map(match), "Match started");
    }

    public async Task<ServiceResult<LockedBalanceResponse>> GetLockedBalanceAsync(
        Guid userId,
        Guid matchId,
        CancellationToken cancellationToken)
    {
        var match = await _db.MatchAuthorityBindings.AsNoTracking().Include(item => item.Players)
            .SingleOrDefaultAsync(item => item.MatchId == matchId, cancellationToken);
        if (match is null)
            return Failure<LockedBalanceResponse>("Match not found", ErrorCodes.MatchNotFound);

        if (match.HostUserId != userId && !match.Players.Any(item => item.UserId == userId && item.Participated))
            return Failure<LockedBalanceResponse>("Not authorized for this match", ErrorCodes.MatchAuthorityForbidden);

        if (match.BalanceSource != "REMOTE_FIXED" || match.BalanceVersion is null ||
            match.BalanceHash is null || match.BalanceProtocolVersion is null)
            return Failure<LockedBalanceResponse>("Match has no Remote Fixed Balance", ErrorCodes.BalanceNotRemoteFixed);

        var version = await _db.RemoteFixedBalanceVersions.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Version == match.BalanceVersion, cancellationToken);
        if (version is null || version.MapId != match.MapId || version.Difficulty != match.Difficulty ||
            version.ProtocolVersion != match.BalanceProtocolVersion ||
            !RemoteFixedBalanceContract.IsValidSnapshot(version.SnapshotJson, version.MapId) ||
            !string.Equals(RemoteFixedBalanceContract.ComputeHash(version.SnapshotJson), match.BalanceHash, StringComparison.Ordinal) ||
            !string.Equals(version.ContentHash, match.BalanceHash, StringComparison.Ordinal))
            return Failure<LockedBalanceResponse>("Locked balance snapshot is invalid", ErrorCodes.BalanceSnapshotInvalid);

        return ServiceResult<LockedBalanceResponse>.Success(new LockedBalanceResponse
        {
            MatchId = matchId,
            BalanceVersion = version.Version,
            BalanceHash = match.BalanceHash,
            BalanceProtocolVersion = version.ProtocolVersion,
            SnapshotPayloadBase64 = Convert.ToBase64String(RemoteFixedBalanceContract.GetBytes(version.SnapshotJson))
        });
    }

    public Task<ServiceResult<MatchPlayerBindingResponse>> MarkPlayerDisconnectedAsync(
        Guid hostUserId,
        Guid matchId,
        int fusionActorNumber,
        Guid expectedUserId,
        CancellationToken cancellationToken) =>
        WithMatchLockAsync(matchId, () => MarkPlayerDisconnectedAsyncCore(hostUserId, matchId, fusionActorNumber, expectedUserId, cancellationToken), cancellationToken);

    public Task<ServiceResult<bool>> RecordConnectionObservationAsync(Guid userId, Guid matchId,
        MatchConnectionObservationRequest request, CancellationToken ct) => WithMatchLockAsync(matchId, async () =>
    {
        if (request.EventId == Guid.Empty || request.Kind is not (MatchConnectionKind.PlayerLeft
            or MatchConnectionKind.HandoffSnapshotFailed or MatchConnectionKind.HandoffAuthorityRejected
            or MatchConnectionKind.HandoffRestoreFailed))
            return Failure<bool>("Invalid connection observation", ErrorCodes.ValidationError);

        var roster = await _db.MatchPlayerBindings.AsNoTracking()
            .Where(player => player.MatchId == matchId && player.UserId == userId && player.Participated
                && player.KickedAtUtc == null && player.Match!.StartedAtUtc != null)
            .Select(player => new { player.Match!.Status, player.Match.EndedAtUtc, player.Match.LeaseExpiresAtUtc, player.Match.HostUserId })
            .SingleOrDefaultAsync(ct);
        if (roster is null || request.Kind == MatchConnectionKind.HandoffSnapshotFailed && roster.HostUserId != userId)
            return Failure<bool>("Only a participant of the started match can report observations", ErrorCodes.MatchAuthorityForbidden);

        var observations = _db.MatchConnectionEvents.Where(item => item.MatchId == matchId && item.UserId == userId);
        var previous = await observations.AsNoTracking().SingleOrDefaultAsync(item => item.EventId == request.EventId, ct);
        if (previous != null)
            return previous.Kind == request.Kind
                ? ServiceResult<bool>.Success(true)
                : Failure<bool>("Observation identifier was already used", ErrorCodes.MatchPlayerBindingConflict);

        var now = UtcNow();
        var lastRelevantTime = roster.Status == MatchAuthorityStatus.Ended ? roster.EndedAtUtc : roster.LeaseExpiresAtUtc;
        if (lastRelevantTime == null || lastRelevantTime < now.AddMinutes(-5))
            return Failure<bool>("Observation window has ended", ErrorCodes.MatchAlreadyEnded);

        if (await observations.CountAsync(item => item.Kind == MatchConnectionKind.PlayerLeft
            || item.Kind == MatchConnectionKind.HandoffSnapshotFailed || item.Kind == MatchConnectionKind.HandoffAuthorityRejected
            || item.Kind == MatchConnectionKind.HandoffRestoreFailed, ct) >= 64)
            return Failure<bool>("Too many observations for this participant", ErrorCodes.ValidationError);

        AddConnectionEvent(matchId, userId, request.Kind.Value, now, request.EventId);
        await _db.SaveChangesAsync(ct);
        return ServiceResult<bool>.Success(true);
    }, ct);

    public Task<ServiceResult<bool>> RecordClientTimingAsync(Guid userId, Guid matchId,
        MatchClientTimingRequest request, CancellationToken ct) => WithMatchLockAsync(matchId, async () =>
    {
        if (request.AttemptId == Guid.Empty || request.Kind is null || !Enum.IsDefined(request.Kind.Value)
            || (request.Outcome == null ? request.DurationMilliseconds != null
                : !Enum.IsDefined(request.Outcome.Value) || request.DurationMilliseconds is null or < 0 or > 900000))
            return Failure<bool>("Invalid match timing", ErrorCodes.ValidationError);

        var now = UtcNow();
        var player = await _db.MatchPlayerBindings.AsNoTracking()
            .Where(item => item.MatchId == matchId && item.UserId == userId && item.Participated
                && item.Match!.StartedAtUtc != null)
            .Select(item => new { item.KickedAtUtc, item.Match!.EndedAtUtc, item.Match.LeaseExpiresAtUtc })
            .SingleOrDefaultAsync(ct);
        if (player == null)
            return Failure<bool>("Only a participant may report match timings", ErrorCodes.MatchAuthorityForbidden);

        var timings = _db.MatchClientTimings.Where(item => item.MatchId == matchId && item.UserId == userId);
        var row = await timings.SingleOrDefaultAsync(item => item.AttemptId == request.AttemptId, ct);
        if (row != null && (row.Kind != request.Kind || row.FinishedAtUtc != null
                && request.Outcome != null && (row.Outcome != request.Outcome || row.DurationMilliseconds != request.DurationMilliseconds)))
            return Failure<bool>("Timing identifier was already used", ErrorCodes.MatchPlayerBindingConflict);
        if (row?.FinishedAtUtc != null || row != null && request.Outcome == null)
            return ServiceResult<bool>.Success(true);

        if (player.KickedAtUtc != null || (player.EndedAtUtc ?? player.LeaseExpiresAtUtc) < now.AddMinutes(-5))
            return Failure<bool>("The timing window has ended", ErrorCodes.MatchAlreadyEnded);

        Guid? reconnectEvidence = null;
        if (request.Kind == MatchClientTimingKind.Reconnect && request.Outcome == MatchClientTimingOutcome.Succeeded)
        {
            var earliest = now.AddMilliseconds(-request.DurationMilliseconds!.Value).AddSeconds(-30);
            if (row?.StartedAtUtc is { } started && started.AddSeconds(-3) > earliest)
                earliest = started.AddSeconds(-3);

            reconnectEvidence = await _db.MatchConnectionEvents.AsNoTracking()
                .Where(item => item.MatchId == matchId && item.UserId == userId
                    && item.Kind == MatchConnectionKind.PlayerReconnected
                    && item.RecordedAtUtc >= earliest && item.RecordedAtUtc <= now
                    && !timings.Any(timing => timing.ReconnectEvidenceEventId == item.EventId))
                .OrderByDescending(item => item.RecordedAtUtc).ThenBy(item => item.EventId)
                .Select(item => (Guid?)item.EventId).FirstOrDefaultAsync(ct);
            if (reconnectEvidence == null)
                return Failure<bool>("The authority has not confirmed a reconnect for this timing", ErrorCodes.MatchAuthorityForbidden);
        }

        if (row == null)
        {
            if (await timings.CountAsync(ct) >= 128)
                return Failure<bool>("Too many timings for this participant", ErrorCodes.ValidationError);

            row = new MatchClientTiming
            {
                MatchId = matchId, UserId = userId, AttemptId = request.AttemptId, Kind = request.Kind.Value,
                RecordedAtUtc = now, StartedAtUtc = request.Outcome == null ? now : null
            };
            _db.MatchClientTimings.Add(row);
        }
        if (request.Outcome != null)
        {
            row.FinishedAtUtc = now;
            row.Outcome = request.Outcome;
            row.DurationMilliseconds = request.DurationMilliseconds;
            row.ReconnectEvidenceEventId = reconnectEvidence;
        }
        await _db.SaveChangesAsync(ct);
        return ServiceResult<bool>.Success(true);
    }, ct);

    private void AddConnectionEvent(Guid matchId, Guid userId, MatchConnectionKind kind, DateTime now, Guid? eventId = null)
    {
        _db.MatchConnectionEvents.Add(new MatchConnectionEvent
        {
            MatchId = matchId, UserId = userId, EventId = eventId ?? Guid.NewGuid(), Kind = kind, RecordedAtUtc = now
        });
    }

    private async Task<ServiceResult<MatchPlayerBindingResponse>> MarkPlayerDisconnectedAsyncCore(
        Guid hostUserId,
        Guid matchId,
        int fusionActorNumber,
        Guid expectedUserId,
        CancellationToken cancellationToken)
    {
        if (fusionActorNumber < 1 || expectedUserId == Guid.Empty)
        {
            return Failure<MatchPlayerBindingResponse>(
                "An expected bound user is required for disconnect",
                ErrorCodes.MatchPlayerBindingConflict);
        }

        var match = await _db.MatchAuthorityBindings.Include(item => item.Players)
            .SingleOrDefaultAsync(item => item.MatchId == matchId, cancellationToken);
        var authorityFailure = ValidateActiveHost(match, hostUserId);
        if (authorityFailure is not null)
        {
            return Failure<MatchPlayerBindingResponse>(authorityFailure.Value.Message, authorityFailure.Value.Code);
        }

        var player = match!.Players.SingleOrDefault(item =>
            item.FusionActorNumber == fusionActorNumber
            && item.DisconnectedAtUtc == null);
        if (player is null)
        {
            return Failure<MatchPlayerBindingResponse>("Player binding not found", ErrorCodes.NotFound);
        }

        if (player.UserId != expectedUserId)
        {
            return Failure<MatchPlayerBindingResponse>(
                "Fusion actor no longer belongs to the expected player",
                ErrorCodes.MatchPlayerBindingConflict);
        }

        var now = UtcNow();

        if (_db.Database.IsRelational())
        {
            // Use a single conditional SQL UPDATE: a rebind to another user,
            // Host transfer, or expired lease between SELECT and UPDATE must
            // not disconnect the new roster owner.
            var affected = await _db.MatchPlayerBindings
                .Where(item => item.MatchId == matchId
                    && item.FusionActorNumber == fusionActorNumber
                    && item.UserId == expectedUserId
                    && item.DisconnectedAtUtc == null
                    && _db.MatchAuthorityBindings.Any(binding =>
                        binding.MatchId == matchId
                        && binding.HostUserId == hostUserId
                        && binding.Status != MatchAuthorityStatus.Ended
                        && binding.LeaseExpiresAtUtc > now))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.DisconnectedAtUtc, (DateTime?)now)
                    .SetProperty(item => item.LastSeenAtUtc, now)
                    .SetProperty(item => item.HadGameplayDisconnect,
                        item => item.HadGameplayDisconnect || match.Status == MatchAuthorityStatus.InMatch),
                    cancellationToken);

            if (affected != 1)
            {
                return Failure<MatchPlayerBindingResponse>(
                    "Disconnect rejected because the roster binding changed",
                    ErrorCodes.MatchPlayerBindingConflict);
            }

            // ExecuteUpdate bypasses EF change tracking; refresh this object
            // so the API response reports the committed disconnect state.
            player.DisconnectedAtUtc = now;
            player.LastSeenAtUtc = now;
            _db.Entry(player).Property(item => item.DisconnectedAtUtc).OriginalValue = now;
            _db.Entry(player).Property(item => item.LastSeenAtUtc).OriginalValue = now;
        }
        else
        {
            // Unit-test in-memory provider does not support ExecuteUpdate.
            player.DisconnectedAtUtc = now;
            player.LastSeenAtUtc = now;
            if (match.Status == MatchAuthorityStatus.InMatch) player.HadGameplayDisconnect = true;
        }

        if (match.Status == MatchAuthorityStatus.InMatch && player.Participated && player.KickedAtUtc is null)
            AddConnectionEvent(matchId, player.UserId, MatchConnectionKind.PlayerDisconnected, now);

        if (match.Players.All(item => item.DisconnectedAtUtc.HasValue))
        {
            match.Status = MatchAuthorityStatus.Ended;
            match.EndedAtUtc = now;
            match.UpdatedAtUtc = now;
            match.LeaseExpiresAtUtc = now;
        }

        await _db.SaveChangesAsync(cancellationToken);
        return ServiceResult<MatchPlayerBindingResponse>.Success(Map(player), "Player marked disconnected");
    }

    public Task<ServiceResult<MatchAuthorityResponse>> EndAsync(
        Guid hostUserId,
        Guid matchId,
        EndMatchAuthorityRequest request,
        CancellationToken cancellationToken) =>
        WithMatchLockAsync(matchId, () => EndAsyncCore(hostUserId, matchId, request, cancellationToken), cancellationToken);

    private async Task<ServiceResult<MatchAuthorityResponse>> EndAsyncCore(
        Guid hostUserId,
        Guid matchId,
        EndMatchAuthorityRequest request,
        CancellationToken cancellationToken)
    {
        var match = await _db.MatchAuthorityBindings
            .SingleOrDefaultAsync(item => item.MatchId == matchId, cancellationToken);
        if (match is null)
        {
            return Failure<MatchAuthorityResponse>("Match not found", ErrorCodes.MatchNotFound);
        }

        if (match.HostUserId != hostUserId)
        {
            return Failure<MatchAuthorityResponse>("Only the bound Host can end this match", ErrorCodes.MatchAuthorityForbidden);
        }

        if (match.Status != MatchAuthorityStatus.Ended)
        {
            var now = UtcNow();
            match.Status = MatchAuthorityStatus.Ended;
            match.EndedAtUtc = now;
            match.UpdatedAtUtc = now;
            await _db.SaveChangesAsync(cancellationToken);
        }

        return ServiceResult<MatchAuthorityResponse>.Success(Map(match), "Match authority ended");
    }

    public async Task<bool> CanSubmitTelemetryAsync(
        Guid submittingUserId,
        Guid matchId,
        Guid eventUserId,
        CancellationToken cancellationToken)
    {
        var now = UtcNow();
        var cutoff = now.AddHours(-_settings.TelemetryDelegationRetentionHours);
        return await _db.MatchAuthorityBindings.AsNoTracking().AnyAsync(
            match => match.MatchId == matchId
                && match.HostUserId == submittingUserId
                && (match.Status != MatchAuthorityStatus.Ended
                    ? match.LeaseExpiresAtUtc > now
                    : match.EndedAtUtc >= cutoff)
                && match.Players.Any(player => player.UserId == eventUserId),
            cancellationToken);
    }

    public async Task<bool> CanSubmitSystemTelemetryAsync(
        Guid submittingUserId,
        Guid matchId,
        CancellationToken cancellationToken)
    {
        var now = UtcNow();
        var cutoff = now.AddHours(-_settings.TelemetryDelegationRetentionHours);
        return await _db.MatchAuthorityBindings.AsNoTracking().AnyAsync(
            match => match.MatchId == matchId
                && match.HostUserId == submittingUserId
                && (match.Status != MatchAuthorityStatus.Ended
                    ? match.LeaseExpiresAtUtc > now
                    : match.EndedAtUtc >= cutoff),
            cancellationToken);
    }

    private (string Message, string Code)? ValidateJoinable(
        MatchAuthorityBinding? match,
        string sessionName)
    {
        if (match is null)
        {
            return ("Match not found", ErrorCodes.MatchNotFound);
        }

        if (!string.Equals(match.FusionSessionName, sessionName, StringComparison.Ordinal))
        {
            return ("Fusion session does not match", ErrorCodes.JoinProofInvalid);
        }

        if (match.Status != MatchAuthorityStatus.Lobby
            && match.Status != MatchAuthorityStatus.InMatch)
        {
            return ("Match no longer accepts join proofs", ErrorCodes.MatchAlreadyEnded);
        }

        return match.LeaseExpiresAtUtc <= UtcNow()
            ? ("Match authority lease expired", ErrorCodes.MatchLeaseExpired)
            : null;
    }

    private Task<bool> IsRoomClosedAsync(MatchAuthorityBinding match, CancellationToken ct) =>
        match.RoomSessionId is Guid id
            ? _db.RoomSessions.AsNoTracking().AnyAsync(room => room.Id == id && room.ClosedAtUtc != null, ct)
            : Task.FromResult(false);

    private Task<bool> WasKickedFromRoomAsync(MatchAuthorityBinding match, Guid userId, CancellationToken ct) =>
        match.RoomSessionId is Guid roomId
            ? _db.AdminModerationActions.AsNoTracking().AnyAsync(action => action.Action == "KICK_PLAYER"
                && action.TargetUserId == userId && _db.MatchAuthorityBindings.Any(binding =>
                    binding.MatchId == action.TargetId && binding.RoomSessionId == roomId), ct)
            : Task.FromResult(false);

    private Task<bool> IsRoomPublicationPendingAsync(MatchAuthorityBinding match, CancellationToken ct) =>
        match.RoomSessionId is Guid id
            ? _db.RoomSessions.AsNoTracking().AnyAsync(room => room.Id == id && (room.CurrentMatchId != match.MatchId || room.ActivatedAtUtc == null || !room.MatchPublished), ct)
            : Task.FromResult(false);

    private (string Message, string Code)? ValidateActiveHost(
        MatchAuthorityBinding? match,
        Guid hostUserId)
    {
        if (match is null)
        {
            return ("Match not found", ErrorCodes.MatchNotFound);
        }

        if (match.HostUserId != hostUserId)
        {
            return ("Only the bound Host can perform this operation", ErrorCodes.MatchAuthorityForbidden);
        }

        if (match.Status == MatchAuthorityStatus.Ended)
        {
            return ("Match already ended", ErrorCodes.MatchAlreadyEnded);
        }

        return match.LeaseExpiresAtUtc <= UtcNow()
            ? ("Match authority lease expired", ErrorCodes.MatchLeaseExpired)
            : null;
    }

    private async Task<bool> HasOtherActiveMatchAsync(
        Guid userId,
        Guid? excludedMatchId,
        CancellationToken cancellationToken)
    {
        var now = UtcNow();

        var activeMatches = _db.MatchAuthorityBindings
            .AsNoTracking()
            .Where(match =>
                match.Status != MatchAuthorityStatus.Ended
                && match.LeaseExpiresAtUtc > now
                && (!excludedMatchId.HasValue
                    || match.MatchId != excludedMatchId.Value));

        if (await activeMatches.AnyAsync(
                match => match.HostUserId == userId,
                cancellationToken))
        {
            return true;
        }

        var activeMatchIds = activeMatches.Select(match => match.MatchId);

        return await _db.MatchPlayerBindings
            .AsNoTracking()
            .AnyAsync(
                player =>
                    player.UserId == userId
                    && player.DisconnectedAtUtc == null
                    && activeMatchIds.Contains(player.MatchId),
                cancellationToken);
    }

    private async Task<ServiceResult<T>> WithMatchLockAsync<T>(Guid matchId,
        Func<Task<ServiceResult<T>>> action, CancellationToken cancellationToken, bool lockRoom = false)
    {
        var postgres = _db.Database.IsNpgsql();
        if (!postgres && !(lockRoom && _db.Database.IsRelational())) return await action();
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        if (postgres)
        {
            if (lockRoom)
                await _db.RoomSessions.FromSqlInterpolated(
                    $"SELECT * FROM \"RoomSessions\" WHERE \"Id\" = (SELECT \"RoomSessionId\" FROM \"MatchAuthorityBindings\" WHERE \"MatchId\" = {matchId}) FOR UPDATE")
                    .LoadAsync(cancellationToken);
            await _db.MatchAuthorityBindings.FromSqlInterpolated(
                $"SELECT * FROM \"MatchAuthorityBindings\" WHERE \"MatchId\" = {matchId} FOR UPDATE")
                .LoadAsync(cancellationToken);
        }
        var result = await action();
        if (result.IsSuccess) await transaction.CommitAsync(cancellationToken);
        return result;
    }

    private DateTime UtcNow() => _timeProvider.GetUtcNow().UtcDateTime;

    private static MatchAuthorityResponse Map(MatchAuthorityBinding match) => new()
    {
        MatchId = match.MatchId,
        FusionSessionName = match.FusionSessionName,
        HostUserId = match.HostUserId,
        MaxPlayers = match.MaxPlayers,
        Status = match.Status,
        LeaseExpiresAtUtc = match.LeaseExpiresAtUtc,
        MapId = match.MapId,
        Difficulty = match.Difficulty,
        ResolutionMode = match.ResolutionMode,
        BalanceSource = match.BalanceSource,
        BalanceBuildVersion = match.BalanceBuildVersion,
        BalanceProtocolVersion = match.BalanceProtocolVersion,
        BalanceVersion = match.BalanceVersion,
        BalanceHash = match.BalanceHash,
        MatchDataPolicy = match.MatchDataPolicy,
        MatchPurpose = match.MatchPurpose,
        RewardPolicyVersion = match.RewardPolicyVersion,
        Players = match.Players.Where(player => match.Status != MatchAuthorityStatus.InMatch || player.Participated).Select(player => new MatchRosterPlayerResponse
        {
            UserId = player.UserId,
            Disconnected = player.DisconnectedAtUtc.HasValue,
            Kicked = player.KickedAtUtc.HasValue
        }).ToArray()
    };

    private static MatchPlayerBindingResponse Map(MatchPlayerBinding player) => new()
    {
        UserId = player.UserId,
        FusionActorNumber = player.FusionActorNumber,
        BoundAtUtc = player.BoundAtUtc
    };

    private static ServiceResult<T> Failure<T>(string message, string code) =>
        ServiceResult<T>.Failure(message, code);
}
