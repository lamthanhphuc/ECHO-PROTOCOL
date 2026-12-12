using System;
using System.Collections.Generic;
using EchoProtocol.Api;
using EchoProtocol.Auth;
using EchoProtocol.Settings;
using UnityEngine;

namespace EchoProtocol.UI.MainMenu
{
    [Serializable]
    internal sealed class ShopPromotionOffer
    {
        public string id;
        public int originalPrice;

        public string endsAtUtc;

        public static string FormatPrice(int price, ShopPromotionOffer promotion, ShopSaleAvailability sale = null)
        {
            bool discounted = promotion != null && promotion.originalPrice > price;
            string priceLabel = discounted
                ? $"<color=#B5AA92><size=21>{promotion.originalPrice:N0} →</size></color> {price:N0} CR"
                : $"{price:N0} CR";
            string promotionLabel = discounted
                ? ShopOfferClock.Countdown(promotion.endsAtUtc, "Giờ vàng còn", "Happy hour ends in")
                : null;
            string saleLabel = sale?.TermsLabel;
            string terms = promotionLabel == null ? saleLabel
                : saleLabel == null ? promotionLabel : $"{promotionLabel} · {saleLabel}";
            return priceLabel + DetailLine(terms);
        }

        internal static string DetailLine(string terms) =>
            string.IsNullOrEmpty(terms) ? string.Empty : $"\n<size=20><color=#D2C8B5>{terms}</color></size>";
    }

    [Serializable]
    internal sealed class ShopSaleAvailability
    {
        public string id;
        public string state;
        public int quantity;
        public int remaining;

        public string startsAtUtc;
        public string endsAtUtc;

        public bool CanBuy => state == "OPEN" && remaining > 0 && !ShopOfferClock.HasElapsed(endsAtUtc);

        public string TermsLabel
        {
            get
            {
                if (state == "UPCOMING") return ShopOfferClock.Countdown(startsAtUtc, "Mở sau", "Opens in") ?? AvailabilityLabel;
                if (state != "OPEN" && state != "SOLD_OUT") return null;
                var ends = ShopOfferClock.Countdown(endsAtUtc, "Đợt bán còn", "Batch ends in");
                return ends == null ? QuantityLabel : QuantityLabel + " · " + ends;
            }
        }

        public string QuantityLabel => EchoProtocol.Settings.GameLanguage.Choose(
            $"Còn {remaining}/{quantity} suất", $"{remaining}/{quantity} left");

        public string AvailabilityLabel => (ShopOfferClock.HasElapsed(endsAtUtc) ? "ENDED" : state) switch
        {
            "UPCOMING" => EchoProtocol.Settings.GameLanguage.Choose("Sắp mở bán", "Upcoming"),
            "SOLD_OUT" => EchoProtocol.Settings.GameLanguage.Choose("Hết suất", "Sold out"),
            "ENDED" => EchoProtocol.Settings.GameLanguage.Choose("Đã kết thúc", "Sale ended"),
            _ => EchoProtocol.Settings.GameLanguage.Choose("Chưa mở bán", "Sale unavailable")
        };

        public static string PurchaseError(string code) => code switch
        {
            "SHOP_PRICE_CHANGED" => EchoProtocol.Settings.GameLanguage.Choose("Giá đã đổi. Kiểm tra giá mới trước khi mua.", "The price changed. Review the new price before buying."),
            "SHOP_SOLD_OUT" => EchoProtocol.Settings.GameLanguage.Choose("Đợt bán đã hết suất.", "This sale is sold out."),
            "SHOP_SALE_NOT_OPEN" => EchoProtocol.Settings.GameLanguage.Choose("Đợt bán hiện đã đóng.", "This sale is closed."),
            "SHOP_SALE_CHANGED" => EchoProtocol.Settings.GameLanguage.Choose("Đợt bán đã thay đổi. Kiểm tra lại trước khi mua.", "The sale has changed. Review it before buying."),
            _ => null
        };
    }

    internal sealed class ShopOfferClock
    {
        private DateTimeOffset? _refreshAt;
        private float _nextDisplayTick;

        internal bool TakeDisplayTick()
        {
            if (Time.unscaledTime < _nextDisplayTick) return false;
            _nextDisplayTick = Time.unscaledTime + 1f;
            return true;
        }

        internal static bool HasElapsed(string utc) =>
            DateTimeOffset.TryParse(utc, out var time) && time <= DateTimeOffset.UtcNow;

