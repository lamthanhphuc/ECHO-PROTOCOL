using System.Text.Json;

namespace EchoProtocol.Api.Services;

public sealed class SalvageRunRules
{
    public const string Protocol = "SALVAGE-1";
    public const string Day30Version = "SALVAGE-BUILTIN-DAY30";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public int DaySeconds { get; init; } = 600;
    public int BaseQuota { get; init; } = 250;
    public int EarlyQuotaStep { get; init; } = 100;
    public int LateQuotaStep { get; init; } = 150;
    public int LootBudgetPercent { get; init; } = 190;
    public int[] Prices { get; init; } = [65, 80, 70, 150, 450];
    public int[] DailyStock { get; init; } = [2, 4, 2, 2, 1];
    public int[] RunLimits { get; init; } = [8, 16, 8, 6, 2];
    public int MainLimit { get; init; } = 3;
    public int MinionLimit { get; init; } = 6;
    public int MainSecondDay { get; init; } = 5;
    public int MainThirdDay { get; init; } = 8;
    public int[] MinionIncreaseDays { get; init; } = [3, 5, 8];
    public int[] MainDamage { get; init; } = [25, 30, 35, 2];
    public int MinionDamagePercent { get; init; } = 100;
    public bool FixedProgression { get; set; }

    public static SalvageRunRules Day30Defaults() => new() { FixedProgression = true, LootBudgetPercent = 160 };

    public int Quota(int day, int crew)
    {
        if (FixedProgression)
        {
            var start = crew switch { 1 => 190, 2 => 250, 3 => 320, _ => 380 };
            var maximum = 300 + 400 * crew;
            return 10 * ((start * 29 + (maximum - start) * (Math.Clamp(day, 1, 30) - 1) + 145) / 290);
        }
        var basis = BaseQuota + (long)EarlyQuotaStep * (Math.Min(5, day) - 1)
            + (long)LateQuotaStep * Math.Max(0, day - 5);
        return (int)Math.Min(100000000, Math.Ceiling(basis * (.5 + .25 * crew) / 10) * 10);
    }

    public static SalvageRunRules? Read(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload) || payload.Length > 4096) return null;
        try
        {
            var rules = JsonSerializer.Deserialize<SalvageRunRules>(payload, Json);
            return rules is not null && rules.IsValid() ? rules : null;
        }
        catch (JsonException) { return null; }
    }

    public string Serialize() => JsonSerializer.Serialize(this, Json);

    private bool IsValid() =>
        DaySeconds is >= 120 and <= 1800 && BaseQuota is >= 10 and <= 600
        && EarlyQuotaStep is >= 0 and <= 200 && LateQuotaStep is >= 0 and <= 300
        && LootBudgetPercent is >= 110 and <= 250
        && ValuesIn(Prices, 5, 1, 100000) && ValuesIn(DailyStock, 5, 0, 4)
        && DailyStock[4] <= 1 && ValuesIn(RunLimits, 5, 0, 10000)
        && MainLimit is >= 0 and <= 3 && MinionLimit is >= 0 and <= 6
        && MainSecondDay is >= 2 and <= 100 && MainThirdDay > MainSecondDay && MainThirdDay <= 100
        && ValuesIn(MinionIncreaseDays, 3, 2, 100)
        && MinionIncreaseDays[0] < MinionIncreaseDays[1] && MinionIncreaseDays[1] < MinionIncreaseDays[2]
        && ValuesIn(MainDamage, 4, 0, 100) && MinionDamagePercent is >= 0 and <= 200;

    private static bool ValuesIn(int[]? values, int count, int min, int max) =>
        values?.Length == count && values.All(value => value >= min && value <= max);
}
