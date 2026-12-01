using System;
using EchoProtocol.Settings;

namespace EchoProtocol.Salvage
{
    public enum SalvagePhase { Base, InDay, DaySummary, CycleSummary, Failed, Ended }
    public enum SalvageCargoState { Empty, World, Held, Stored, Sold, Destroyed, PhysicsHeld }
    public enum SalvageCargoMaterial { Metal, Plastic, Organic }

    [Serializable]
    public struct SalvageCargo
    {
        public int Serial, Definition, BaseValue, Integrity, Owner, Slot, GripMask;
        public SalvageCargoState State;
        public bool Delivered;
        public int Value => Math.Max(0, BaseValue * Math.Clamp(Integrity, 0, 100) / 100);
        public bool IsGrippedBy(int seat) => State == SalvageCargoState.PhysicsHeld
            && seat >= 0 && seat < SalvageLedger.CrewCapacity && (GripMask & (1 << seat)) != 0;
        public int GripperCount => (GripMask & 1) + ((GripMask >> 1) & 1) + ((GripMask >> 2) & 1) + ((GripMask >> 3) & 1);
    }

    public readonly struct SalvageScrapType
    {
        public readonly string Name, Visual;
        private readonly string _vietnameseName;
        public string DisplayName => GameLanguage.Choose(_vietnameseName ?? Name, Name);
        public readonly int MinValue, MaxValue;
        public readonly float Weight;
        public readonly bool Fragile, Noisy;
        public readonly bool Pocketable;
        public readonly SalvageCargoMaterial Material;
        public SalvageScrapType(string name, string visual, int min, int max, float weight,
            SalvageCargoMaterial material, bool fragile = false, bool noisy = false, bool pocketable = true, string vietnameseName = null)
        { Name = name; _vietnameseName = vietnameseName; Visual = visual; MinValue = min; MaxValue = max; Weight = weight;
          Material = material; Fragile = fragile; Noisy = noisy; Pocketable = pocketable; }
    }

