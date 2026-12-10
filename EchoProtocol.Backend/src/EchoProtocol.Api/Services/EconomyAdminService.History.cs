using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Nodes;
using EchoProtocol.Api.Common;
using EchoProtocol.Api.DTOs.Admin;
using EchoProtocol.Api.Entities;
using Microsoft.EntityFrameworkCore;

namespace EchoProtocol.Api.Services;

public sealed class EconomyHistoryQuery : AdminPagedQuery
{
    [RegularExpression("REWARD_SAVE|SHOP_SALE_BATCH_NEW|SHOP_SALE_BATCH_END")]
    public string? Action { get; set; }
}

public sealed record EconomyHistoryEntry(Guid Id, string Action, Guid TargetId, Guid AdminUserId, string? AdminName,
    DateTime CreatedAtUtc, string? ItemName, string? Reason, JsonElement? Before, JsonElement? After);

public sealed partial class EconomyAdminService
{
    private static readonly JsonSerializerOptions HistoryJson = new(JsonSerializerDefaults.Web);

    private static string RewardHistorySnapshot(RewardConfiguration configuration)
    {
        var snapshot = JsonSerializer.SerializeToNode(configuration, HistoryJson)!.AsObject();
        snapshot.Remove("id");
        snapshot.Remove("effectiveAtUtc");
        snapshot.Remove("updatedByUserId");
        snapshot.Remove("auditReason");
        return snapshot.ToJsonString();
    }

    private static string SaleHistorySnapshot(ShopSaleBatch batch) =>
        JsonSerializer.Serialize(new
        {
            batch.Quantity, batch.SoldCount, batch.StartsAtUtc, batch.EndsAtUtc,
            batch.EndedEarlyAtUtc, batch.ReturnToRegularSale
        }, HistoryJson);

    private void RecordEconomyChange(Guid admin, Guid target, string action, DateTime now,
        string? before, string after, string? reason)
    {
        db.AdminModerationActions.Add(new AdminModerationAction
        {
            Id = Guid.NewGuid(), AdminUserId = admin, TargetId = target, Action = action, CreatedAtUtc = now,
            Reason = reason?.Trim() ?? "", EconomyBeforeJson = before, EconomyAfterJson = after
        });
    }

    public async Task<ServiceResult<object>> GetHistoryAsync(EconomyHistoryQuery query, CancellationToken ct)
    {
        var actions = db.AdminModerationActions.AsNoTracking()
            .Where(entry => entry.Action == "REWARD_SAVE" || entry.Action == "SHOP_SALE_BATCH_NEW" || entry.Action == "SHOP_SALE_BATCH_END");
        if (!string.IsNullOrEmpty(query.Action)) actions = actions.Where(entry => entry.Action == query.Action);

        var pageSize = Math.Clamp(query.PageSize, 1, 50);
        var total = await actions.CountAsync(ct);
        var pages = (int)Math.Ceiling((double)total / pageSize);
        var page = Math.Clamp(query.Page, 1, Math.Max(1, pages));
        var rows = await actions.OrderByDescending(entry => entry.CreatedAtUtc).ThenByDescending(entry => entry.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var actorIds = rows.Select(entry => entry.AdminUserId).Distinct().ToArray();
        var actors = await db.Users.AsNoTracking().Where(user => actorIds.Contains(user.Id))
            .Select(user => new { user.Id, user.Username, DisplayName = user.PlayerProfile == null ? null : user.PlayerProfile.DisplayName })
            .ToDictionaryAsync(user => user.Id, user => string.IsNullOrWhiteSpace(user.DisplayName) ? user.Username : user.DisplayName, ct);
        var batchIds = rows.Where(entry => entry.Action != "REWARD_SAVE").Select(entry => entry.TargetId).Distinct().ToArray();
        var items = await (from batch in db.ShopSaleBatches.AsNoTracking()
                           join item in db.ShopItems.AsNoTracking() on batch.ShopItemId equals item.ItemId
                           where batchIds.Contains(batch.Id)
                           select new { Batch = batch, item.ItemName }).ToDictionaryAsync(entry => entry.Batch.Id, ct);

        var entries = rows.Select(entry =>
        {
            var sale = items.GetValueOrDefault(entry.TargetId);
            var legacyClose = entry.Action == "SHOP_SALE_BATCH_END" && entry.EconomyAfterJson == null;
            var after = ReadHistorySnapshot(entry.EconomyAfterJson);
            if (legacyClose && sale != null && sale.Batch.EndedEarlyAtUtc == entry.CreatedAtUtc)
            {
                var batch = sale.Batch;
                after = JsonSerializer.SerializeToElement(new
                {
                    batch.Quantity, batch.StartsAtUtc, batch.EndsAtUtc, batch.EndedEarlyAtUtc,
                    batch.ReturnToRegularSale
                }, HistoryJson);
            }
            var reason = string.IsNullOrWhiteSpace(entry.Reason) ||
                (legacyClose && entry.Reason is "Return to regular sale" or "Close sale") ? null : entry.Reason;
            return new EconomyHistoryEntry(entry.Id, entry.Action, entry.TargetId, entry.AdminUserId,
                actors.GetValueOrDefault(entry.AdminUserId), entry.CreatedAtUtc, sale?.ItemName, reason,
                ReadHistorySnapshot(entry.EconomyBeforeJson), after);
        }).ToArray();
        return ServiceResult<object>.Success(new AdminPagedResponse<EconomyHistoryEntry>
        {
            Items = entries, Page = page, PageSize = pageSize, TotalPages = pages, TotalItems = total
        });
    }

    private static JsonElement? ReadHistorySnapshot(string? snapshot) =>
        snapshot == null ? null : JsonSerializer.Deserialize<JsonElement>(snapshot);
}