        internal static string Countdown(string utc, string vi, string en)
        {
            if (!DateTimeOffset.TryParse(utc, out var time)) return null;
            var remaining = time - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero) return GameLanguage.Choose("Đang cập nhật", "Refreshing");
            string duration = remaining.TotalDays >= 1
                ? GameLanguage.Choose($"{remaining.Days} ngày {remaining.Hours}g", $"{remaining.Days}d {remaining.Hours}h")
                : remaining.TotalHours >= 1
                ? GameLanguage.Choose($"{(int)remaining.TotalHours}g {remaining.Minutes:00}p", $"{(int)remaining.TotalHours}h {remaining.Minutes:00}m")
                : $"{remaining.Minutes:00}:{remaining.Seconds:00}";
            return GameLanguage.Choose(vi, en) + " " + duration;
        }

        internal void Set(string utc, bool watchForEarlyClose = false)
        {
            if (!DateTimeOffset.TryParse(utc, out var time))
            {
                _refreshAt = null;
                return;
            }
            var nextCheck = DateTimeOffset.UtcNow.AddSeconds(15);
            _refreshAt = watchForEarlyClose && time > nextCheck ? nextCheck : time;
        }

        internal bool TakeRefresh()
        {
            if (!_refreshAt.HasValue || _refreshAt.Value > DateTimeOffset.UtcNow) return false;
            _refreshAt = null;
            return true;
        }

        [Serializable] private sealed class Reply { public bool success; public Page data; }
        [Serializable] private sealed class Page { public Offer[] items; }
        [Serializable] private sealed class Offer
        {
            public string itemId;
            public int price;
            public ShopSaleAvailability saleBatch;
            public ShopPromotionOffer promotion;
            public Rental dailyRental;
        }
        [Serializable] private sealed class Rental { public int remaining; public string resetsAtUtc; }