    // Owns only the new Run rules. Player, tools, input, voice and HUD stay in ECHO.
    public sealed class SalvageLedger
    {
        public const int Capacity = 128, CrewCapacity = 4, ScrapSlots = 4, DaysPerCycle = 1;
        public const float DaySeconds = 600;
        public static readonly SalvageScrapType[] Types =
        {
            new("Power Core", "FuelCell", 160, 240, 18, SalvageCargoMaterial.Metal, vietnameseName:"Lõi năng lượng"),
            new("Industrial Battery", "FuelCell", 110, 170, 14, SalvageCargoMaterial.Metal, vietnameseName:"Ắc quy công nghiệp"),
            new("Research Scanner", "SurveyScanner", 45, 80, 3, SalvageCargoMaterial.Plastic, vietnameseName:"Máy quét nghiên cứu"),
            new("Communication Module", "Resonator", 35, 65, 2, SalvageCargoMaterial.Metal, vietnameseName:"Mô-đun liên lạc"),
            new("Medical Supplies", "UtilityCase", 35, 60, 2, SalvageCargoMaterial.Plastic, vietnameseName:"Vật tư y tế"),
            new("Security Actuator", "UtilityCase", 40, 75, 4, SalvageCargoMaterial.Metal, vietnameseName:"Bộ truyền động an ninh"),
            new("Biological Specimen", "AlienSpecimen", 90, 150, 6, SalvageCargoMaterial.Organic, fragile:true, vietnameseName:"Mẫu sinh vật"),
            new("Industrial Canister", "FuelCanister", 75, 120, 10, SalvageCargoMaterial.Metal, vietnameseName:"Bình chứa công nghiệp"),
            new("Tissue Sample", "OrganicSample", 55, 100, 3, SalvageCargoMaterial.Organic, fragile:true, vietnameseName:"Mẫu mô"),
            new("Unstable Resonator", "NoiseMaker", 100, 160, 5, SalvageCargoMaterial.Metal, noisy:true, vietnameseName:"Bộ cộng hưởng bất ổn"),
            new("Survey Case", "UtilityCase", 50, 85, 5, SalvageCargoMaterial.Plastic, vietnameseName:"Vali khảo sát"),
            new("Containment Device", "FuelCanister", 120, 190, 12, SalvageCargoMaterial.Metal, vietnameseName:"Thiết bị cách ly"),
            new("Fire Extinguisher", "FireExtinguisher", 30, 65, 4, SalvageCargoMaterial.Metal, vietnameseName:"Bình chữa cháy"),
            new("Security Camera", "SecurityCamera", 45, 85, 2, SalvageCargoMaterial.Metal, vietnameseName:"Camera an ninh"),
            new("Wall Light", "WallLight", 25, 50, 1, SalvageCargoMaterial.Plastic, vietnameseName:"Đèn tường"),
            new("Hanging Light", "HangingLight", 30, 60, 2, SalvageCargoMaterial.Metal, vietnameseName:"Đèn treo"),
            new("Utility Cart", "UtilityCart", 200, 300, 18, SalvageCargoMaterial.Metal, pocketable:false, vietnameseName:"Xe đẩy dụng cụ"),
            new("Waste Container", "WasteContainer", 60, 100, 12, SalvageCargoMaterial.Plastic, pocketable:false, vietnameseName:"Thùng rác"),
            new("Antique Clock", "AntiqueClock", 55, 100, 2, SalvageCargoMaterial.Metal, vietnameseName:"Đồng hồ cổ"),
            new("Table Lamp", "TableLamp", 35, 75, 2, SalvageCargoMaterial.Metal, fragile:true, vietnameseName:"Đèn bàn"),
            new("Ceramic Vase", "CeramicVase", 60, 110, 2, SalvageCargoMaterial.Plastic, fragile:true, vietnameseName:"Bình gốm"),
            new("Decorative Vase", "DecorativeVase", 50, 95, 2, SalvageCargoMaterial.Plastic, fragile:true, vietnameseName:"Bình trang trí"),
            new("Framed Painting", "FramedPainting", 45, 90, 2, SalvageCargoMaterial.Plastic, vietnameseName:"Tranh có khung"),
            new("Recovery Chair", "RecoveryChair", 90, 150, 8, SalvageCargoMaterial.Metal, pocketable:false, vietnameseName:"Ghế"),
            new("Hospital Bed", "HospitalBed", 240, 360, 32, SalvageCargoMaterial.Metal, pocketable:false, vietnameseName:"Giường bệnh"),
            new("Bunk Bed", "BunkBed", 280, 420, 38, SalvageCargoMaterial.Metal, pocketable:false, vietnameseName:"Giường tầng"),
            new("Storage Cabinet", "StorageCabinet", 190, 300, 30, SalvageCargoMaterial.Metal, pocketable:false, vietnameseName:"Tủ đựng đồ"),
            new("Recovery Sofa", "RecoverySofa", 200, 320, 26, SalvageCargoMaterial.Plastic, pocketable:false, vietnameseName:"Ghế sofa"),
            new("Utility Table", "UtilityTable", 130, 210, 15, SalvageCargoMaterial.Metal, pocketable:false, vietnameseName:"Bàn dụng cụ"),
            new("Recovery Bench", "RecoveryBench", 140, 220, 16, SalvageCargoMaterial.Metal, pocketable:false, vietnameseName:"Ghế băng"),
            new("Vehicle Relic", "VehicleRelic", 350, 520, 40, SalvageCargoMaterial.Metal, pocketable:false, vietnameseName:"Xe cũ"),
            new("Boat Relic", "BoatRelic", 300, 450, 34, SalvageCargoMaterial.Metal, pocketable:false, vietnameseName:"Thuyền cũ"),
            new("Ship Relic", "ShipRelic", 400, 600, 40, SalvageCargoMaterial.Metal, pocketable:false, vietnameseName:"Tàu cũ"),
            new("Saucer Relic", "SaucerRelic", 440, 650, 40, SalvageCargoMaterial.Metal, pocketable:false, vietnameseName:"Đĩa bay cũ"),
            new("Transport Cart", "TransportCart", 0, 0, 12, SalvageCargoMaterial.Metal, pocketable:false, vietnameseName:"Xe hàng")
        };

        public readonly SalvageCargo[] Cargo = new SalvageCargo[Capacity];
        public SalvagePhase Phase { get; private set; }
        // Serialized name retained for existing checkpoints; in daily rules Cycle is the absolute day number.
        public int Cycle { get; private set; } = 1;
        public int Day { get; private set; } = 1;
        public int Funds { get; private set; }
        public int Quota { get; private set; }
        public int SoldThisCycle { get; private set; }
        public int TotalSold { get; private set; }
        public int LastDayRecovered { get; private set; }
        public int LastDayLost { get; private set; }
        public int NextSerial { get; private set; } = 1;
        public int CrewAtCycleStart { get; private set; }
        public bool DayCompleted { get; private set; }
        public int Revision { get; private set; }

