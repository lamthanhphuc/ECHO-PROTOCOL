using System.Text.Json;
using EchoProtocol.Api.DTOs.MatchResults;
using EchoProtocol.Api.Entities;
namespace EchoProtocol.Api.Services;

// Structural and cross-field validation of host-authoritative saves. The host still owns simulation.
public static class SalvageDailyCheckpoint
{
    public static int CompletedDays(JsonElement root)=>root.GetProperty("cycle").GetInt32()-1+
        (root.GetProperty("completed").GetBoolean()&&root.GetProperty("sold").GetInt32()>=root.GetProperty("quota").GetInt32()?1:0);
    public static int DemoStartDay(JsonElement root) =>
        root.TryGetProperty("demoStartDay", out var demo) ? demo.GetInt32() : 0;

    internal static bool HasAssistedCheckpoint(SalvageCheckpoint? checkpoint) =>
        HasEvidence(checkpoint?.StateJson, "demoStartDay",
            value => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int day) && day > 0) ||
        HasEvidence(checkpoint?.StateJson, "demoAssistanceUsed", value => value.ValueKind == JsonValueKind.True) ||
        HasEvidence(checkpoint?.ResultJson, "usedDebugCheats", value => value.ValueKind == JsonValueKind.True);

    private static bool HasEvidence(string? json, string property, Func<JsonElement, bool> isMarked)
    {
        if (string.IsNullOrEmpty(json)) return false;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty(property, out var value) && isMarked(value);
        }
        catch (JsonException) { return false; }
    }
    public static int LeaderboardDays(JsonElement root) =>
        Math.Max(0, CompletedDays(root) - Math.Max(0, DemoStartDay(root) - 1));
    public static int Quota(int day,int crew)=>(int)Math.Min(100000000,Math.Ceiling((250L+100L*(Math.Min(5,day)-1)+150L*Math.Max(0,day-5))*(.5+.25*crew)/10)*10);
    private static bool FiniteVector(JsonElement value,bool rotation=false)=>
        float.IsFinite(value.GetProperty("x").GetSingle())&&float.IsFinite(value.GetProperty("y").GetSingle())&&float.IsFinite(value.GetProperty("z").GetSingle())&&(!rotation||float.IsFinite(value.GetProperty("w").GetSingle()));
    public static bool Valid(JsonElement root,SubmitMatchResultRequest result, SalvageRunRules? rules = null)
    {
        try
        {
            int day=root.GetProperty("cycle").GetInt32(), crew=root.GetProperty("crew").GetInt32();
            if(day<1||crew is <1 or >4||root.GetProperty("day").GetInt32()!=1||root.GetProperty("version").GetInt32()!=2
                ||root.GetProperty("quota").GetInt32()!=(rules?.Quota(day,crew) ?? Quota(day,crew))||root.GetProperty("sold").GetInt32()<0
                ||root.GetProperty("total").GetInt32()<root.GetProperty("sold").GetInt32()||root.GetProperty("funds").GetInt32()<0)return false;
            int completed=CompletedDays(root),start=root.TryGetProperty("rewardStartDays",out var s)?s.GetInt32():0;
            int demoStart = DemoStartDay(root);
            if (demoStart != 0 && (demoStart < 2 || demoStart > Math.Min(day, 10000))) return false;
            int played = completed - Math.Max(start, demoStart - 1);
            if(start<0||start>completed||result.SalvageCompletedDays!=played||result.SalvageCompletedLevels!=played)return false;
            int next=root.GetProperty("next").GetInt32();if(next<1)return false;
            var ids=new HashSet<int>();
            var cargo=root.GetProperty("cargo");if(cargo.GetArrayLength()!=128)return false;
            foreach(var c in cargo.EnumerateArray())
            {
                int state=c.GetProperty("State").GetInt32();
                if(state is <0 or >5 or 1||c.GetProperty("Definition").GetInt32() is <0 or >34
                    ||c.GetProperty("Integrity").GetInt32() is <0 or >100||c.GetProperty("BaseValue").GetInt32() is <0 or >10000000)return false;
                if(state is 2 or 3)
                {int id=c.GetProperty("Serial").GetInt32();if(id<1||id>=next||!ids.Add(id))return false;}
            }
            foreach(var name in new[]{"positions","rotations","cargoOwners"})if(root.GetProperty(name).GetArrayLength()!=128)return false;
            foreach(var v in root.GetProperty("positions").EnumerateArray())if(!FiniteVector(v))return false;
            foreach(var v in root.GetProperty("rotations").EnumerateArray())if(!FiniteVector(v,true))return false;
            var owners=root.GetProperty("cargoOwners").EnumerateArray().ToArray();int index=0;
            var slots=new HashSet<(Guid,int)>();
            foreach(var c in cargo.EnumerateArray())
            {
                if(c.GetProperty("State").GetInt32()==2)
                {
                    int slot=c.GetProperty("Slot").GetInt32(),definition=c.GetProperty("Definition").GetInt32();
                    if(slot is <0 or >3||!(definition<=15||definition is >=18 and <=22)||!Guid.TryParse(owners[index].GetString(),out var owner)||!slots.Add((owner,slot)))return false;
                }
                index++;
            }
            var players=root.GetProperty("players");if(players.GetArrayLength()>64)return false;
            var users=new HashSet<Guid>();
            foreach(var p in players.EnumerateArray())
            {
                if(!Guid.TryParse(p.GetProperty("user").GetString(),out var id)||!users.Add(id))return false;
                foreach(var rank in new[]{"speed","recovery","strength"})if(p.GetProperty(rank).GetInt32() is <0 or >3)return false;
                foreach(var rank in new[]{"health","stamina"})if(p.GetProperty(rank).GetInt32()<0)return false;
                if(p.GetProperty("tool").GetInt32() is <0 or >4||p.GetProperty("uses").GetInt32() is <0 or >3
                    ||p.GetProperty("deathDay").GetInt32()<0||p.GetProperty("deathDay").GetInt32()>day||p.GetProperty("purchases").GetInt32() is <0 or >2||!float.IsFinite(p.GetProperty("currentHealth").GetSingle())||p.GetProperty("currentHealth").GetSingle()<0)return false;
            }
            var stock=root.GetProperty("shop");if(stock.GetArrayLength()!=6)return false;
            foreach(var value in stock.EnumerateArray())if(value.GetInt32() is <0 or >4)return false;
            if (root.TryGetProperty("runPurchases", out var purchases))
            {
                if (purchases.GetArrayLength() != 5) return false;
                var limits = (rules ?? new SalvageRunRules()).RunLimits;
                for (var i = 0; i < limits.Length; i++)
                    if (purchases[i].GetInt32() < stock[i + 1].GetInt32() || purchases[i].GetInt32() > limits[i]
                        || (rules != null && stock[i + 1].GetInt32() > rules.DailyStock[i])) return false;
            }
            else if (rules != null) return false;
            if(root.TryGetProperty("storedTools",out var tools)&&tools.ValueKind==JsonValueKind.Array)
            {
                if(tools.GetArrayLength()>1024)return false;
                foreach(var t in tools.EnumerateArray())if(t.GetProperty("tool").GetInt32() is <2 or >4||t.GetProperty("uses").GetInt32() is <1 or >3||!FiniteVector(t.GetProperty("position"))||!FiniteVector(t.GetProperty("rotation"),true))return false;
            }
            return true;
        }
        catch(Exception ex) when(ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException){return false;}
    }
}
