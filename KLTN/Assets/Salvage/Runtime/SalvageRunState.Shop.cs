using EchoProtocol.Networking;
using Fusion;
using UnityEngine;
namespace EchoProtocol.Salvage
{
    [System.Serializable]
    public sealed class SalvageRunRules
    {
        public int daySeconds = 600;
        public int baseQuota = 250, earlyQuotaStep = 100, lateQuotaStep = 150, lootBudgetPercent = 190;
        public int[] prices = {65, 80, 70, 150, 450};
        public int[] dailyStock = {2, 4, 2, 2, 1};
        public int[] runLimits = {8, 16, 8, 6, 2};
        public int mainLimit = 3, minionLimit = 6, mainSecondDay = 5, mainThirdDay = 8;
        public int[] minionIncreaseDays = {3, 5, 8};
        public int[] mainDamage = {25, 30, 35, 2};
        public int minionDamagePercent = 100;
        public bool fixedProgression;

        public static SalvageRunRules Day30Defaults() => new SalvageRunRules { fixedProgression = true, lootBudgetPercent = 160 };

        public int Quota(int day, int crew)
        {
            if (fixedProgression)
            {
                int start = crew switch { 1 => 190, 2 => 250, 3 => 320, _ => 380 };
                int maximum = 300 + 400 * crew;
                return 10 * ((start * 29 + (maximum - start) * (Mathf.Clamp(day, 1, 30) - 1) + 145) / 290);
            }
            long basis = baseQuota + (long)earlyQuotaStep * (System.Math.Min(5, day) - 1)
                + (long)lateQuotaStep * System.Math.Max(0, day - 5);
            return (int)System.Math.Min(100000000, System.Math.Ceiling(basis * (.5 + .25 * crew) / 10) * 10);
        }
    }

    public sealed partial class SalvageRunState
    {
        [Networked] private NetworkString<_128> RulesVersion { get; set; }
        [Networked] private NetworkString<_512> RulesJson { get; set; }
        [Networked, Capacity(5)] private NetworkArray<int> RunPurchases => default;

        private string _parsedRulesJson;
        private SalvageRunRules _parsedRules;
        private SalvageRunRules Rules
        {
            get
            {
                string json = RulesJson.ToString();
                if (_parsedRules == null || json != _parsedRulesJson)
                {
                    _parsedRules = string.IsNullOrEmpty(json) ? new SalvageRunRules() : JsonUtility.FromJson<SalvageRunRules>(json);
                    _parsedRulesJson = json;
                }
                return _parsedRules;
            }
        }

        public int EquipmentPrice(int product) => Rules.prices[product - 2];
        public int EquipmentRunRemaining(int product) => Mathf.Max(0, Rules.runLimits[product - 2] - RunPurchases[product - 2]);
        public float ScaleMinionDamage(float damage) => damage * (Rules.minionDamagePercent / 100f);