        private readonly SalvageRunRules _rules;

        public SalvageLedger(int crew, SalvageRunRules rules = null)
        {
            _rules = rules;
            CrewAtCycleStart = Math.Clamp(crew, 1, 4);
            Quota = RunQuota(1, CrewAtCycleStart);
        }

        public int RunQuota(int day, int crew) => _rules?.Quota(day, crew) ?? QuotaFor(day, crew);

        public static int QuotaFor(int cycle, int crew)
        {
            long baseQuota = 250L + 100L * (Math.Min(5, Math.Max(1, cycle)) - 1) + 150L * Math.Max(0, cycle - 5);
            double crewScale = .5 + .25 * Math.Clamp(crew, 1, 4);
            return (int)Math.Min(100000000, Math.Ceiling(baseQuota * crewScale / 10) * 10);
        }
        public static int CompletedLevelsFor(int cycle,int day,bool completed,int sold,int quota)=>Math.Max(0,cycle-1)+(completed&&sold>=quota?1:0);
        public static int CompletedDaysFor(int cycle,int day,bool completed)=>Math.Max(0,cycle-1)+(completed?1:0);

        internal bool BringSalesNearQuota()
        {
            if (Phase is not (SalvagePhase.Base or SalvagePhase.InDay or SalvagePhase.DaySummary)
                || SoldThisCycle >= Quota - 1) return false;
            int added = Quota - 1 - SoldThisCycle;
            SoldThisCycle += added;
            TotalSold = (int)Math.Min(int.MaxValue, (long)TotalSold + added);
            Revision++;
            return true;
        }
        public static int CartDefinition => Types.Length-1;
        public static int EquipmentPrice(int tool) => tool switch { 1 => -1, 2 => 65, 3 => 80, 4 => 70, 5 => 150, 6 => 450, _ => -1 };
        public static int EquipmentLimit(int tool) => tool switch {2=>2,3=>4,4=>2,5=>2,6=>1,_=>0};
        public bool TryCreateCart(out int index)
        {
            index=-1;
            if(Phase==SalvagePhase.InDay||Phase==SalvagePhase.Failed||Phase==SalvagePhase.Ended||NextSerial==int.MaxValue)return false;
            for(int i=0;i<Capacity;i++)
                if(Cargo[i].State==SalvageCargoState.Empty||Cargo[i].State==SalvageCargoState.Sold||Cargo[i].State==SalvageCargoState.Destroyed)
                {Cargo[i]=new SalvageCargo{Definition=CartDefinition,Serial=NextSerial++,Integrity=100,Owner=-1,Slot=-1,State=SalvageCargoState.Stored};index=i;Revision++;return true;}
            return false;
        }
        public static int MinimumLevel(int definition) => definition>=30?5:definition>=24&&definition<=29?3:1;
        public static float LootScale(int cycle) => 1f + .12f * Math.Min(1000, Math.Max(0, cycle - 1));
        private static readonly int[] FixedPrices =
        {
            190, 140, 65, 50, 45, 55, 120, 95, 75, 135, 65, 155, 45, 60, 35, 45, 235,
            75, 75, 55, 90, 70, 65, 110, 285, 330, 230, 250, 165, 175, 420, 370, 480, 550, 0
        };
        public static int FixedCargoPrice(int definition) => FixedPrices[definition];
        public static int CargoLimit(int day, int crew)
        {
            crew = Math.Clamp(crew, 1, 4);
            int start = 8 + 2 * crew;
            int maximum = 12 + 6 * crew;
            return start + (maximum - start) * (Math.Clamp(day, 1, 30) - 1) / 29;
        }

        public static float CarrySpeed(float kg) => kg <= 10 ? 1 : kg <= 25
            ? 1 - (kg - 10) / 15 * .15f : Math.Max(.75f, .85f - (kg - 25) / 15 * .1f);

