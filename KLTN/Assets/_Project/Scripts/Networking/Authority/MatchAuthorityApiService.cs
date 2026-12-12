using System;
using System.Threading.Tasks;
using EchoProtocol.Api;

namespace EchoProtocol.Networking.Authority
{
    public sealed class MatchAuthorityApiService
    {
        private readonly ApiClient _client;

        public MatchAuthorityApiService(ApiClient client)
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));
        }

        public Task<ApiResult<ApiResponse<MatchAuthorityDto>>> CreateAsync(string sessionName, int maxPlayers) =>
            PostAsync<CreateMatchAuthorityRequest, MatchAuthorityDto>(
                "/api/matches/authority",
                new CreateMatchAuthorityRequest
                {
                    fusionSessionName = sessionName,
                    maxPlayers = maxPlayers
                });

        public Task<ApiResult<ApiResponse<JoinProofDto>>> IssueJoinProofAsync(
            Guid matchId, string sessionName, int actorNumber) =>
            PostAsync<IssueJoinProofRequest, JoinProofDto>(
                $"/api/matches/{matchId:D}/join-proofs",
                new IssueJoinProofRequest
                {
                    fusionActorNumber = actorNumber,
                    fusionSessionName = sessionName
                });

        public Task<ApiResult<ApiResponse<MatchPlayerBindingDto>>> BindPlayerAsync(
            Guid matchId, int actorNumber, string proof) =>
            PostAsync<BindMatchPlayerRequest, MatchPlayerBindingDto>(
                $"/api/matches/{matchId:D}/players/bind",
                new BindMatchPlayerRequest
                {
                    fusionActorNumber = actorNumber,
                    joinProof = proof
                });

        public Task<ApiResult<ApiResponse<KickDecisionDto[]>>> GetKickDecisionsAsync(Guid matchId) =>
            GetAsync<KickDecisionDto[]>($"/api/matches/{matchId:D}/kick-decisions");

        public Task<ApiResult<ApiResponse<KickDecisionDto>>> AckKickAsync(Guid matchId, Guid actionId) =>
            PostAsync<EmptyMatchAuthorityRequest, KickDecisionDto>(
                $"/api/matches/{matchId:D}/kick-decisions/{actionId:D}/host-ack",
                new EmptyMatchAuthorityRequest());

        public Task<ApiResult<ApiResponse<RoomSessionDto>>> CreateRoomAsync(
            Guid requestId, string sessionName, string region) =>
            PostAsync<CreateRoomSessionRequest, RoomSessionDto>("/api/rooms",
                new CreateRoomSessionRequest
                {
                    requestId = requestId.ToString("D"),
                    fusionSessionName = sessionName,
                    region = region
                });

        public Task<ApiResult<ApiResponse<RoomSessionDto>>> ActivateRoomAsync(Guid roomId, string region) =>
            PostAsync<ActivateRoomRequest, RoomSessionDto>(
                $"/api/rooms/{roomId:D}/activate", new ActivateRoomRequest { actualRegion = region });

        public Task<ApiResult<ApiResponse<MatchAuthorityDto>>> PrepareRoomMatchAsync(
            Guid roomId, Guid requestId, int maxPlayers) =>
            PostAsync<PrepareRoomMatchRequest, MatchAuthorityDto>(
                $"/api/rooms/{roomId:D}/matches",
                new PrepareRoomMatchRequest { requestId = requestId.ToString("D"), maxPlayers = maxPlayers });

        public Task<ApiResult<ApiResponse<RoomSessionDto>>> ConfirmRoomPublicationAsync(
            Guid roomId, Guid matchId) =>
            PostAsync<EmptyMatchAuthorityRequest, RoomSessionDto>(
                $"/api/rooms/{roomId:D}/matches/{matchId:D}/publication-ack",
                new EmptyMatchAuthorityRequest());

        public Task<ApiResult<ApiResponse<RoomSessionDto>>> SyncRoomHostAsync(Guid roomId, Guid? completedMatchId = null) =>
            PostAsync<EmptyMatchAuthorityRequest, RoomSessionDto>(
                completedMatchId.HasValue ? $"/api/rooms/{roomId:D}/sync-host?completedMatchId={completedMatchId:D}"
                    : $"/api/rooms/{roomId:D}/sync-host", new EmptyMatchAuthorityRequest());

        public Task<ApiResult<ApiResponse<RoomSessionDto>>> RenewRoomLeaseAsync(Guid roomId) =>
            PostAsync<EmptyMatchAuthorityRequest, RoomSessionDto>(
                $"/api/rooms/{roomId:D}/lease", new EmptyMatchAuthorityRequest());

        public Task<ApiResult<ApiResponse<RoomSessionDto>>> ReleaseRoomAsync(Guid roomId) =>
            PostAsync<EmptyMatchAuthorityRequest, RoomSessionDto>(
                $"/api/rooms/{roomId:D}/release", new EmptyMatchAuthorityRequest());

        public Task<ApiResult<ApiResponse<MatchPlayerEntitlementsDto>>> GetPlayerEntitlementsAsync(
            Guid matchId, int actorNumber) =>
            GetAsync<MatchPlayerEntitlementsDto>(
                $"/api/matches/{matchId:D}/players/{actorNumber}/entitlements");

        public Task<ApiResult<ApiResponse<MatchPlayerBindingDto>>> DisconnectPlayerAsync(
            Guid matchId, int actorNumber, Guid expectedUserId) =>
            PostAsync<DisconnectMatchPlayerRequest, MatchPlayerBindingDto>(
                $"/api/matches/{matchId:D}/players/{actorNumber}/disconnect",
                new DisconnectMatchPlayerRequest
                {
                    expectedUserId = expectedUserId.ToString("D")
                });

        public Task<ApiResult<ApiResponse<MatchAuthorityDto>>> TakeoverAsync(
            Guid matchId,
            string sessionName,
            int actorNumber) =>
            PostAsync<TakeoverMatchAuthorityRequest, MatchAuthorityDto>(
                $"/api/matches/{matchId:D}/authority/takeover",
                new TakeoverMatchAuthorityRequest
                {
                    fusionSessionName = sessionName,
                    fusionActorNumber = actorNumber
                });

        public Task<ApiResult<ApiResponse<MatchAuthorityDto>>> RelinquishAsync(Guid matchId) =>
            PostAsync<EmptyMatchAuthorityRequest, MatchAuthorityDto>(
                $"/api/matches/{matchId:D}/authority/relinquish",
                new EmptyMatchAuthorityRequest());

        [Serializable]
        private sealed class ConnectionObservation
        {
            public string eventId;
            public string kind;
        }

        public Task<ApiResult<ApiResponse<bool>>> ReportConnectionAsync(Guid matchId, string kind) =>
            PostAsync<ConnectionObservation, bool>($"/api/matches/{matchId:D}/connection-observations",
                new ConnectionObservation { eventId = Guid.NewGuid().ToString("D"), kind = kind });

        public Task<ApiResult<ApiResponse<MatchAuthorityDto>>> RenewLeaseAsync(Guid matchId) =>
            PostAsync<EmptyMatchAuthorityRequest, MatchAuthorityDto>(
                $"/api/matches/{matchId:D}/lease", new EmptyMatchAuthorityRequest());

        public Task<ApiResult<ApiResponse<MatchAuthorityDto>>> StartAsync(
            Guid matchId, string mapId, string difficulty, bool supportsSalvageDaily = false) =>
            PostAsync<StartMatchAuthorityRequest, MatchAuthorityDto>(
                $"/api/matches/{matchId:D}/start",
                new StartMatchAuthorityRequest
                {
                    practice = UnityEngine.Debug.isDebugBuild,
                    supportsRewardIntegrity = true,
                    mapId = mapId,
                    difficulty = difficulty,
                    supportsSalvageDaily = supportsSalvageDaily,
                    supportsSalvageRunRules = supportsSalvageDaily
                });

        public Task<ApiResult<ApiResponse<MatchAuthorityDto>>> StartV2Async(
            Guid matchId, string mapId, string difficulty, bool adaptive = false, bool prepare = false) =>
            PostAsync<StartMatchV2Request, MatchAuthorityDto>(
                $"/api/matches/{matchId:D}/start-v2",
                new StartMatchV2Request
                {
                    practice = UnityEngine.Debug.isDebugBuild,
                    supportsRewardIntegrity = true,
                    mapId = mapId,
                    difficulty = difficulty,
                    resolutionMode = adaptive ? "ADAPTIVE" : "FIXED",
                    balanceSource = "AUTO",
                    prepareBalance = prepare,
                    supportsRelativeAdaptiveV02 = true,
                    balanceProtocolVersion = "RFB-1",
                    supportsGameplayTuning = true,
                    supportsStandardRfb2 = true,
                    gameVersion = UnityEngine.Application.version
                });

        [Serializable]
        public sealed class AutomaticAdaptiveDto
        {
            public bool enabled;
        }

        public Task<ApiResult<ApiResponse<AutomaticAdaptiveDto>>> GetAutomaticAdaptiveAsync(Guid matchId) =>
            GetAsync<AutomaticAdaptiveDto>(
                $"/api/matches/{matchId:D}/scenario/automatic-adaptive?compatibility={Uri.EscapeDataString(UnityEngine.Application.version)}");

        public Task<ApiResult<ApiResponse<LockedBalanceDto>>> GetLockedBalanceAsync(
            Guid matchId) =>
            GetAsync<LockedBalanceDto>($"/api/matches/{matchId:D}/balance");

        public Task<ApiResult<ApiResponse<MatchAuthorityDto>>> EndAsync(Guid matchId, string reason) =>
            PostAsync<EndMatchAuthorityRequest, MatchAuthorityDto>(
                $"/api/matches/{matchId:D}/end",
                new EndMatchAuthorityRequest { reason = reason });

        public Task<ApiResult<ApiResponse<MatchResultResponseDto>>> SubmitResultAsync(
            Guid matchId,
            SubmitMatchResultRequestDto request)
        {
            if(request.salvageEvidence)
                return PutAsync<SalvageSubmitMatchResultRequestDto,MatchResultResponseDto>(
                    $"/api/matches/{matchId:D}/result",new SalvageSubmitMatchResultRequestDto{
                        usedDebugCheats=request.usedDebugCheats,evidenceVersion=request.evidenceVersion,
                        salvageCompletedLevels=request.salvageCompletedLevels,salvageCompletedDays=request.salvageCompletedDays,
                        salvageRunFailed=request.salvageRunFailed,outcome=request.outcome,objectiveCompletion=request.objectiveCompletion,players=request.players});
            if (request.evidenceVersion == 0)
            {
                var endpoint = $"/api/matches/{matchId:D}/result";
                LegacySubmitMatchResultRequestDto payload = request.debugMarkerRecorded || request.usedDebugCheats
                    ? new MarkedLegacySubmitMatchResultRequestDto { usedDebugCheats = request.usedDebugCheats }
                    : new LegacySubmitMatchResultRequestDto();
                payload.outcome = request.outcome;
                payload.objectiveCompletion = request.objectiveCompletion;
                payload.players = Array.ConvertAll(request.players, player => new LegacySubmitMatchResultPlayerDto
                {
                    userId = player.userId, survived = player.survived,
                    disconnected = player.disconnected, detectionCount = player.detectionCount,
                    downedCount = player.downedCount, reviveCount = player.reviveCount,
                    objectiveContribution = player.objectiveContribution
                });
                return payload is MarkedLegacySubmitMatchResultRequestDto marked
                    ? PutAsync<MarkedLegacySubmitMatchResultRequestDto, MatchResultResponseDto>(endpoint, marked)
                    : PutAsync<LegacySubmitMatchResultRequestDto, MatchResultResponseDto>(endpoint, payload);
            }
            // A queue entry from an older player may predate the release debug guard.
            if (!request.debugMarkerRecorded && !request.usedDebugCheats)
                return PutAsync<StandardSubmitMatchResultRequestDto, MatchResultResponseDto>(
                    $"/api/matches/{matchId:D}/result", new StandardSubmitMatchResultRequestDto
                    {
                        evidenceVersion = request.evidenceVersion, outcome = request.outcome,
                        objectiveCompletion = request.objectiveCompletion, players = request.players
                    });
            return PutAsync<DebugSubmitMatchResultRequestDto, MatchResultResponseDto>(
                $"/api/matches/{matchId:D}/result",new DebugSubmitMatchResultRequestDto{
                    usedDebugCheats=request.usedDebugCheats,evidenceVersion=request.evidenceVersion,
                    outcome=request.outcome,objectiveCompletion=request.objectiveCompletion,players=request.players});
        }

        public Task<ApiResult<ApiResponse<RewardMeResponseDto>>> GetMyRewardAsync(Guid matchId) =>
            GetAsync<RewardMeResponseDto>($"/api/matches/{matchId:D}/reward/me");

        [Serializable] public sealed class SalvageCloudState {public string stateJson,matchId,rulesVersion,rulesJson;public bool failed;public int recovered;}
        [Serializable] private sealed class SalvageCloudUpload
        {public string matchId,stateJson;public long revision;public bool failed;public SalvageSubmitMatchResultRequestDto result;}
        [Serializable] private sealed class RetireSalvageRequest {public string matchId;}
        public Task<ApiResult<ApiResponse<SalvageCloudState>>> RetireSalvageCheckpointAsync(Guid id)=>PostAsync<RetireSalvageRequest,SalvageCloudState>("/api/salvage/checkpoints/retire",new RetireSalvageRequest{matchId=id.ToString("D")});
        public Task<ApiResult<ApiResponse<SalvageCloudState>>> GetSalvageCheckpointForResultAsync(Guid id)=>GetAsync<SalvageCloudState>($"/api/salvage/checkpoints/{id:D}");
        public Task<ApiResult<ApiResponse<SalvageCloudState>>> GetSalvageCheckpointAsync(Guid matchId)=>GetAsync<SalvageCloudState>($"/api/salvage/checkpoints/latest?daily=true&matchId={matchId:D}");
        public Task<ApiResult<ApiResponse<SalvageCloudState>>> RecoverSalvageRewardsAsync()=>PostAsync<object,SalvageCloudState>("/api/salvage/checkpoints/recover",new object());
        public Task<ApiResult<ApiResponse<SalvageCloudState>>> SaveSalvageCheckpointAsync(Guid matchId,string json,long revision,bool failed,SubmitMatchResultRequestDto r)
            =>PutAsync<SalvageCloudUpload,SalvageCloudState>("/api/salvage/checkpoints",new SalvageCloudUpload {matchId=matchId.ToString("D"),stateJson=json,revision=revision,failed=failed,
                result=new SalvageSubmitMatchResultRequestDto {evidenceVersion=r.evidenceVersion,usedDebugCheats=r.usedDebugCheats,
                salvageCompletedDays=r.salvageCompletedDays,salvageCompletedLevels=r.salvageCompletedLevels,salvageRunFailed=failed,outcome=r.outcome,objectiveCompletion=r.objectiveCompletion,players=r.players}});
        private Task<ApiResult<ApiResponse<TResponse>>> GetAsync<TResponse>(string endpoint)
        {
            var completion = new TaskCompletionSource<ApiResult<ApiResponse<TResponse>>>();
            _client.GetJson<ApiResponse<TResponse>>(
                endpoint, true, result => completion.TrySetResult(result));
            return completion.Task;
        }

        private Task<ApiResult<ApiResponse<TResponse>>> PostAsync<TRequest, TResponse>(
            string endpoint, TRequest body)
        {
            var completion = new TaskCompletionSource<ApiResult<ApiResponse<TResponse>>>();
            _client.PostJson<TRequest, ApiResponse<TResponse>>(
                endpoint, body, true, result => completion.TrySetResult(result));
            return completion.Task;
        }

        private Task<ApiResult<ApiResponse<TResponse>>> PutAsync<TRequest, TResponse>(
            string endpoint, TRequest body)
        {
            var completion = new TaskCompletionSource<ApiResult<ApiResponse<TResponse>>>();
            _client.PutJson<TRequest, ApiResponse<TResponse>>(
                endpoint, body, true, result => completion.TrySetResult(result));
            return completion.Task;
        }
    }
}