        internal static async System.Threading.Tasks.Task<bool> MatchesAsync(string itemId, int price, ShopSaleAvailability sale,
            ShopPromotionOffer promotion, int? rentalRemaining = null, string rentalReset = null)
        {
            var api = AuthRuntime.EnsureExists()?.Client;
            if (api == null || !Guid.TryParse(itemId, out var id)) return false;
            var completion = new System.Threading.Tasks.TaskCompletionSource<bool>();
            api.GetJson<Reply>($"{ApiEndpoints.ShopItems}?itemId={id:D}", true, result =>
            {
                var items = result.IsSuccess && result.Data?.success == true ? result.Data.data?.items : null;
                var offer = items == null ? null : Array.Find(items, entry => entry != null &&
                    string.Equals(entry.itemId, itemId, StringComparison.OrdinalIgnoreCase));
                completion.TrySetResult(offer != null && offer.price == price && offer.saleBatch?.id == sale?.id
                    && (offer.saleBatch == null || offer.saleBatch.CanBuy && offer.saleBatch.remaining == sale?.remaining)
                    && offer.promotion?.id == promotion?.id
                    && offer.dailyRental?.remaining == rentalRemaining
                    && (offer.dailyRental == null || offer.dailyRental.remaining > 0 && offer.dailyRental.resetsAtUtc == rentalReset));
            });
            return await System.Threading.Tasks.Task.WhenAny(completion.Task, System.Threading.Tasks.Task.Delay(5000)) == completion.Task
                && await completion.Task;
        }
    }

    public static class TeamToolOwnershipSession
    {
        [Serializable]
        private sealed class InventoryResponse
        {
            public bool success;
            public InventoryData data;
        }

        [Serializable]
        private sealed class InventoryData
        {
            public OwnedItem[] items;
        }

        [Serializable]
        private sealed class OwnedItem
        {
            public string itemId;
            public string expiresAtUtc;
        }

        private static readonly Dictionary<string, DateTimeOffset?> OwnedItems = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, DateTimeOffset?> PurchasesDuringRefresh = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, (int Price, string Key)> PendingPurchases = new(StringComparer.OrdinalIgnoreCase);

        public static event Action Changed;

        private static bool _isLoaded;
        private static bool _isLoading;
        public static bool IsLoaded
        {
            get { EnsureCurrentUser(); return _isLoaded; }
            private set => _isLoaded = value;
        }
        public static bool IsLoading
        {
            get { EnsureCurrentUser(); return _isLoading; }
            private set => _isLoading = value;
        }
        private static string _sessionUserId = string.Empty;
        private static int _revision;

        private static void EnsureCurrentUser()
        {
            var currentUserId = AuthSession.CurrentUserId;
            if (!string.Equals(_sessionUserId, currentUserId, StringComparison.OrdinalIgnoreCase))
            {
                Clear();
                _sessionUserId = currentUserId;
            }
        }

        public static void Clear()
        {
            _revision++;
            _sessionUserId = AuthSession.CurrentUserId;
            OwnedItems.Clear();
            PurchasesDuringRefresh.Clear();
            PendingPurchases.Clear();
            IsLoaded = false;
            IsLoading = false;
            Changed?.Invoke();
        }

        public static bool OwnsItem(
            string itemId)
        {
            EnsureCurrentUser();
            return !string.IsNullOrWhiteSpace(itemId)
                && OwnedItems.TryGetValue(itemId, out var expiresAt)
                && (!expiresAt.HasValue || expiresAt.Value > DateTimeOffset.UtcNow);
        }

        internal static DateTimeOffset? GetExpiry(string itemId)
        {
            EnsureCurrentUser();
            return !string.IsNullOrEmpty(itemId) ? OwnedItems.GetValueOrDefault(itemId) : null;
        }

        internal static string FormatRemaining(TimeSpan remaining)
        {
            if (remaining <= TimeSpan.Zero)
                return EchoProtocol.Settings.GameLanguage.Choose("Đã đến hạn", "Rental time elapsed");

            int minutes = (int)Math.Ceiling(remaining.TotalMinutes);
            if (minutes >= 60)
                return EchoProtocol.Settings.GameLanguage.Choose(
                    $"Còn {minutes / 60} giờ {minutes % 60:00} phút", $"{minutes / 60} h {minutes % 60:00} min left");
            return EchoProtocol.Settings.GameLanguage.Choose($"Còn {minutes} phút", $"{minutes} min left");
        }

        internal static DateTimeOffset? ParseExpiry(string value) => string.IsNullOrEmpty(value) ? null
            : DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var expiry) ? expiry : DateTimeOffset.MinValue;

        public static bool OwnsTool(
            int toolId)
        {
            return TeamToolShopAssets.TryGetByToolId(
                    toolId,
                    out var item)
                && OwnsItem(item.ItemId);
        }

        public static string GetPurchaseKey(string itemId, int price)
        {
            EnsureCurrentUser();
            if (!PendingPurchases.TryGetValue(itemId, out var attempt) || attempt.Price != price)
            {
                attempt = (price, Guid.NewGuid().ToString("N"));
                PendingPurchases[itemId] = attempt;
            }
            return attempt.Key;
        }

        public static void CompletePurchase(string itemId)
        {
            EnsureCurrentUser();
            PendingPurchases.Remove(itemId);
        }

        public static void MarkOwned(
            string itemId, DateTimeOffset? expiry = null)
        {
            EnsureCurrentUser();
            if (string.IsNullOrEmpty(_sessionUserId) || string.IsNullOrWhiteSpace(itemId))
                return;

            if (IsLoading) PurchasesDuringRefresh[itemId] = expiry;
            if (!OwnedItems.TryGetValue(itemId, out var previous) || previous != expiry)
            {
                OwnedItems[itemId] = expiry;
                // This is an optimistic purchase delta, not a
                // complete /api/inventory/me snapshot. Preserve
                // IsLoaded so an unloaded session still performs
                // an authoritative inventory refresh later.
                Changed?.Invoke();
            }
        }

        public static void Refresh(
            Action<bool> completed = null)
        {
            EnsureCurrentUser();
            if (string.IsNullOrEmpty(_sessionUserId))
            {
                completed?.Invoke(false);
                return;
            }
            if (IsLoading)
            {
                completed?.Invoke(false);
                return;
            }

            var runtime =
                AuthRuntime.EnsureExists();

            if (runtime == null
                || runtime.Client == null)
            {
                completed?.Invoke(false);
                return;
            }

            PurchasesDuringRefresh.Clear();
            IsLoading = true;
            int requestRevision = _revision;
            string requestUserId = _sessionUserId;

            runtime.Client.GetJson<InventoryResponse>(
                ApiEndpoints.InventoryMe,
                true,
                result =>
                {
                    if (requestRevision != _revision
                        || !string.Equals(requestUserId, AuthSession.CurrentUserId,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        completed?.Invoke(false);
                        return;
                    }
                    IsLoading = false;

                    if (!result.IsSuccess
                        || result.Data == null
                        || !result.Data.success
                        || result.Data.data == null)
                    {
                        completed?.Invoke(false);
                        return;
                    }

                    OwnedItems.Clear();

                    var items =
                        result.Data.data.items;

                    if (items != null)
                    {
                        for (int i = 0; i < items.Length; i++)
                        {
                            var owned =
                                items[i];

                            if (owned == null
                                || string.IsNullOrWhiteSpace(
                                    owned.itemId))
                            {
                                continue;
                            }

                            OwnedItems[owned.itemId] = ParseExpiry(owned.expiresAtUtc);
                        }
                    }

                    foreach (var purchased in PurchasesDuringRefresh)
                        OwnedItems[purchased.Key] = purchased.Value;
                    PurchasesDuringRefresh.Clear();
                    IsLoaded = true;

                    Changed?.Invoke();
                    completed?.Invoke(true);
                });
        }
    }
}
