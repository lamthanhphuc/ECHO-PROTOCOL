using EchoProtocol.Salvage;
using NUnit.Framework;

public sealed class SalvageCoreTests
{
    [TestCase("SalvageStation")]
    [TestCase("SalvageCorridorDoor")]
    public void SpawnedInteractableReplicatesItsWorldPose(string prefabName)
    {
        var prefab = UnityEngine.Resources.Load<UnityEngine.GameObject>("Salvage/" + prefabName);
        Assert.That(prefab, Is.Not.Null);
        var networkObject = prefab.GetComponent<Fusion.NetworkObject>();
        var networkTransform = prefab.GetComponent<Fusion.NetworkTransform>();
        Assert.That(networkObject, Is.Not.Null);
        Assert.That(networkTransform, Is.Not.Null);
        Assert.That(networkObject.NetworkedBehaviours, Does.Contain(networkTransform));
    }

    [Test]
    public void HostCommandRpcCarriesHostPlayerIdentity()
    {
        var method = typeof(SalvageRunState).GetMethod("RPC_Command",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        var rpc = (Fusion.RpcAttribute)System.Attribute.GetCustomAttribute(method, typeof(Fusion.RpcAttribute));
        Assert.That(rpc.HostMode, Is.EqualTo(Fusion.RpcHostMode.SourceIsHostPlayer),
            "Default host RPC source is None, which is valid but is not a real player.");
    }

    [TestCase(true, 2, false, true)]
    [TestCase(true, 2, true, false)]
    [TestCase(false, 2, false, false)]
    [TestCase(true, 0, false, false)]
    [TestCase(true, 1, false, false)]
    [TestCase(true, -1, false, false)]
    [TestCase(true, 3, false, false)]
    public void BackendStartBypassRequiresDevelopmentSalvageAndAllowsOptOut(
        bool development, int mode, bool requireBackend, bool expected)
    {
        Assert.That(SalvagePlaytest.AllowsBackendStartBypass(development, mode, requireBackend), Is.EqualTo(expected));
    }

    private static SalvageLedger Day(int crew = 2) { var run = new SalvageLedger(crew); Assert.That(run.Depart(crew), Is.True); return run; }
    private static int Item(SalvageLedger run, int type = 2, int value = 80)
    { Assert.That(run.TryCreate(type,value,out var index),Is.True); return index; }
    private static void Store(SalvageLedger run,int index,int owner = 0)
    { Assert.That(run.TryPickup(index,run.Cargo[index].Serial,owner,out _),Is.True); Assert.That(run.Store(owner),Is.EqualTo(1)); }

    [Test]
    public void ReceivingTheSameCargoAgainDoesNotInflateDayTotals()
    {
        var run = Day();
        int index = Item(run);
        int serial = run.Cargo[index].Serial;
        Assert.That(run.AcceptDelivery(index, serial), Is.True);
        Assert.That(run.LastDayRecovered, Is.EqualTo(80));
        Assert.That(run.TryWithdraw(index, serial, 0, out _), Is.True);
        Assert.That(run.TryDrop(index, serial, 0), Is.True);
        Assert.That(run.AcceptDelivery(index, serial), Is.True);
        Assert.That(run.LastDayRecovered, Is.EqualTo(80));
    }

    [TestCase(2,250)] [TestCase(3,320)] [TestCase(4,380)]
    public void QuotaLocksCrewAtCycleStart(int crew,int quota)
    { var run=Day(crew); Assert.That(run.Quota,Is.EqualTo(quota)); Assert.That(run.CrewAtCycleStart,Is.EqualTo(crew)); }
    [Test]
    public void PickupIsExclusiveAndCannotReplayAfterSale()
    {
        var run=Day(); int i=Item(run); int serial=run.Cargo[i].Serial;
        Assert.That(run.TryPickup(i,serial,0,out _),Is.True);
        Assert.That(run.TryPickup(i,serial,1,out _),Is.False);
        run.Store(0); Assert.That(run.TrySell(i,serial),Is.True,"Delivered cargo can be sold at the terminal during a Day.");
        for(int n=0;n<2;n++){int bonus=Item(run,0,240);Store(run,bonus);run.TrySell(bonus,run.Cargo[bonus].Serial);}
        run.Return(new bool[4]); Assert.That(run.TrySell(i,serial),Is.False);
        int funds=run.Funds; Assert.That(run.TrySell(i,serial),Is.False); Assert.That(run.Funds,Is.EqualTo(funds));
        run.Depart(2); int reused=Item(run); Assert.That(reused,Is.EqualTo(i));
        Assert.That(run.Cargo[reused].Serial,Is.Not.EqualTo(serial));
        Assert.That(run.TryPickup(reused,serial,0,out _),Is.False);
    }
    [Test]
    public void FuelCanisterOccupiesExactlyOneOfFourSlots()
    {
        var run=Day(); int a=Item(run),b=Item(run),fuel=Item(run,7,100);
        run.TryPickup(a,run.Cargo[a].Serial,0,out _); run.TryPickup(b,run.Cargo[b].Serial,0,out _);
        Assert.That(run.TryPickup(fuel,run.Cargo[fuel].Serial,0,out int slot),Is.True);
        Assert.That(slot,Is.EqualTo(2));
        Assert.That(run.FindHeld(0,3),Is.EqualTo(-1));
        int extra=Item(run); Assert.That(run.TryPickup(extra,run.Cargo[extra].Serial,0,out slot),Is.True);
        Assert.That(slot,Is.EqualTo(3));
        Assert.That(run.FindHeld(0,2),Is.EqualTo(fuel));
        Assert.That(run.FindHeld(0,3),Is.EqualTo(extra));
    }

    [Test]
    public void SurvivingCrewKeepsBagCargoUntilManuallyDropped()
    {
        var run = Day();
        int item = Item(run);
        int serial = run.Cargo[item].Serial;
        Assert.That(run.TryPickup(item, serial, 0, out int slot), Is.True);
        Assert.That(run.Return(new[] { true, false, false, false }), Is.True);
        Assert.That(run.FindHeld(0, slot), Is.EqualTo(item));
        Assert.That(run.TrySell(item, serial), Is.False);
        Assert.That(run.TryDrop(item, serial, 0), Is.True);
        Assert.That(run.AcceptDelivery(item, serial), Is.True);
        Assert.That(run.TrySell(item, serial), Is.True);
    }
    [Test]
    public void FragileDamageOnlyAffectsWorldCargoAndReducesItsSaleValue()
    {
        var run=Day(); int i=Item(run,6,150); int serial=run.Cargo[i].Serial;
        run.TryPickup(i,serial,0,out _); Assert.That(run.Damage(i,serial,40),Is.False);
        run.TryDrop(i,serial,0); Assert.That(run.Damage(i,serial,40),Is.True);
        Assert.That(run.Cargo[i].Value,Is.EqualTo(90)); Store(run,i); run.Return(new bool[4]);
        run.TrySell(i,serial); Assert.That(run.Funds,Is.Zero); Assert.That(run.SoldThisCycle,Is.EqualTo(90));
    }
    [Test]
    public void WipeLosesWorldAndCarriedCargoButKeepsStoredCargo()
    {
        var run=Day(); int stored=Item(run),held=Item(run),world=Item(run); Store(run,stored);
        run.TryPickup(held,run.Cargo[held].Serial,0,out _); run.Return(new bool[4]);
        Assert.That(run.Cargo[stored].State,Is.EqualTo(SalvageCargoState.Stored));
        Assert.That(run.Cargo[held].State,Is.EqualTo(SalvageCargoState.Destroyed));
        Assert.That(run.Cargo[world].State,Is.EqualTo(SalvageCargoState.Destroyed));
        Assert.That(run.Phase,Is.EqualTo(SalvagePhase.DaySummary)); Assert.That(run.Depart(2),Is.False);
        Assert.That(run.Phase,Is.EqualTo(SalvagePhase.Failed)); Assert.That(run.Cargo[stored].State,Is.EqualTo(SalvageCargoState.Stored));
    }
    [Test]
    public void SaleCanMeetDailyQuotaAndUnsoldGoodsCarryToNextDay()
    {
        var run=Day(); int[] sold=new int[3]; for(int i=0;i<3;i++){sold[i]=Item(run,0,240);Store(run,sold[i]);}
        int carry=Item(run); Store(run,carry);
        run.Return(new bool[4]);
        foreach(var i in sold) Assert.That(run.TrySell(i,run.Cargo[i].Serial),Is.True);
        Assert.That(run.Depart(4),Is.True); Assert.That(run.Phase,Is.EqualTo(SalvagePhase.InDay));
        Assert.That(run.Cycle,Is.EqualTo(2)); Assert.That(run.Quota,Is.EqualTo(530));
        Assert.That(run.Cargo[carry].State,Is.EqualTo(SalvageCargoState.Stored)); Assert.That(run.SoldThisCycle,Is.Zero);
        Assert.That(run.Day,Is.EqualTo(1));
    }
    [Test]
    public void FailedQuotaEndsRunInsteadOfRestartingDeadline()
    {
        var run=Day(); for(int i=0;i<3;i++){run.Return(new bool[4]);if(i<2)run.Depart(2);}
        Assert.That(run.Depart(2),Is.False); Assert.That(run.Phase,Is.EqualTo(SalvagePhase.Failed));
        Assert.That(run.Depart(2),Is.False); Assert.That(run.TryPurchase(2,true),Is.False);
    }
    [Test]
    public void SellAllChecksConfirmedRevisionAndTotalAndCannotReplay()
    {
        var run=Day();int a=Item(run),b=Item(run,8,100);Store(run,a);Store(run,b);run.Return(new bool[4]);
        int revision=run.Revision,total=run.StoredValue();
        Assert.That(run.TrySellAll(revision-1,total),Is.False);
        Assert.That(run.TrySellAll(revision,total+1),Is.False);
        Assert.That(run.Funds,Is.Zero);
        Assert.That(run.TrySellAll(revision,total),Is.True);
        Assert.That(run.Funds,Is.Zero);Assert.That(run.SoldThisCycle,Is.EqualTo(total));
        Assert.That(run.TrySellAll(revision,total),Is.False);Assert.That(run.StoredValue(),Is.Zero);
    }
    [Test]
    public void OutOfBoundsCargoIsLostOnceAndNeverMovedToBaseForFree()
    {
        var run=Day();int i=Item(run,0,240),serial=run.Cargo[i].Serial;
        run.TryPickup(i,serial,0,out _);Assert.That(run.LoseWorldCargo(i,serial),Is.False);
        run.TryDrop(i,serial,0);Assert.That(run.LoseWorldCargo(i,serial),Is.True);
        Assert.That(run.LoseWorldCargo(i,serial),Is.False);Assert.That(run.LastDayLost,Is.EqualTo(240));
        Assert.That(run.TryPickup(i,serial,0,out _),Is.False);Assert.That(run.Cargo[i].State,Is.EqualTo(SalvageCargoState.Destroyed));
    }
    [Test]
    public void EquipmentPurchaseChecksFundsPhaseAndOccupiedSlot()
    {
        var run=new SalvageLedger(2); Assert.That(run.TryPurchase(1,true),Is.False);
        Assert.That(run.TryPurchase(2,false),Is.False); Assert.That(run.Funds,Is.Zero);
        Assert.That(run.Depart(2),Is.True); for(int n=0;n<3;n++){int i=Item(run,0,240);Store(run,i);Assert.That(run.TrySell(i,run.Cargo[i].Serial),Is.True);}run.Return(new bool[4]);
        Assert.That(run.Funds,Is.EqualTo(470));Assert.That(run.TryPurchase(2,true),Is.True); Assert.That(run.Funds,Is.EqualTo(405));
        Assert.That(run.TryPurchase(6,true),Is.False); run.Depart(2); Assert.That(run.TryPurchase(3,true),Is.False);
    }
    [TestCase(0,1)] [TestCase(10,1)] [TestCase(25,.85f)] [TestCase(40,.75f)] [TestCase(100,.75f)]
    public void WeightPenaltyHasApprovedBounds(float weight,float multiplier)
        => Assert.That(SalvageLedger.CarrySpeed(weight),Is.EqualTo(multiplier).Within(.001f));
    [Test]
    public void SnapshotRoundTripPreservesMoneySerialsCargoAndDeadline()
    {
        var original=Day(3); int i=Item(original,8,100); Store(original,i); original.Return(new bool[4]);
        var restored=new SalvageLedger(2);
        restored.Restore(original.Phase,original.Cycle,original.Day,original.Funds,original.Quota,original.SoldThisCycle,
            original.TotalSold,original.NextSerial,original.CrewAtCycleStart,original.DayCompleted,original.Revision,original.LastDayRecovered,original.LastDayLost);
        System.Array.Copy(original.Cargo,restored.Cargo,SalvageLedger.Capacity);
        Assert.That(restored.TrySell(i,original.Cargo[i].Serial),Is.True); Assert.That(restored.Funds,Is.Zero); Assert.That(restored.SoldThisCycle,Is.EqualTo(100));
        Assert.That(restored.TrySell(i,original.Cargo[i].Serial),Is.False); Assert.That(restored.Depart(4),Is.False);
        Assert.That(restored.Phase,Is.EqualTo(SalvagePhase.Failed)); Assert.That(restored.Quota,Is.EqualTo(320));
    }
}

public class SalvageDailyRulesTests
{
    [TestCase(1,2,250)][TestCase(2,2,350)][TestCase(6,2,800)][TestCase(1,1,190)][TestCase(1,4,380)]
    public void QuotaIsDailyAndScaledToCrew(int day,int crew,int expected)=>Assert.That(SalvageLedger.QuotaFor(day,crew),Is.EqualTo(expected));
    [Test] public void SurplusAndCargoCarryOverWithoutPayingNextQuota()
    {
        var run=new SalvageLedger(2);Assert.That(run.Depart(2),Is.True);
        for(int n=0;n<3;n++){Assert.That(run.TryCreate(0,240,out var i),Is.True);run.AcceptDelivery(i,run.Cargo[i].Serial);if(n<2)Assert.That(run.TrySell(i,run.Cargo[i].Serial),Is.True);}
        Assert.That(run.Return(new[]{true,true,false,false}),Is.True);
        Assert.That(run.Depart(2),Is.True);Assert.That(run.Cycle,Is.EqualTo(2));Assert.That(run.Day,Is.EqualTo(1));
        Assert.That(run.Funds,Is.EqualTo(230));Assert.That(run.SoldThisCycle,Is.Zero);Assert.That(run.StoredValue(),Is.EqualTo(240));
    }
    [Test] public void MissingDailyQuotaFailsAndScannerCannotBePurchased()
    {
        var run=new SalvageLedger(2);run.Depart(2);run.Return(new[]{true,false,false,false});
        Assert.That(run.Depart(2),Is.False);Assert.That(run.Phase,Is.EqualTo(SalvagePhase.Failed));
        Assert.That(SalvageLedger.EquipmentLimit(1),Is.Zero);Assert.That(SalvageLedger.EquipmentPrice(1),Is.EqualTo(-1));
    }
}

public class SalvageReliabilityTests
{
 [Test]
 public void DemoQuotaLeavesOneDollarToSellWithoutAddingFunds()
 {
  var ledger = new SalvageLedger(1);
  var prepare = typeof(SalvageLedger).GetMethod("BringSalesNearQuota",
   System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
  Assert.That(prepare.Invoke(ledger, null), Is.True);
  Assert.That(ledger.SoldThisCycle, Is.EqualTo(ledger.Quota - 1));
  Assert.That(ledger.TotalSold, Is.EqualTo(ledger.SoldThisCycle));
  Assert.That(ledger.Funds, Is.Zero);
  Assert.That(ledger.DayCompleted, Is.False);
  Assert.That(prepare.Invoke(ledger, null), Is.False);
 }

 [TestCase(false, false, true)]
 [TestCase(true, false, false)]
 [TestCase(false, true, false)]
 public void RecoveryKeepsOnlyAnUnfailedCheckpoint(bool sameMatch, bool serverFailed, bool shouldRestore)
 {
  var failedMatch = System.Guid.NewGuid();
  var checkpoint = new EchoProtocol.Networking.Authority.MatchAuthorityApiService.SalvageCloudState
  {
   matchId = (sameMatch ? failedMatch : System.Guid.NewGuid()).ToString(),
   failed = serverFailed,
   stateJson = "{}"
  };
  var resolve = typeof(EchoProtocol.Networking.Authority.MatchAuthorityRuntime).GetMethod(
   "GetRestorableSalvageState", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);

  Assert.That(resolve.Invoke(null, new object[] { checkpoint, failedMatch }), Is.EqualTo(shouldRestore ? "{}" : ""));
 }

 [Test]public void SoloCrewRemainsSoloOnNextDay()
 {
  var run=new SalvageLedger(1);run.Depart(1);run.TryCreate(0,240,out int i);run.AcceptDelivery(i,run.Cargo[i].Serial);run.TrySell(i,run.Cargo[i].Serial);run.Return(new[]{true,false,false,false});
  Assert.That(run.Depart(1),Is.True);Assert.That(run.CrewAtCycleStart,Is.EqualTo(1));Assert.That(run.Quota,Is.EqualTo(270));
 }
 [Test]public void WipeCannotCountCurrentDayAsCompleted()
 {
  var run=new SalvageLedger(1);run.Depart(1);run.TryCreate(0,240,out int i);run.AcceptDelivery(i,run.Cargo[i].Serial);run.TrySell(i,run.Cargo[i].Serial);run.Return(new bool[4]);run.Fail(true);
  Assert.That(SalvageLedger.CompletedLevelsFor(run.Cycle,run.Day,run.DayCompleted,run.SoldThisCycle,run.Quota),Is.Zero);
 }
 [Test]public void DangerContinuesIncreasingBeyondDayEight()=>Assert.That(SalvageRunState.MainEnemyDamage(20),Is.GreaterThan(SalvageRunState.MainEnemyDamage(8)));
 [Test]public void FinalCheckpointSurvivesResultOutboxSerialization()
 {
  var record=new EchoProtocol.Networking.Authority.PendingMatchResultRecord{salvageCheckpointJson="{test}",salvageCheckpointRevision=123};
  var copy=UnityEngine.JsonUtility.FromJson<EchoProtocol.Networking.Authority.PendingMatchResultRecord>(UnityEngine.JsonUtility.ToJson(record));
  Assert.That(copy.salvageCheckpointJson,Is.EqualTo("{test}"));Assert.That(copy.salvageCheckpointRevision,Is.EqualTo(123));
 }
}

public class SalvageIntegrityTests
{
 [Test]public void SpawnRollbackPreservesPreexistingWorldCargo()
 {
  var run=new SalvageLedger(2);run.Depart(2);run.TryCreate(0,240,out int old);run.TryCreate(2,80,out int fresh);
  run.RollbackSpawned(new[]{(fresh,run.Cargo[fresh].Serial)});
  Assert.That(run.Cargo[old].State,Is.EqualTo(SalvageCargoState.World));Assert.That(run.Cargo[fresh].State,Is.EqualTo(SalvageCargoState.Destroyed));
 }
 [Test]public void MemberTransferRetainsHealthPowersDeathAndEquipment()
 {
  var account=System.Guid.Parse("e21d6dd6-c159-4f89-a4a0-f5c6b458eb9d");
  var crew=new SalvageCrew{User=account.ToString("D"),SavedHealth=37,Tool=3,Uses=2,HealthRank=17,StrengthRank=2,StaminaRank=8,DeathDay=12,PowerDay=39,PowerPurchases=2};
  var restored=SalvageRunState.MemberProgress.From(crew,account).Crew();
  Assert.That(restored.User.ToString(),Is.EqualTo(account.ToString("D")));Assert.That(restored.SavedHealth,Is.EqualTo(37));Assert.That(restored.HealthRank,Is.EqualTo(17));Assert.That(restored.Tool,Is.EqualTo(3));Assert.That(restored.Uses,Is.EqualTo(2));Assert.That(restored.DeathDay,Is.EqualTo(12));Assert.That(restored.PowerPurchases,Is.EqualTo(2));
 }
}
