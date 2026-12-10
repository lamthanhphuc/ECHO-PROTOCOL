using System.Globalization;
using EchoProtocol.Api.Common;
using EchoProtocol.Api.Configurations;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.DTOs.Inventory;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Services.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EchoProtocol.Api.Services;

public sealed class LoadoutService : ILoadoutService
{
    public const string CharacterSlot = "CHARACTER";
    public const string CharacterCategory = ShopItemCategories.Character;
    public const string TeamToolCategory = ShopItemCategories.TeamTool;
    private const string OutfitSlot = "CHARACTER_OUTFIT";
    private const string PetSlot = "PET";
    private const string PetSkinSlot = "PET_SKIN";
    private const string PrimaryToolSlot = "TEAM_TOOL_1";
    private const string TeamToolPrefix = "TEAM_TOOL_";

    private readonly AppDbContext _db;
    private readonly TimeProvider _timeProvider;
    private readonly int _teamToolSlotCount;

    public LoadoutService(
        AppDbContext db,
        TimeProvider timeProvider,
        IOptions<LoadoutSettings> settings)
    {
        _db = db;
        _timeProvider = timeProvider;
        _teamToolSlotCount = settings.Value.TeamToolSlotCount;
    }

    public async Task<ServiceResult<PlayerLoadoutResponse>> GetCurrentAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var revision = await _db.PlayerProfiles.Where(p => p.UserId == userId)
            .Select(p => p.PreferredLoadoutRevision).SingleOrDefaultAsync(cancellationToken);
        var items = await QueryLoadout(userId).ToArrayAsync(cancellationToken);
        return ServiceResult<PlayerLoadoutResponse>.Success(new PlayerLoadoutResponse
        {
            Revision = revision,
            Character = items.SingleOrDefault(item => item.SlotId == CharacterSlot),
            Outfit = items.SingleOrDefault(item => item.SlotId == OutfitSlot),
            Pet = items.SingleOrDefault(item => item.SlotId == PetSlot),
            PetSkin = items.SingleOrDefault(item => item.SlotId == PetSkinSlot),
            TeamTools = items.Where(item =>
                    ResolveSlot(item.SlotId) is { IsTeamTool: true })
                .OrderBy(item => ParseTeamToolIndex(item.SlotId))
                .ToArray()
        }, "Loadout retrieved");
    }

    public async Task<ServiceResult<PlayerLoadoutResponse>> SavePreferredAsync(
        Guid userId, PreferredLoadoutRequest request, CancellationToken ct)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        if (!await LockUserAsync(userId, ct))
            return Failure<PlayerLoadoutResponse>("User not found", ErrorCodes.NotFound);
        var profile = await _db.PlayerProfiles.SingleOrDefaultAsync(p => p.UserId == userId, ct);
        if (profile is null)
            return Failure<PlayerLoadoutResponse>("Profile not found", ErrorCodes.NotFound);
        await _db.Entry(profile).ReloadAsync(ct);
        if (profile.PreferredLoadoutRevision != request.ExpectedRevision)
            return Failure<PlayerLoadoutResponse>("Loadout changed on another device. Refresh and try again.", ErrorCodes.LoadoutConflict);

        (string Slot, string Category, Guid? ItemId)[] selections =
        [
            (CharacterSlot, CharacterCategory, request.CharacterId),
            (OutfitSlot, ShopItemCategories.CharacterOutfit, request.OutfitId),
            (PetSlot, ShopItemCategories.Pet, request.PetId),
            (PetSkinSlot, ShopItemCategories.PetSkin, request.PetSkinId),
            (PrimaryToolSlot, TeamToolCategory, request.TeamToolId)
        ];
        if (_teamToolSlotCount < 1 && request.TeamToolId != null)
            return Failure<PlayerLoadoutResponse>("Loadout slot is not configured", ErrorCodes.LoadoutSlotInvalid);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var requestedIds = selections.Where(x => x.ItemId.HasValue).Select(x => x.ItemId!.Value).ToArray();
        var owned = await _db.InventoryItems.Include(x => x.ShopItem)
            .Where(x => x.UserId == userId && requestedIds.Contains(x.ShopItemId)
                && (x.ExpiresAtUtc == null || x.ExpiresAtUtc > now))
            .ToDictionaryAsync(x => x.ShopItemId, ct);
        foreach (var selection in selections)
        {
            if (selection.ItemId is not Guid id) continue;
            if (!owned.TryGetValue(id, out var item))
                return Failure<PlayerLoadoutResponse>("Item is not owned", ErrorCodes.LoadoutItemNotOwned);
            if (item.ShopItem.Category != selection.Category)
                return Failure<PlayerLoadoutResponse>("Item category does not match the slot", ErrorCodes.LoadoutCategoryMismatch);
        }

        if ((request.OutfitId is Guid outfit && ShopCatalogSeeder.ParentItemId(outfit) != request.CharacterId) ||
            (request.PetSkinId is Guid skin && (request.PetId is null || ShopCatalogSeeder.ParentItemId(skin) != request.PetId)))
            return Failure<PlayerLoadoutResponse>("Variant does not match the selected character or pet", ErrorCodes.LoadoutCategoryMismatch);

        var current = await _db.PlayerLoadoutItems.Include(x => x.InventoryItem)
            .Where(x => x.UserId == userId).ToListAsync(ct);
        if (request.TeamToolId is Guid tool && current.Any(x => x.SlotId != PrimaryToolSlot
                && x.InventoryItem.ShopItemId == tool))
            return Failure<PlayerLoadoutResponse>("The same TeamTool cannot occupy two slots", ErrorCodes.LoadoutDuplicateTeamTool);

        foreach (var selection in selections)
        {
            var equipped = current.SingleOrDefault(x => x.SlotId == selection.Slot);
            if (selection.ItemId is not Guid itemId)
            {
                if (equipped != null) _db.PlayerLoadoutItems.Remove(equipped);
                continue;
            }
            var inventory = owned[itemId];
            if (equipped?.InventoryItemId == inventory.InventoryItemId) continue;
            if (equipped == null)
            {
                equipped = new PlayerLoadoutItem { UserId = userId, SlotId = selection.Slot };
                _db.PlayerLoadoutItems.Add(equipped);
            }
            equipped.InventoryItemId = inventory.InventoryItemId;
            equipped.EquippedAtUtc = now;
            equipped.UpdatedAtUtc = now;
        }
        profile.PreferredLoadoutRevision++;
        await _db.SaveChangesAsync(ct);
        var response = await GetCurrentAsync(userId, ct);
        await transaction.CommitAsync(ct);
        return response;
    }

    public async Task<ServiceResult<LoadoutItemResponse>> EquipAsync(
        Guid userId,
        EquipLoadoutRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.ExtensionData is { Count: > 0 } || request.ItemId == Guid.Empty)
            return Failure<LoadoutItemResponse>(
                "Equip request contains invalid or unsupported fields",
                ErrorCodes.ValidationError);

        var slot = ResolveSlot(request.SlotId);
        if (slot is null)
            return Failure<LoadoutItemResponse>(
                "Loadout slot is not configured",
                ErrorCodes.LoadoutSlotInvalid);

        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            if (!await LockUserAsync(userId, cancellationToken))
                return Failure<LoadoutItemResponse>("User not found", ErrorCodes.NotFound);

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var inventory = await _db.InventoryItems
                .Include(item => item.ShopItem)
                .SingleOrDefaultAsync(
                    item => item.UserId == userId && item.ShopItemId == request.ItemId
                        && (item.ExpiresAtUtc == null || item.ExpiresAtUtc > now),
                    cancellationToken);
            if (inventory is null)
                return Failure<LoadoutItemResponse>(
                    "Item is not owned by the authenticated player",
                    ErrorCodes.LoadoutItemNotOwned);

            if (!string.Equals(
                    inventory.ShopItem.Category,
                    slot.Category,
                    StringComparison.Ordinal))
                return Failure<LoadoutItemResponse>(
                    $"Item category {inventory.ShopItem.Category} cannot be equipped in {slot.Id}",
                    ErrorCodes.LoadoutCategoryMismatch);

            if (slot.IsTeamTool && await _db.PlayerLoadoutItems.AnyAsync(
                    item => item.UserId == userId &&
                            item.InventoryItemId == inventory.InventoryItemId &&
                            item.SlotId != slot.Id,
                    cancellationToken))
                return Failure<LoadoutItemResponse>(
                    "The same TeamTool cannot be equipped in more than one slot",
                    ErrorCodes.LoadoutDuplicateTeamTool);

            var equipped = await _db.PlayerLoadoutItems
                .Include(item => item.InventoryItem)
                .ThenInclude(item => item.ShopItem)
                .SingleOrDefaultAsync(
                    item => item.UserId == userId && item.SlotId == slot.Id,
                    cancellationToken);
            if (equipped?.InventoryItemId == inventory.InventoryItemId)
            {
                await transaction.CommitAsync(cancellationToken);
                return ServiceResult<LoadoutItemResponse>.Success(
                    ToResponse(equipped), "Item is already equipped");
            }

            if (equipped is null)
            {
                equipped = new PlayerLoadoutItem
                {
                    UserId = userId,
                    SlotId = slot.Id,
                    InventoryItemId = inventory.InventoryItemId,
                    InventoryItem = inventory,
                    EquippedAtUtc = now,
                    UpdatedAtUtc = now
                };
                _db.PlayerLoadoutItems.Add(equipped);
            }
            else
            {
                equipped.InventoryItemId = inventory.InventoryItemId;
                equipped.InventoryItem = inventory;
                equipped.EquippedAtUtc = now;
                equipped.UpdatedAtUtc = now;
            }

            if (slot.Id == CharacterSlot)
                await _db.PlayerLoadoutItems.Where(x => x.UserId == userId && x.SlotId == OutfitSlot)
                    .ExecuteDeleteAsync(cancellationToken);
            await BumpRevisionAsync(userId, cancellationToken);
            await _db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return ServiceResult<LoadoutItemResponse>.Success(
                ToResponse(equipped), "Item equipped");
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync(cancellationToken);
            _db.ChangeTracker.Clear();

            var current = await QueryLoadout(userId)
                .SingleOrDefaultAsync(item => item.SlotId == slot.Id, cancellationToken);
            if (current?.ItemId == request.ItemId)
                return ServiceResult<LoadoutItemResponse>.Success(
                    current, "Item is already equipped");

            return Failure<LoadoutItemResponse>(
                "Loadout changed concurrently; read the current loadout and retry",
                ErrorCodes.LoadoutConflict);
        }
    }

    public async Task<ServiceResult<UnequipLoadoutResponse>> UnequipAsync(
        Guid userId,
        UnequipLoadoutRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.ExtensionData is { Count: > 0 })
            return Failure<UnequipLoadoutResponse>(
                "Unequip request contains unsupported fields",
                ErrorCodes.ValidationError);

        var slot = ResolveSlot(request.SlotId);
        if (slot is null)
            return Failure<UnequipLoadoutResponse>(
                "Loadout slot is not configured",
                ErrorCodes.LoadoutSlotInvalid);
        if (!slot.IsTeamTool)
            return Failure<UnequipLoadoutResponse>(
                "The Character slot cannot be unequipped",
                ErrorCodes.LoadoutCharacterRequired);

        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        if (!await LockUserAsync(userId, cancellationToken))
            return Failure<UnequipLoadoutResponse>("User not found", ErrorCodes.NotFound);

        var equipped = await _db.PlayerLoadoutItems.SingleOrDefaultAsync(
            item => item.UserId == userId && item.SlotId == slot.Id,
            cancellationToken);
        var wasEquipped = equipped is not null;
        if (equipped is not null)
        {
            _db.PlayerLoadoutItems.Remove(equipped);
            await BumpRevisionAsync(userId, cancellationToken);
            await _db.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return ServiceResult<UnequipLoadoutResponse>.Success(new UnequipLoadoutResponse
        {
            SlotId = slot.Id,
            WasEquipped = wasEquipped
        }, wasEquipped ? "Item unequipped" : "Slot is already empty");
    }

    private Task<int> BumpRevisionAsync(Guid userId, CancellationToken ct) => _db.PlayerProfiles.Where(x => x.UserId == userId)
        .ExecuteUpdateAsync(update => update.SetProperty(x => x.PreferredLoadoutRevision, x => x.PreferredLoadoutRevision + 1), ct);

    private IQueryable<LoadoutItemResponse> QueryLoadout(Guid userId)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        return _db.PlayerLoadoutItems.AsNoTracking()
            .Where(item => item.UserId == userId && (item.InventoryItem.ExpiresAtUtc == null || item.InventoryItem.ExpiresAtUtc > now))
            .Select(item => new LoadoutItemResponse
            {
                SlotId = item.SlotId,
                ItemId = item.InventoryItem.ShopItemId,
                Name = item.InventoryItem.ShopItem.ItemName,
                Category = item.InventoryItem.ShopItem.Category,
                AssetReference = item.InventoryItem.ShopItem.AssetReference,
                EquippedAtUtc = item.EquippedAtUtc
            });
    }

    private async Task<bool> LockUserAsync(Guid userId, CancellationToken cancellationToken)
    {
        if (_db.Database.ProviderName == "Npgsql.EntityFrameworkCore.PostgreSQL")
            return await _db.Users.FromSqlInterpolated(
                    $"SELECT * FROM \"Users\" WHERE \"Id\" = {userId} FOR UPDATE")
                .SingleOrDefaultAsync(cancellationToken) is not null;

        return await _db.Users.AnyAsync(user => user.Id == userId, cancellationToken);
    }

    private SlotDefinition? ResolveSlot(string? requestedSlot)
    {
        var slot = requestedSlot?.Trim().ToUpperInvariant();
        if (slot == CharacterSlot)
            return new SlotDefinition(CharacterSlot, CharacterCategory, false);
        if (slot is null || !slot.StartsWith(TeamToolPrefix, StringComparison.Ordinal))
            return null;

        var suffix = slot[TeamToolPrefix.Length..];
        if (!int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ||
            index < 1 || index > _teamToolSlotCount ||
            slot != $"{TeamToolPrefix}{index}")
            return null;

        return new SlotDefinition(slot, TeamToolCategory, true);
    }

    private static int ParseTeamToolIndex(string slotId) =>
        int.Parse(slotId[TeamToolPrefix.Length..], CultureInfo.InvariantCulture);

    private static LoadoutItemResponse ToResponse(PlayerLoadoutItem item) => new()
    {
        SlotId = item.SlotId,
        ItemId = item.InventoryItem.ShopItemId,
        Name = item.InventoryItem.ShopItem.ItemName,
        Category = item.InventoryItem.ShopItem.Category,
        AssetReference = item.InventoryItem.ShopItem.AssetReference,
        EquippedAtUtc = item.EquippedAtUtc
    };

    private static ServiceResult<T> Failure<T>(string message, string code) =>
        ServiceResult<T>.Failure(message, code);

    private sealed record SlotDefinition(string Id, string Category, bool IsTeamTool);
}
