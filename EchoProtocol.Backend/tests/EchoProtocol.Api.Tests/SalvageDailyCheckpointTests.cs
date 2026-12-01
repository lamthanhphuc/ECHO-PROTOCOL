using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Claims;
using EchoProtocol.Api.Controllers;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using EchoProtocol.Api.Services;
using EchoProtocol.Api.DTOs.MatchResults;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
namespace EchoProtocol.Api.Tests;
public class SalvageDailyCheckpointTests
{
 private static JsonObject State()=>JsonSerializer.SerializeToNode(new{version=2,cycle=2,day=1,crew=1,quota=270,sold=270,total=600,funds=0,completed=true,rewardStartDays=1,next=1,
  cargo=Enumerable.Range(0,128).Select(_=>new{State=0,Definition=0,Integrity=0,BaseValue=0,Serial=0}).ToArray(),positions=Enumerable.Range(0,128).Select(_=>new{x=0,y=0,z=0}).ToArray(),rotations=Enumerable.Range(0,128).Select(_=>new{x=0,y=0,z=0,w=1}).ToArray(),cargoOwners=new string[128],players=Array.Empty<object>(),shop=new int[6]})!.AsObject();
 private static bool Valid(JsonObject node){using var document=JsonDocument.Parse(node.ToJsonString());return SalvageDailyCheckpoint.Valid(document.RootElement,new SubmitMatchResultRequest{SalvageCompletedDays=1,SalvageCompletedLevels=1});}
 [Fact]public void ValidDailySnapshotMatchesProgress()=>Assert.True(Valid(State()));
 [Theory]
 [InlineData(1, 190, 700)]
 [InlineData(2, 250, 1100)]
 [InlineData(3, 320, 1500)]
 [InlineData(4, 380, 1900)]
 public void DayThirtyRulesKeepQuotaFixedAfterTheCap(int crew, int start, int cap)
 {
  var rules = SalvageRunRules.Day30Defaults();
  Assert.Equal(start, rules.Quota(1, crew));
  Assert.Equal(cap, rules.Quota(30, crew));
  Assert.Equal(cap, rules.Quota(1000, crew));
 }
 [Theory][InlineData("day",2)][InlineData("quota",350)][InlineData("rewardStartDays",0)][InlineData("funds",-1)]
 public void RejectsInconsistentDailyFields(string field,int value){var state=State();state[field]=value;Assert.False(Valid(state));}
 [Fact]public void RejectsDuplicateActiveSerials(){var state=State();state["next"]=2;var cargo=state["cargo"]!.AsArray();foreach(int i in new[]{0,1}){cargo[i]!["State"]=3;cargo[i]!["Serial"]=1;}Assert.False(Valid(state));}

 [Fact]
 public void CheckpointUsesTheRunQuotaAndPurchaseLimits()
 {
  var state = State();
  var rules = new SalvageRunRules { BaseQuota = 300, RunLimits = [8, 16, 8, 6, 1] };
  int quota = rules.Quota(2, 1);
  state["quota"] = quota;
  state["sold"] = quota;
  state["runPurchases"] = new JsonArray(0, 0, 0, 0, 1);
  var result = new SubmitMatchResultRequest { SalvageCompletedDays = 1, SalvageCompletedLevels = 1 };
  using var valid = JsonDocument.Parse(state.ToJsonString());
  Assert.True(SalvageDailyCheckpoint.Valid(valid.RootElement, result, rules));
  Assert.False(SalvageDailyCheckpoint.Valid(valid.RootElement, result));
  state["runPurchases"]![4] = 2;
  using var overLimit = JsonDocument.Parse(state.ToJsonString());
  Assert.False(SalvageDailyCheckpoint.Valid(overLimit.RootElement, result, rules));
 }

