using System.Security.Claims;
using System.Text.Json;
using EchoProtocol.Api.Common;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.DTOs.MatchResults;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using EchoProtocol.Api.Services;
using EchoProtocol.Api.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
namespace EchoProtocol.Api.Controllers;
[ApiController,Authorize,Route("api/salvage/checkpoints")]
public sealed class SalvageCheckpointsController(AppDbContext db,TimeProvider clock,IRewardService rewards,IMatchProfilePostProcessingService profiles):ControllerBase
{
    public sealed class SaveRequest
    {
        public Guid MatchId {get;set;}
        public long Revision {get;set;}
        public string StateJson {get;set;}="";
        public bool Failed {get;set;}
        public SubmitMatchResultRequest Result {get;set;}=new();
    }
    private Guid UserId=>Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier),out var id)?id:Guid.Empty;
    [HttpGet("latest")]
    public async Task<IActionResult> Latest(CancellationToken ct, bool daily = false, Guid? matchId = null)
    {
        string? matchPurpose = null;
        string? rulesVersion = null;
        string? rulesJson = null;
        if (matchId.HasValue)
        {
            var binding = await db.MatchAuthorityBindings.AsNoTracking().SingleOrDefaultAsync(
                x => x.MatchId == matchId.Value && x.HostUserId == UserId, ct);
            if (binding == null || !MatchContentCatalog.IsSalvage(binding.MapId)) return Forbid();
            matchPurpose = binding.MatchPurpose;
            rulesVersion = binding.SalvageRulesVersion;
            rulesJson = await ReadRulesJson(rulesVersion, ct);
            if (rulesVersion != null && rulesJson == null) return Conflict();
        }
        var row = await OwnedCheckpoints(matchPurpose).AsNoTracking().OrderByDescending(x => x.SavedAtUtc).FirstOrDefaultAsync(ct);
        return Ok(ApiResponse<object>.Ok(new {stateJson=row==null||row.Failed||IsRetired(row.StateJson)||(!daily&&IsDaily(row.StateJson))?"":row.StateJson,matchId=row?.MatchId,failed=row?.Failed??false,rulesVersion,rulesJson}));
    }

    private IQueryable<SalvageCheckpoint> OwnedCheckpoints(string? purpose)
    {
        var matches = db.MatchAuthorityBindings.AsNoTracking();
        matches = purpose is null or MatchEligibility.Production
            ? matches.Where(match => match.MatchPurpose == null || match.MatchPurpose == MatchEligibility.Production)
            : matches.Where(match => match.MatchPurpose == purpose);
        return db.SalvageCheckpoints
            .Where(row => row.OwnerId == UserId && matches.Any(match => match.MatchId == row.MatchId));
    }

    private Task<string?> ReadRulesJson(string? version, CancellationToken ct) => string.IsNullOrEmpty(version)
        ? Task.FromResult<string?>(null)
        : version == SalvageRunRules.Day30Version ? Task.FromResult<string?>(SalvageRunRules.Day30Defaults().Serialize())
        : db.RemoteFixedBalanceVersions.AsNoTracking()
            .Where(x => x.Version == version && x.MapId == MatchContentCatalog.SalvageMap && x.ProtocolVersion == SalvageRunRules.Protocol)
            .Select(x => (string?)x.SnapshotJson).SingleOrDefaultAsync(ct);
    [HttpGet("{matchId:guid}")]
    public async Task<IActionResult> ForResult(Guid matchId,CancellationToken ct)
    {
        var binding=await db.MatchAuthorityBindings.AsNoTracking().SingleOrDefaultAsync(x=>x.MatchId==matchId&&x.HostUserId==UserId,ct);
        if(binding==null||!MatchContentCatalog.IsSalvage(binding.MapId))return Forbid();
        var row=await db.SalvageCheckpoints.AsNoTracking().SingleOrDefaultAsync(x=>x.MatchId==matchId,ct);
        if(row==null)return NotFound();
        return Ok(ApiResponse<object>.Ok(new{stateJson=row.StateJson,matchId=row.MatchId,failed=row.Failed}));
    }
    private static bool IsDaily(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("version", out var version)
                && version.ValueKind == JsonValueKind.Number
                && version.TryGetInt32(out int value) && value == 2;
        }
        catch (JsonException) { return false; }
    }

    private static bool IsRetired(string json)
    {
        try {using var d=JsonDocument.Parse(json);return d.RootElement.ValueKind==JsonValueKind.Object&&d.RootElement.TryGetProperty("retired",out var flag)&&flag.ValueKind==JsonValueKind.True;}
        catch(JsonException){return false;}
    }
    public sealed class RetireRequest {public Guid MatchId {get;set;}}
    [HttpPost("retire")]
    public async Task<IActionResult> Retire(RetireRequest request,CancellationToken ct)
    {
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        if(db.Database.IsNpgsql())await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"MatchAuthorityBindings\" WHERE \"MatchId\"={request.MatchId} FOR UPDATE",ct);
        var binding=await db.MatchAuthorityBindings.AsNoTracking().SingleOrDefaultAsync(x=>x.MatchId==request.MatchId,ct);
        var row=await db.SalvageCheckpoints.SingleOrDefaultAsync(x=>x.MatchId==request.MatchId,ct);
        bool currentHost=binding!=null&&binding.HostUserId==UserId&&MatchContentCatalog.IsSalvage(binding.MapId);
        bool inactiveOwner=row?.OwnerId==UserId&&(binding==null||binding.Status==MatchAuthorityStatus.Ended||binding.LeaseExpiresAtUtc<=clock.GetUtcNow().UtcDateTime);
        if(row!=null&&!currentHost&&!inactiveOwner)return Forbid();
        if(row==null)
        {
            if(currentHost&&binding!=null)
                row = await OwnedCheckpoints(binding.MatchPurpose).Where(x => x.SavedAtUtc <= binding.CreatedAtUtc)
                    .OrderByDescending(x => x.SavedAtUtc).FirstOrDefaultAsync(ct);
        }
        if(row!=null)
        {
            var state=System.Text.Json.Nodes.JsonNode.Parse(row.StateJson)!.AsObject();state["retired"]=true;row.StateJson=state.ToJsonString();
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);return Ok(ApiResponse<object>.Ok(new{}));
    }
    [HttpPut,RequestSizeLimit(1048576)]
    public async Task<IActionResult> Save(SaveRequest request,CancellationToken ct)
    {
        if(request.StateJson.Length>262144||request.Revision<1)return BadRequest();
        // Row locking serializes host handoff and prevents stale uploads from overwriting a newer day.
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        if(db.Database.IsNpgsql())await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"MatchAuthorityBindings\" WHERE \"MatchId\"={request.MatchId} FOR UPDATE",ct);
        var match=await db.MatchAuthorityBindings.Include(x=>x.Players).SingleOrDefaultAsync(x=>x.MatchId==request.MatchId,ct);
        var row=await db.SalvageCheckpoints.SingleOrDefaultAsync(x=>x.MatchId==request.MatchId,ct);
        var now=clock.GetUtcNow().UtcDateTime;
        if(match==null||match.HostUserId!=UserId||!MatchContentCatalog.IsSalvage(match.MapId))return Forbid();
        if(match.Status==MatchAuthorityStatus.Ended)
        {
            var finalized=await db.SalvageCheckpoints.AsNoTracking().SingleOrDefaultAsync(x=>x.MatchId==request.MatchId,ct);
            if(finalized!=null&&System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(finalized.StateJson),System.Text.Json.Nodes.JsonNode.Parse(request.StateJson))&&finalized.Failed==request.Failed)
                return Ok(ApiResponse<object>.Ok(new {revision=finalized.Revision}));
            return Forbid();
        }
        if(match.Status!=MatchAuthorityStatus.InMatch||match.LeaseExpiresAtUtc<=now)return Forbid();
        if(row!=null&&request.Revision<=row.Revision)return Conflict(ApiResponse<object>.Fail("Stale checkpoint","SALVAGE_STALE_CHECKPOINT"));
        if(request.Result.EvidenceVersion!=2||request.Result.SalvageCompletedLevels is not int levels||request.Result.SalvageCompletedDays is not int days
            ||!(match.RewardPolicyVersion==SalvageDailyRewardPolicy.PolicyVersion?SalvageDailyRewardPolicy.ValidEvidence(levels,days):SalvageRewardPolicy.ValidEvidence(levels,days))||!request.Result.Players.Select(x=>x.UserId).Order().SequenceEqual(match.Players.Select(x=>x.UserId).Order()))return BadRequest();
        try
        {
            using var json=JsonDocument.Parse(request.StateJson);var root=json.RootElement;
            if (SalvageDailyCheckpoint.HasAssistedCheckpoint(row)) request.Result.UsedDebugCheats = true;
            if(match.RewardPolicyVersion==SalvageDailyRewardPolicy.PolicyVersion)
            {
                if (!await ValidateRunRules(root, match, row, request.Result, ct)) return BadRequest();
                int demoDay = SalvageDailyCheckpoint.DemoStartDay(root);
                if (demoDay > 0) request.Result.UsedDebugCheats = true;
                bool startsDemo = demoDay > 0
                    && root.GetProperty("cycle").GetInt32() == demoDay
                    && root.GetProperty("rewardStartDays").GetInt32() == 0
                    && !root.GetProperty("completed").GetBoolean()
                    && root.GetProperty("sold").GetInt32() == 0;
                if(row!=null)
                {
                    using var prior=JsonDocument.Parse(row.StateJson);
                    int before=prior.RootElement.TryGetProperty("rewardStartDays",out var start)?start.GetInt32():0;
                    if(root.GetProperty("rewardStartDays").GetInt32()!=before)return BadRequest();
                    int previousDemo = SalvageDailyCheckpoint.DemoStartDay(prior.RootElement);
                    if (demoDay != previousDemo && !(startsDemo && previousDemo == 0
                        && !row.Failed && !IsRetired(row.StateJson)
                        && prior.RootElement.GetProperty("cycle").GetInt32() == 1
                        && !prior.RootElement.GetProperty("completed").GetBoolean()
                        && prior.RootElement.GetProperty("sold").GetInt32() == 0)) return BadRequest();
                }
                else if(root.GetProperty("cycle").GetInt32()>1 && !startsDemo)
                {
                    var previous=await OwnedCheckpoints(match.MatchPurpose).AsNoTracking().Where(x=>x.MatchId!=request.MatchId)
                        .OrderByDescending(x=>x.SavedAtUtc).FirstOrDefaultAsync(ct);
                    if(previous==null||previous.Failed)return BadRequest();
                    if (SalvageDailyCheckpoint.HasAssistedCheckpoint(previous)) request.Result.UsedDebugCheats = true;
                    using var prior=JsonDocument.Parse(previous.StateJson);var p=prior.RootElement;
                    int expected=p.GetProperty("version").GetInt32()==2?SalvageDailyCheckpoint.CompletedDays(p):(p.GetProperty("cycle").GetInt32()-1)*3+p.GetProperty("day").GetInt32()-1+(p.GetProperty("completed").GetBoolean()?1:0);
                    int priorDemo = p.GetProperty("version").GetInt32() == 2 ? SalvageDailyCheckpoint.DemoStartDay(p) : 0;
                    if(root.GetProperty("rewardStartDays").GetInt32()!=expected || demoDay != priorDemo)return BadRequest();
                }
                else if(root.GetProperty("rewardStartDays").GetInt32()!=0)return BadRequest();
            }
            if(root.GetProperty("owner").GetString()!=UserId.ToString()||root.GetProperty("version").GetInt32()!=(match.RewardPolicyVersion==SalvageDailyRewardPolicy.PolicyVersion?2:1)
                ||root.GetProperty("cycle").GetInt32()<1||root.GetProperty("day").GetInt32() is <1 or >3
                ||root.GetProperty("funds").GetInt32()<0||root.GetProperty("cargo").GetArrayLength()!=128)return BadRequest();
        }catch(JsonException){return BadRequest();}catch(KeyNotFoundException){return BadRequest();}catch(InvalidOperationException){return BadRequest();}catch(FormatException){return BadRequest();}catch(OverflowException){return BadRequest();}
        if(row?.Failed == true && !request.Failed)return Conflict(ApiResponse<object>.Fail("Failed run cannot be resumed","SALVAGE_STALE_CHECKPOINT"));
        if(row==null){row=new SalvageCheckpoint {MatchId=request.MatchId};db.SalvageCheckpoints.Add(row);}
        string incoming=request.StateJson;
        if(IsRetired(row.StateJson)&&!IsRetired(incoming)){var state=System.Text.Json.Nodes.JsonNode.Parse(incoming)!.AsObject();state["retired"]=true;incoming=state.ToJsonString();}
        row.OwnerId=UserId;row.Revision=request.Revision;row.StateJson=incoming;row.Failed=request.Failed;
        row.ResultJson=JsonSerializer.Serialize(request.Result,new JsonSerializerOptions(JsonSerializerDefaults.Web));row.SavedAtUtc=now;
        await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
        return Ok(ApiResponse<object>.Ok(new {revision=row.Revision}));
    }

    private async Task<bool> ValidateRunRules(JsonElement root, MatchAuthorityBinding match, SalvageCheckpoint? current,
        SubmitMatchResultRequest result, CancellationToken ct)
    {
        var version = RulesVersion(root);
        var previous = current ?? await OwnedCheckpoints(match.MatchPurpose).AsNoTracking()
            .Where(x => x.MatchId != match.MatchId)
            .OrderByDescending(x => x.SavedAtUtc).FirstOrDefaultAsync(ct);
        if (previous != null && (current != null || (!previous.Failed && !IsRetired(previous.StateJson))))
        {
            using var prior = JsonDocument.Parse(previous.StateJson);
            if (version != RulesVersion(prior.RootElement)) return false;
            if (prior.RootElement.TryGetProperty("runPurchases", out var before))
            {
                if (!root.TryGetProperty("runPurchases", out var after) || after.GetArrayLength() != before.GetArrayLength())
                    return false;
                for (var i = 0; i < before.GetArrayLength(); i++)
                    if (after[i].GetInt32() < before[i].GetInt32()) return false;
            }
        }
        else if (version != (match.SalvageRulesVersion ?? "")) return false;

        var json = await ReadRulesJson(version, ct);
        var rules = SalvageRunRules.Read(json);
        if (version.Length > 0 && rules == null) return false;
        if (root.TryGetProperty("rulesJson", out var embedded) && !string.IsNullOrEmpty(embedded.GetString())
            && embedded.GetString() != json) return false;
        if (version.Length > 0 && (!root.TryGetProperty("rulesJson", out embedded) || embedded.GetString() != json))
            return false;
        return SalvageDailyCheckpoint.Valid(root, result, rules);
    }

    private static string RulesVersion(JsonElement root) =>
        root.TryGetProperty("rulesVersion", out var value) ? value.GetString() ?? "" : "";
    [HttpPost("recover")]
    public async Task<IActionResult> Recover(CancellationToken ct)
    {
        var ids=await db.SalvageCheckpoints.AsNoTracking().Where(x=>x.OwnerId==UserId).Select(x=>x.MatchId).ToListAsync(ct);
        var resultService=new MatchResultService(db,clock);
        int recovered=0, pending=0;
        foreach(var id in ids)
        {
            var result=await resultService.RecoverSalvageCheckpointAsync(UserId,id,ct);
            if(!result.IsSuccess)continue;
            var reward=await rewards.ProcessAsync(id,ct);
            await profiles.EnqueueAsync(id,ct);
            if (reward.IsSuccess) recovered++;
            else pending++;
        }
        return Ok(ApiResponse<object>.Ok(new {recovered,pending}));
    }
}