        public int EquipmentRemaining(int product)
        {
            if(product<2||product>6)return 0;
            if(product==6 && (CartPurchaseLevel==Cycle || HasCart()))return 0;
            int today = DailyStock(product) - (ShopDay == Cycle * 3 + Day ? ShopBought[product - 1] : 0);
            return Mathf.Min(EquipmentRunRemaining(product), Mathf.Max(0, today));
        }
        public int DailyStock(int product)
        {
            if (product is 3 or 5 && !EchoProtocol.UI.LobbyGameplaySettings.Enabled("medkits", Runner)) return 0;
            if (product < 2 || product > 6) return 0;
            int max=Rules.dailyStock[product - 2];
            if(max<=0)return 0;
            // Stable per run/day and identical on every peer; at least one small medkit.
            uint seed=unchecked((uint)(ShopSeed ^ Cycle*73856093 ^ product*19349663));
            seed ^= seed << 13; seed ^= seed >> 17; seed ^= seed << 5;
            return product==3 ? 1+(int)(seed%(uint)max) : (int)(seed%(uint)(max+1));
        }
        private bool HasCart()
        {
            for(int i=0;i<Items.Length;i++)if(Cargo(i).Definition==SalvageLedger.CartDefinition &&
                (Cargo(i).State==SalvageCargoState.Stored||Cargo(i).State==SalvageCargoState.World||Cargo(i).State==SalvageCargoState.PhysicsHeld))return true;
            return false;
        }
        private bool BuyEquipment(NetworkObject player,int product)
        {
            if(!AtTerminal(player)||EquipmentRemaining(product)<=0 || _ledger==null)return false;
            var state=player.GetComponent<LobbyPlayerState>();
            bool cart=product==6;
            Vector3 cartPosition=default;
            if(cart && !FindCartDelivery(out cartPosition))return false;
            if(cart)
            {
                bool free=false;foreach(var cargo in _ledger.Cargo)if(cargo.State==SalvageCargoState.Empty||cargo.State==SalvageCargoState.Sold||cargo.State==SalvageCargoState.Destroyed){free=true;break;}
                if(!free)return false;
            }
            if(!_ledger.TryPurchase(product,cart||state.ToolId==0))return false;
            if(ShopDay!=Cycle*3+Day){for(int i=0;i<6;i++)ShopBought.Set(i,0);ShopDay=Cycle*3+Day;}
            ShopBought.Set(product-1,ShopBought[product-1]+1);
            RunPurchases.Set(product - 2, RunPurchases[product - 2] + 1);
            if(!cart)state.SetGameplayToolId(product==5?3:product,product==5?2:product==3?1:LobbyPlayerState.ConfiguredMultiUseTeamToolUses);
            else
            {
                _ledger.TryCreateCart(out int index);CartPurchaseLevel=Cycle;Publish();
                SetCargoPose(index,cartPosition,Quaternion.identity,Vector3.zero);
                if(WorldItems.TryGetValue(index,out var previous)&&previous!=null)Runner.Despawn(previous.Object);
                int serial=Cargo(index).Serial;
                Runner.Spawn(Site.ScrapPrefab,cartPosition,Quaternion.identity,null,(_,obj)=>{var s=obj.GetComponent<SalvageScrap>();s.Index=index;s.Serial=serial;});
            }
            return true;
        }

        private string EquipmentPurchaseBlocker(NetworkObject player, int product)
        {
            if (product < 2 || product > 6 || _ledger == null || !AtTerminal(player)) return ActionRejectedFeedback;
            if (EquipmentRunRemaining(product) <= 0) return "SHOP_RUN_LIMIT";
            if (EquipmentRemaining(product) <= 0) return "SHOP_SOLD_OUT";
            if (product != 6 && player.GetComponent<LobbyPlayerState>().ToolId != 0) return "SHOP_SLOT_FULL";
            int shortage = EquipmentPrice(product) - _ledger.Funds;
            return shortage > 0 ? FundsShortageFeedback + shortage : null;
        }
        private bool FindCartDelivery(out Vector3 result)
        {
            var terminal=Site.TerminalPoint.position;
            for(int i=0;i<16;i++)
            {
                float angle=i*Mathf.PI/8;
                var candidate=terminal+new Vector3(Mathf.Cos(angle)*2.2f,0,Mathf.Sin(angle)*2.2f);
                if(!Physics.Raycast(candidate+Vector3.up*2,Vector3.down,out var floor,4,~0,QueryTriggerInteraction.Ignore))continue;
                candidate=floor.point+Vector3.up*.04f;
                if(!Site.ContainsCargo(new Bounds(candidate+Vector3.up*.6f,new Vector3(1.6f,1.2f,2.1f))))continue;
                if(Physics.CheckBox(candidate+Vector3.up*.6f,new Vector3(.8f,.55f,1.05f),Quaternion.identity,~0,QueryTriggerInteraction.Ignore))continue;
                result=candidate;return true;
            }
            result=default;return false;
        }
    }
}
