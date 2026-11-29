using System.Text.Json;
using System.Text.Json.Nodes;
using EchoProtocol.Api.Services;
using EchoProtocol.Api.DTOs.MatchResults;
using Xunit;
namespace EchoProtocol.Api.Tests;
public class SalvageDailyCheckpointTests
{
 private static JsonObject State()=>JsonSerializer.SerializeToNode(new{version=2,cycle=2,day=1,crew=1,quota=270,sold=270,total=600,funds=0,completed=true,rewardStartDays=1,next=1,
  cargo=Enumerable.Range(0,128).Select(_=>new{State=0,Definition=0,Integrity=0,BaseValue=0,Serial=0}).ToArray(),positions=Enumerable.Range(0,128).Select(_=>new{x=0,y=0,z=0}).ToArray(),rotations=Enumerable.Range(0,128).Select(_=>new{x=0,y=0,z=0,w=1}).ToArray(),cargoOwners=new string[128],players=Array.Empty<object>(),shop=new int[6]})!.AsObject();
 private static bool Valid(JsonObject node){using var document=JsonDocument.Parse(node.ToJsonString());return SalvageDailyCheckpoint.Valid(document.RootElement,new SubmitMatchResultRequest{SalvageCompletedDays=1,SalvageCompletedLevels=1});}
 [Fact]public void ValidDailySnapshotMatchesProgress()=>Assert.True(Valid(State()));
 [Theory][InlineData("day",2)][InlineData("quota",350)][InlineData("rewardStartDays",0)][InlineData("funds",-1)]
 public void RejectsInconsistentDailyFields(string field,int value){var state=State();state[field]=value;Assert.False(Valid(state));}
 [Fact]public void RejectsDuplicateActiveSerials(){var state=State();state["next"]=2;var cargo=state["cargo"]!.AsArray();foreach(int i in new[]{0,1}){cargo[i]!["State"]=3;cargo[i]!["Serial"]=1;}Assert.False(Valid(state));}
}
