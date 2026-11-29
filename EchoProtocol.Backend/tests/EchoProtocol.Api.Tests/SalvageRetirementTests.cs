using System.Security.Claims;
using System.Text.Json;
using EchoProtocol.Api.Controllers;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
namespace EchoProtocol.Api.Tests;
public class SalvageRetirementTests
{
 [Theory][InlineData(false)][InlineData(true)]
 public async Task RetiredOrFailedRunCannotBeResumedAndRewardEvidenceIsPreserved(bool failed)
 {
  await using var connection=new SqliteConnection("Data Source=:memory:;Foreign Keys=False");await connection.OpenAsync();
  await using var db=new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);await db.Database.EnsureCreatedAsync();
  var owner=Guid.NewGuid();var id=Guid.NewGuid();
  db.SalvageCheckpoints.Add(new SalvageCheckpoint{MatchId=id,OwnerId=owner,Revision=1,StateJson="{\"retired\":false,\"cycle\":4}",ResultJson="{\"rewards\":true}",Failed=failed,SavedAtUtc=DateTime.UtcNow});await db.SaveChangesAsync();
  var controller=new SalvageCheckpointsController(db,TimeProvider.System,null!,null!){ControllerContext=new ControllerContext{HttpContext=new DefaultHttpContext{User=new ClaimsPrincipal(new ClaimsIdentity(new[]{new Claim(ClaimTypes.NameIdentifier,owner.ToString())},"test"))}}};
  if(!failed)await controller.Retire(new SalvageCheckpointsController.RetireRequest{MatchId=id},default);
  var latest=Assert.IsType<OkObjectResult>(await controller.Latest(default));
  using var json=JsonDocument.Parse(JsonSerializer.Serialize(latest.Value,new JsonSerializerOptions(JsonSerializerDefaults.Web)));
  Assert.Equal("",json.RootElement.GetProperty("data").GetProperty("stateJson").GetString());
  Assert.Equal("{\"rewards\":true}",(await db.SalvageCheckpoints.SingleAsync()).ResultJson);
 }

 [Theory][InlineData(false)][InlineData(true)]
 public async Task SafeBoundaryReadFollowsCurrentHostAfterTakeover(bool currentHost)
 {
  await using var connection=new SqliteConnection("Data Source=:memory:;Foreign Keys=False");await connection.OpenAsync();
  await using var db=new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);await db.Database.EnsureCreatedAsync();
  var user=Guid.NewGuid();var id=Guid.NewGuid();var old=Guid.NewGuid();
  db.MatchAuthorityBindings.Add(new MatchAuthorityBinding{MatchId=id,FusionSessionName="test-takeover",MaxPlayers=4,Status=EchoProtocol.Api.Enums.MatchAuthorityStatus.InMatch,LeaseExpiresAtUtc=DateTime.UtcNow.AddMinutes(5),UpdatedAtUtc=DateTime.UtcNow,HostUserId=currentHost?user:old,Difficulty="NORMAL",MapId=EchoProtocol.Api.Services.MatchContentCatalog.SalvageMap,CreatedAtUtc=DateTime.UtcNow});
  db.SalvageCheckpoints.Add(new SalvageCheckpoint{MatchId=id,OwnerId=old,StateJson="{\"trusted\":true}",SavedAtUtc=DateTime.UtcNow});await db.SaveChangesAsync();
  var controller=new SalvageCheckpointsController(db,TimeProvider.System,null!,null!){ControllerContext=new ControllerContext{HttpContext=new DefaultHttpContext{User=new ClaimsPrincipal(new ClaimsIdentity(new[]{new Claim(ClaimTypes.NameIdentifier,user.ToString())},"test"))}}};
  var result=await controller.ForResult(id,default);
  if(currentHost)Assert.IsType<OkObjectResult>(result);else Assert.IsType<ForbidResult>(result);
 }
}