        public bool TryCreate(int definition, int value, out int index)
        {
            index = -1;
            if (Phase != SalvagePhase.InDay || definition < 0 || definition >= Types.Length
                || NextSerial == int.MaxValue) return false;
            for (int i = 0; i < Cargo.Length; i++)
            {
                if (Cargo[i].State != SalvageCargoState.Empty && Cargo[i].State != SalvageCargoState.Sold && Cargo[i].State != SalvageCargoState.Destroyed) continue;
                var type = Types[definition];
                float scale = LootScale(Cycle);
                Cargo[i] = new SalvageCargo { Serial = NextSerial++, Definition = definition,
                    BaseValue = _rules?.fixedProgression == true ? FixedCargoPrice(definition)
                        : Math.Clamp(value, (int)(type.MinValue * scale), (int)(type.MaxValue * scale)), Integrity = 100,
                    Owner = -1, Slot = -1, State = SalvageCargoState.World };
                index = i; Revision++; return true;
            }
            return false;
        }
        public int FindHeld(int owner, int slot)
        {
            for (int i = 0; i < Cargo.Length; i++)
                if (Cargo[i].State == SalvageCargoState.Held && Cargo[i].Owner == owner
                    && Cargo[i].Slot == slot) return i;
            return -1;
        }
        public float Weight(int owner)
        {
            float result = 0;
            foreach (var item in Cargo) if (item.State == SalvageCargoState.Held && item.Owner == owner) result += Types[item.Definition].Weight;
            return result;
        }
        public bool TryPickup(int index, int serial, int owner, out int selected)
        {
            selected = -1;
            if (!IsItem(index, serial) || owner < 0 || owner >= CrewCapacity || Phase is SalvagePhase.Failed or SalvagePhase.Ended) return false;
            var item = Cargo[index];
            if ((item.State != SalvageCargoState.World && item.State != SalvageCargoState.Stored)
                || !Types[item.Definition].Pocketable || PhysicsHeld(owner)>=0) return false;
            for (int slot = 0; slot < ScrapSlots; slot++)
            {
                if (FindHeld(owner, slot) >= 0) continue;
                item.State = SalvageCargoState.Held; item.Owner = owner; item.Slot = slot;
                Cargo[index] = item; selected = slot; Revision++; return true;
            }
            return false;
        }
        public bool TryDrop(int index, int serial, int owner)
        {
            if (!IsItem(index, serial) || Cargo[index].State != SalvageCargoState.Held || Cargo[index].Owner != owner) return false;
            var item = Cargo[index]; item.State = SalvageCargoState.World; item.Owner = item.Slot = -1;
            Cargo[index] = item; Revision++; return true;
        }
        public int PhysicsHeld(int owner)
        { for(int i=0;i<Cargo.Length;i++)if(Cargo[i].IsGrippedBy(owner))return i;return -1; }
        public bool TryGrab(int index,int serial,int owner)
        {
            if(!IsItem(index,serial)||owner<0||owner>=CrewCapacity||PhysicsHeld(owner)>=0
                ||Phase==SalvagePhase.Failed||Phase==SalvagePhase.Ended)return false;
            var c=Cargo[index];
            if (c.State is not (SalvageCargoState.World or SalvageCargoState.Stored or SalvageCargoState.PhysicsHeld)) return false;
            if (Phase != SalvagePhase.InDay && c.State == SalvageCargoState.World && !Types[c.Definition].Pocketable) return false;
            if (c.State != SalvageCargoState.PhysicsHeld)
            {
                c.State = SalvageCargoState.PhysicsHeld;
                c.Owner = owner;
                c.GripMask = 0;
            }
            c.GripMask |= 1 << owner;
            Cargo[index] = c; Revision++; return true;
        }
        public bool TryRelease(int index,int serial,int owner)
        {
            if (!IsItem(index, serial) || !Cargo[index].IsGrippedBy(owner)) return false;
            var c = Cargo[index];
            c.GripMask &= ~(1 << owner);
            if (c.GripMask == 0) { c.State = SalvageCargoState.World; c.Owner = -1; }
            else if (c.Owner == owner)
                for (int seat = 0; seat < CrewCapacity; seat++)
                    if (c.IsGrippedBy(seat)) { c.Owner = seat; break; }
            Cargo[index] = c; Revision++; return true;
        }
        public bool AcceptDelivery(int index,int serial)
        {
            if(!IsItem(index,serial)||Cargo[index].State!=SalvageCargoState.World||Phase==SalvagePhase.Failed||Phase==SalvagePhase.Ended)return false;
            var c=Cargo[index];
            if (!c.Delivered && Phase == SalvagePhase.InDay) LastDayRecovered += c.Value;
            c.Delivered = true;
            c.State=SalvageCargoState.Stored;c.Owner=c.Slot=-1;Cargo[index]=c;Revision++;return true;
        }
        public void ReceivingChanged()=>Revision++;
        public int Store(int owner)
        {
            if (Phase != SalvagePhase.InDay) return 0;
            int count = 0;
            for (int i = 0; i < Cargo.Length; i++)
            {
                var item = Cargo[i]; if (item.State != SalvageCargoState.Held || item.Owner != owner) continue;
                item.State = SalvageCargoState.Stored; item.Owner = item.Slot = -1; Cargo[i] = item; count++;
            }
            if (count > 0) Revision++;
            return count;
        }
        public bool TryWithdraw(int index, int serial, int owner, out int selected)
        {
            selected = -1;
            if (!IsItem(index, serial) || Cargo[index].Definition==CartDefinition || Cargo[index].State != SalvageCargoState.Stored || Phase != SalvagePhase.InDay) return false;
            var original = Cargo[index]; var item = original; item.State = SalvageCargoState.World; Cargo[index] = item;
            if (TryPickup(index, serial, owner, out selected)) return true;
            Cargo[index] = original; return false;
        }
        public bool TrySell(int index, int serial)
        {
            if (!IsItem(index, serial) || Cargo[index].Definition==CartDefinition || Cargo[index].State != SalvageCargoState.Stored
                || Phase == SalvagePhase.Failed || Phase == SalvagePhase.Ended) return false;
            var item = Cargo[index];
            int surplus = SurplusFromSale(item.Value);
            if (SoldThisCycle > int.MaxValue - item.Value) return false;
            Funds = (int)Math.Min(int.MaxValue,(long)Funds+surplus); SoldThisCycle += item.Value; TotalSold = (int)Math.Min(int.MaxValue,(long)TotalSold+item.Value);
            item.State = SalvageCargoState.Sold; Cargo[index] = item; Revision++; return true;
        }
        public int SurplusFromSale(int value) => value <= 0 ? 0 : Math.Max(0, value - Math.Max(0, Quota - SoldThisCycle));
        public bool TrySpendPower(int price)
        {
            if (price <= 0 || Funds < price || Phase == SalvagePhase.InDay || Phase == SalvagePhase.Failed || Phase == SalvagePhase.Ended) return false;
            Funds -= price; Revision++; return true;
        }
        public bool TryPurchase(int tool, bool equipmentEmpty)
        {
            int price = tool is >= 2 and <= 6 && _rules != null ? _rules.prices[tool - 2] : EquipmentPrice(tool);
            if (!equipmentEmpty || price < 0 || Funds < price || Phase == SalvagePhase.InDay
                || Phase == SalvagePhase.Failed || Phase == SalvagePhase.Ended) return false;
            Funds -= price; Revision++; return true;
        }
        public int StoredValue()
        { int total = 0; foreach (var item in Cargo) if (item.State == SalvageCargoState.Stored) total += item.Value; return total; }
        public bool TrySellAll(int expectedRevision, int expectedValue)
        {
            if (expectedRevision != Revision || expectedValue <= 0 || StoredValue() != expectedValue
                || Phase == SalvagePhase.Failed || Phase == SalvagePhase.Ended
                || SoldThisCycle > int.MaxValue - expectedValue) return false;
            for (int i = 0; i < Cargo.Length; i++)
            { var item = Cargo[i]; if (item.State != SalvageCargoState.Stored || item.Definition==CartDefinition) continue; item.State = SalvageCargoState.Sold; Cargo[i] = item; }
            Funds = (int)Math.Min(int.MaxValue,(long)Funds+SurplusFromSale(expectedValue)); SoldThisCycle += expectedValue; TotalSold = (int)Math.Min(int.MaxValue,(long)TotalSold+expectedValue); Revision++; return true;
        }
        public bool Damage(int index, int serial, int amount, bool physicsImpact=false)
        {
            if (!IsItem(index, serial) || Cargo[index].Definition==CartDefinition || Phase != SalvagePhase.InDay || (Cargo[index].State != SalvageCargoState.World && Cargo[index].State != SalvageCargoState.PhysicsHeld)
                || (!Types[Cargo[index].Definition].Fragile&&!physicsImpact) || amount <= 0) return false;
            var item = Cargo[index]; item.Integrity = Math.Max(0, item.Integrity - Math.Min(100, amount));
            if (item.Integrity == 0 || item.Value==0) item.State = SalvageCargoState.Destroyed;
            Cargo[index] = item; Revision++; return true;
        }
        public bool LoseWorldCargo(int index, int serial)
        {
            if (!IsItem(index, serial) || Cargo[index].Definition==CartDefinition || Phase != SalvagePhase.InDay || Cargo[index].State != SalvageCargoState.World) return false;
            var item = Cargo[index]; LastDayLost += item.Value; item.State = SalvageCargoState.Destroyed;
            Cargo[index] = item; Revision++; return true;
        }
        public bool Depart(int connectedCrew)
        {
            if (Phase != SalvagePhase.Base && Phase != SalvagePhase.DaySummary && Phase != SalvagePhase.CycleSummary) return false;
            if (DayCompleted)
            {
                if (Day == DaysPerCycle)
                {
                    if (SoldThisCycle < Quota) { Phase = SalvagePhase.Failed; Revision++; return false; }
                    Phase = SalvagePhase.CycleSummary; Cycle++; Day = 1; SoldThisCycle = 0;
                    CrewAtCycleStart = Math.Clamp(connectedCrew, 1, 4); Quota = RunQuota(Cycle, CrewAtCycleStart);
                    DayCompleted = false; Revision++;
                }
                DayCompleted = false;
            }
            Phase = SalvagePhase.InDay; LastDayRecovered = LastDayLost = 0; Revision++; return true;
        }
        public bool Return(bool[] survivors)
        {
            if (Phase != SalvagePhase.InDay || survivors == null || survivors.Length != CrewCapacity) return false;
            for (int i = 0; i < Cargo.Length; i++)
            {
                var item = Cargo[i];
                if (item.State == SalvageCargoState.Held && (item.Owner == -1
                    || item.Owner >= 0 && item.Owner < survivors.Length && survivors[item.Owner]))
                { continue; }
                else if (item.State == SalvageCargoState.World || item.State == SalvageCargoState.Held || item.State == SalvageCargoState.PhysicsHeld)
                { LastDayLost += item.Value; item.State = SalvageCargoState.Destroyed; item.Owner = item.Slot = -1; }
                Cargo[i] = item;
            }
            DayCompleted = true; Phase = SalvagePhase.DaySummary; Revision++; return true;
        }
        public void RollbackSpawned(System.Collections.Generic.IEnumerable<(int index,int serial)> created)
        {
            foreach(var entry in created)if(IsItem(entry.index,entry.serial)&&Cargo[entry.index].State==SalvageCargoState.World)
            {var c=Cargo[entry.index];c.State=SalvageCargoState.Destroyed;Cargo[entry.index]=c;Revision++;}
        }
        public void Fail(bool invalidateDay=false) { if(invalidateDay)DayCompleted=false; Phase=SalvagePhase.Failed; Revision++; }
        public bool End()
        {
            if (Phase == SalvagePhase.InDay || Phase == SalvagePhase.Ended || Phase == SalvagePhase.Failed) return false;
            Phase = SalvagePhase.Ended; Revision++; return true;
        }
        public bool IsItem(int index, int serial) => index >= 0 && index < Capacity && serial > 0 && Cargo[index].Serial == serial;

        // Replicated snapshot restores the same ledger after reconnect/host takeover.
        public void Restore(SalvagePhase phase, int cycle, int day, int funds, int quota, int sold, int total,
            int nextSerial, int crew, bool completed, int revision, int recovered, int lost)
        {
            if (!Enum.IsDefined(typeof(SalvagePhase), phase) || cycle < 1 || day < 1 || day > DaysPerCycle
                || funds < 0 || quota < 1 || sold < 0 || total < 0 || nextSerial < 1 || crew < 1 || crew > 4)
                throw new InvalidOperationException("Invalid Salvage snapshot.");
            Phase = phase; Cycle = cycle; Day = day; Funds = funds; Quota = quota; SoldThisCycle = sold;
            TotalSold = total; NextSerial = nextSerial; CrewAtCycleStart = crew; DayCompleted = completed;
            Revision = revision; LastDayRecovered = recovered; LastDayLost = lost;
        }
    }
}