 [Fact]
 public async Task ExistingRunKeepsItsRulesAndPurchaseCountsAfterAdminSwitchesVersion()
 {
  await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=False");
  await connection.OpenAsync();
  await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
  await db.Database.EnsureCreatedAsync();
  var user = Guid.NewGuid();
  var matchId = Guid.NewGuid();
  var pinned = new SalvageRunRules { BaseQuota = 300, RunLimits = [8, 16, 8, 6, 2] };
  db.RemoteFixedBalanceVersions.Add(new RemoteFixedBalanceVersion
  {
   Version = "salvage-original", MapId = MatchContentCatalog.SalvageMap, Difficulty = "NORMAL",
   ProtocolVersion = SalvageRunRules.Protocol, SnapshotJson = pinned.Serialize()
  });
  db.RemoteFixedBalanceVersions.Add(new RemoteFixedBalanceVersion
  {
   Version = "salvage-next", MapId = MatchContentCatalog.SalvageMap, Difficulty = "NORMAL",
   ProtocolVersion = SalvageRunRules.Protocol, SnapshotJson = new SalvageRunRules().Serialize(), IsActive = true
  });
  db.MatchAuthorityBindings.Add(new MatchAuthorityBinding
  {
   MatchId = matchId, HostUserId = user, FusionSessionName = "salvage-rules", MaxPlayers = 4,
   MapId = MatchContentCatalog.SalvageMap, Difficulty = "NORMAL", RewardPolicyVersion = SalvageDailyRewardPolicy.PolicyVersion,
   Status = MatchAuthorityStatus.InMatch, LeaseExpiresAtUtc = DateTime.UtcNow.AddMinutes(5), SalvageRulesVersion = "salvage-original"
  });
  await db.SaveChangesAsync();
  var controller = new SalvageCheckpointsController(db, TimeProvider.System, null!, null!)
  {
   ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext
   {
    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.ToString())], "test"))
   } }
  };
  var state = State();
  state["owner"] = user.ToString();
  state["cycle"] = 1;
  state["quota"] = pinned.Quota(1, 1);
  state["sold"] = 0;
  state["total"] = 0;
  state["completed"] = false;
  state["rewardStartDays"] = 0;
  state["rulesVersion"] = "salvage-original";
  state["rulesJson"] = pinned.Serialize();
  state["runPurchases"] = new JsonArray(0, 0, 0, 0, 1);
  Task<IActionResult> Save(int revision) => controller.Save(new()
  {
   MatchId = matchId, Revision = revision, StateJson = state.ToJsonString(),
   Result = new SubmitMatchResultRequest { EvidenceVersion = 2, SalvageCompletedLevels = 0, SalvageCompletedDays = 0 }
  }, default);

  Assert.IsType<OkObjectResult>(await Save(1));
  state["runPurchases"]![4] = 0;
  Assert.IsType<BadRequestResult>(await Save(2));
  state["runPurchases"]![4] = 1;
  state["rulesVersion"] = "salvage-next";
  Assert.IsType<BadRequestResult>(await Save(2));
  state["rulesVersion"] = "salvage-original";
  Assert.IsType<OkObjectResult>(await Save(2));
 }

 [Fact]
 public void SkippedDemoDaysDoNotCountAsCompletedDaysForRewards()
 {
  var state = State();
  state["cycle"] = 8;
  state["demoStartDay"] = 8;
  int quota = SalvageDailyCheckpoint.Quota(8, 1);
  state["quota"] = quota;
  state["sold"] = quota;
  state["total"] = quota;
  state["rewardStartDays"] = 0;
  Assert.True(Valid(state));
  using var checkpoint = JsonDocument.Parse(state.ToJsonString());
  Assert.Equal(1, SalvageDailyCheckpoint.LeaderboardDays(checkpoint.RootElement));
  state["demoStartDay"] = 7;
  Assert.False(Valid(state));
 }

 [Theory]
 [InlineData(false)]
 [InlineData(true)]
 public async Task EitherRoleCanSetADemoStartDayOnlyAsHost(bool admin)
 {
  await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=False");
  await connection.OpenAsync();
  await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
  await db.Database.EnsureCreatedAsync();
  var user = Guid.NewGuid();
  var match = Guid.NewGuid();
  db.MatchAuthorityBindings.Add(new MatchAuthorityBinding
  {
   MatchId = match, HostUserId = user, FusionSessionName = "salvage-demo", MaxPlayers = 4,
   MapId = MatchContentCatalog.SalvageMap, Difficulty = "NORMAL", RewardPolicyVersion = SalvageDailyRewardPolicy.PolicyVersion,
   Status = MatchAuthorityStatus.InMatch, CreatedAtUtc = DateTime.UtcNow, LeaseExpiresAtUtc = DateTime.UtcNow.AddMinutes(5)
  });
  await db.SaveChangesAsync();
  var claims = new[] { new Claim(ClaimTypes.NameIdentifier, user.ToString()),
   new Claim(ClaimTypes.Role, admin ? nameof(UserRole.ADMIN) : "PLAYER") };
  var controller = new SalvageCheckpointsController(db, TimeProvider.System, null!, null!)
  {
   ControllerContext = new ControllerContext
   { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) } }
  };
  var state = State();
  state["owner"] = user.ToString();
  state["cycle"] = 8;
  state["demoStartDay"] = 8;
  state["quota"] = SalvageDailyCheckpoint.Quota(8, 1);
  state["sold"] = 0;
  state["total"] = 0;
  state["rewardStartDays"] = 0;
  state["completed"] = false;
  var result = await controller.Save(new SalvageCheckpointsController.SaveRequest
  {
   MatchId = match, StateJson = state.ToJsonString(), Revision = 1,
   Result = new SubmitMatchResultRequest { EvidenceVersion = 2, SalvageCompletedDays = 0, SalvageCompletedLevels = 0 }
  }, default);
  Assert.IsType<OkObjectResult>(result);
  controller.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(new[]
  {
   new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
   new Claim(ClaimTypes.Role, admin ? nameof(UserRole.ADMIN) : "PLAYER")
  }, "test"));
  var nonHost = await controller.Save(new SalvageCheckpointsController.SaveRequest
  {
   MatchId = match, StateJson = state.ToJsonString(), Revision = 2,
   Result = new SubmitMatchResultRequest { EvidenceVersion = 2, SalvageCompletedDays = 0, SalvageCompletedLevels = 0 }
  }, default);
  Assert.IsType<ForbidResult>(nonHost);
 }
}
