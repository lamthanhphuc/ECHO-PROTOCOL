using NUnit.Framework;
using UnityEngine;
using EchoProtocol.Salvage;
using EchoProtocol.Networking.Authority;
public class SalvageAccountRewardTests
{
 [TestCase(1,false,0,250,0)]
 [TestCase(1,true,249,250,0)]
 [TestCase(1,true,250,250,1)]
 [TestCase(2,false,0,350,1)]
 [TestCase(2,true,350,350,2)]
 public void OnlyDaysThatMetTheTargetEarnRewards(int day,bool returned,int sold,int quota,int expectedDays)
 {
  Assert.That(SalvageLedger.CompletedLevelsFor(day,1,returned,sold,quota),Is.EqualTo(expectedDays));
  Assert.That(SalvageLedger.CompletedDaysFor(day,1,returned&&sold>=quota),Is.EqualTo(expectedDays));
 }
 [Test] public void OutboxPersistsSalvageEvidenceAndDebugDisqualification()
 {
  var queue=new PendingMatchResultQueue();queue.items.Add(new PendingMatchResultRecord{request=new SubmitMatchResultRequestDto{
   salvageEvidence=true,salvageCompletedLevels=2,salvageCompletedDays=2,usedDebugCheats=true}});
  var restored=JsonUtility.FromJson<PendingMatchResultQueue>(JsonUtility.ToJson(queue));var result=restored.items[0].request;
  Assert.That(result.salvageEvidence,Is.True);Assert.That(result.salvageCompletedLevels,Is.EqualTo(2));Assert.That(result.salvageCompletedDays,Is.EqualTo(2));Assert.That(result.usedDebugCheats,Is.True);
 }
}
