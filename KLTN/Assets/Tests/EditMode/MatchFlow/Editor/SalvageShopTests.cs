using NUnit.Framework;
using EchoProtocol.Salvage;
using EchoProtocol.Gameplay;
using EchoProtocol.Networking.Authority;
using UnityEditor;
using UnityEngine;
public class SalvageShopTests
{
 [TestCase(1, 700, 18)]
 [TestCase(2, 1100, 24)]
 [TestCase(3, 1500, 30)]
 [TestCase(4, 1900, 36)]
 public void DayThirtyCapsQuotaAndCargo(int crew, int quota, int cargo)
 {
  var rules = SalvageRunRules.Day30Defaults();
  Assert.That(rules.Quota(30, crew), Is.EqualTo(quota));
  Assert.That(rules.Quota(90, crew), Is.EqualTo(quota));
  Assert.That(SalvageLedger.CargoLimit(30, crew), Is.EqualTo(cargo));
  Assert.That(SalvageLedger.CargoLimit(90, crew), Is.EqualTo(cargo));
 }

 [Test]
 public void FixedPriceDoesNotDependOnDayOrIncomingValue()
 {
  var ledger = new SalvageLedger(2, SalvageRunRules.Day30Defaults());
  ledger.Restore(SalvagePhase.InDay, 80, 1, 0, 1100, 0, 0, 1, 2, false, 1, 0, 0);
  Assert.That(ledger.TryCreate(0, 2000, out int index), Is.True);
  Assert.That(ledger.Cargo[index].BaseValue, Is.EqualTo(190));
 }

 [Test]
 public void LargeCargoRequiresStrengthOrASecondGrip()
 {
  const int bed = 24;
  Assert.That(SalvageRunState.CanDragLargeAlone(0), Is.False);
  Assert.That(SalvageRunState.CanDragLargeAlone(1), Is.True);
  Assert.That(SalvageRunState.CanLiftCargo(bed, 1, 2, 30), Is.False);
  Assert.That(SalvageRunState.CanLiftCargo(bed, 1, 3, 35), Is.True);
  Assert.That(SalvageRunState.CanLiftCargo(bed, 2, 0, 40), Is.True);
 }
 [TestCase("SciFi", MatchDifficulty.Normal, true)]
 [TestCase("SciFi", MatchDifficulty.Hard, false)]
 [TestCase("SciFi", MatchDifficulty.Easy, false)]
 [TestCase("Scene_A", MatchDifficulty.Normal, false)]
 [TestCase("Scene_B", MatchDifficulty.Normal, false)]
 [TestCase("Salvage_SciFi", MatchDifficulty.Normal, false)]
 public void AdaptiveScopeIsResearchFacilityOnNormal(string scene, MatchDifficulty difficulty, bool allowed) =>
     Assert.That(MatchAuthorityRuntime.AllowsAdaptiveScenario(scene, difficulty), Is.EqualTo(allowed));

 [Test]
 public void ConfiguredRunUsesItsOwnQuotaAndShopPrices()
 {
  var rules = new SalvageRunRules { baseQuota = 300, prices = new[] { 1, 80, 70, 150, 1 } };
  var ledger = new SalvageLedger(2, rules);
  Assert.That(ledger.Quota, Is.EqualTo(300));
  ledger.Restore(SalvagePhase.Base, 1, 1, 2, 300, 0, 0, 1, 2, false, 1, 0, 0);
  Assert.That(ledger.TryPurchase(6, true), Is.True);
  Assert.That(ledger.TryPurchase(2, true), Is.True);
  Assert.That(ledger.Funds, Is.Zero);
 }
 [Test] public void CartIsNotSalvageIncomeOrRandomLoot()
 {
  var ledger=new SalvageLedger(2);Assert.That(ledger.TryCreateCart(out int cart),Is.True);
  int serial=ledger.Cargo[cart].Serial;
  Assert.That(ledger.TrySell(cart,serial),Is.False);
  ledger.Depart(2);ledger.TryCreate(0,240,out int item);ledger.AcceptDelivery(item,ledger.Cargo[item].Serial);
  Assert.That(ledger.TrySellAll(ledger.Revision,240),Is.True);
  Assert.That(ledger.Cargo[cart].State,Is.EqualTo(SalvageCargoState.Stored));
  Assert.That(ledger.Damage(cart,serial,100,true),Is.False);
  Assert.That(SalvageLedger.Types[SalvageLedger.CartDefinition].Pocketable,Is.False);
 }
 [Test] public void EmptyCartHasOpenTrayAndNoPackages()
 {
  var prefab=AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Salvage/Resources/Salvage/World/TransportCart.prefab");
  Assert.That(prefab,Is.Not.Null);
  foreach(var t in prefab.GetComponentsInChildren<Transform>())Assert.That(t.name.StartsWith("Package Set"),Is.False);
  Assert.That(prefab.GetComponentsInChildren<BoxCollider>().Length,Is.EqualTo(5));
  Assert.That(Resources.Load<Material>("Salvage/Tools/AidGreen"),Is.Not.Null);
 }
 [Test] public void ShopHasFiniteSharedStockAndNoInitialMoney()
 {
  var ledger=new SalvageLedger(2);
  Assert.That(SalvageLedger.EquipmentLimit(1),Is.Zero,"The scanner is standard equipment.");
  Assert.That(ledger.TryPurchase(1,true),Is.False);
  for(int product=2;product<=6;product++)
  {Assert.That(SalvageLedger.EquipmentLimit(product),Is.InRange(1,4));Assert.That(ledger.TryPurchase(product,true),Is.False);}
  Assert.That(SalvageLedger.EquipmentPrice(5),Is.GreaterThan(SalvageLedger.EquipmentPrice(3)));
 }
}
