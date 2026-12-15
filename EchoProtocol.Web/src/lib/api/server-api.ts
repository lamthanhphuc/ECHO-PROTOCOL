import "server-only";
import type { AdminFinanceReport, AdminGameActivity, AdminGameQuality, AdminMatchAnalytics } from "@/lib/types/admin";
import { headers } from "next/headers";
import { withPlayerReturn } from "@/lib/auth/player-return";
import { redirect } from "next/navigation";
import { getAccessToken } from "@/lib/auth/session";
import { backendRequest } from "./backend-client";
import { BackendApiError } from "@/lib/errors";
import type { PlayerProfile, ProgressionCosmetic } from "@/lib/types/player";
import type { AdaptiveAdminData, AdaptiveMatchAudit } from "@/lib/types/adaptive";
import type { ProfileTuningData, RemoteGameplayField } from "@/lib/types/profile-tuning";
import type { EconomyAuditPage, EconomyData, GameAnnouncement, MatchContent, ShopPromotionsData } from "@/lib/types/operations";
import type { BalanceAnalytics, PlayerAIHistory } from "@/lib/types/balance-analytics";
import type {
  AdminPaymentPackages,
  PaymentCatalog,
  PaymentCheckout,
  PaymentOrder,
  PaymentOrderHistoryPage,
  CreatePaymentOrderRequest,
} from "@/lib/types/payment";
import type { AdminEventGiftReport, AdminInventory, CatalogItem, CommercePage, EventGift, InventoryItem, PreferredLoadout, WalletDetail, WalletEntry } from "@/lib/types/commerce";
import type { PurchaseHistoryPage } from "@/lib/types/purchase";
import type {
  AdminPaymentDetail,
  AdminDashboard,
  AdminMatchesPage,
  AdminProfileJobsPage,
  AdminMatchDetail,
  AdminRoomActivity,
  AdminRoomSession,
  AdminModerationAction,
  ChatWordsData,
  AdminPaymentsPage,
  AdminPurchasesPage,
  AdminUser,
  AdminUsersPage,
  AdminUserProgression,
  AdminWalletTransactionsPage,
  RemoteFixedHistoryPage,
  RemoteFixedStatus,
  RemoteFixedVersionDetail,
  SalvageRules,
  UnityBalanceDefaults,
  RemoteFixedVersionsPage,
} from "@/lib/types/admin";

async function authorized<T>(path: string, init?: { method?: string; body?: unknown }): Promise<T> {
  const token = await getAccessToken();
  if (!token) redirect("/login");
  try {
    return await backendRequest<T>(path, { ...init, token });
  } catch (error) {
    if (error instanceof BackendApiError && error.status === 401) {
      const requestHeaders = await headers();
      const adminReturn = path.startsWith("/api/admin/") && requestHeaders.get("x-echo-admin-return");
      redirect(adminReturn ? "/login?expired=1&next=" + adminReturn
        : withPlayerReturn("/login?expired=1", requestHeaders.get("x-echo-player-return")));
    }
    throw error;
  }
}

async function authorizedJson<T>(path: string, init?: { method?: string; body?: unknown }): Promise<T> {
  const token = await getAccessToken();
  if (!token) throw new BackendApiError("Vui lòng đăng nhập.", 401, "UNAUTHORIZED");
  return backendRequest<T>(path, { ...init, token });
}

const createPlayerApi = (authorized: typeof authorizedJson) => ({
  avatar: () => authorized<{ pixels: string }>("/api/player/me/avatar"),
  updateAvatar: (pixels: string) => authorized<{ pixels: string }>("/api/player/me/avatar", { method: "PUT", body: { pixels } }),
  deleteAvatar: () => authorized<{ pixels: string }>("/api/player/me/avatar", { method: "DELETE" }),
  reconcileCosmetics: () => authorized<ProgressionCosmetic[]>("/api/player/cosmetics/reconcile", { method: "POST", body: {} }),
  equipCosmetic: (request: { category: string; rewardKey: string | null }) =>
    authorized<ProgressionCosmetic[]>("/api/player/cosmetics/equip", { method: "POST", body: request }),
  profile: () => authorized<PlayerProfile>("/api/player/me"),
  paymentCatalog: () => authorized<PaymentCatalog>("/api/payments/catalog"),
  paymentHistory: (page: number, pageSize: number) =>
    authorized<PaymentOrderHistoryPage>(`/api/payments/orders?page=${page}&pageSize=${pageSize}`),
  catalog: (page: number, category: string) => authorized<CommercePage<CatalogItem>>(`/api/shop/items?page=${page}&pageSize=20&category=${encodeURIComponent(category)}`),
  inventory: () => authorized<{ items: InventoryItem[] }>("/api/inventory/me"),
  loadout: () => authorized<PreferredLoadout>("/api/inventory/loadout"),
  walletLedger: (query: string) => authorized<CommercePage<WalletEntry> & { reconciliation?: { opening: number; openingSource: "FIRST_TRANSACTION" | "WALLET_ONLY"; net: number; current: number; difference: number } }>(`/api/player/me/wallet/transactions${query}`),
  walletTransaction: (id: string) => authorized<WalletDetail>(`/api/player/me/wallet/transactions/${encodeURIComponent(id)}`),
  purchaseHistory: (page: number, pageSize: number) =>
    authorized<PurchaseHistoryPage>(`/api/shop/purchases?page=${page}&pageSize=${pageSize}`),
  paymentOrder: (paymentOrderId: string) =>
    authorized<PaymentOrder>(`/api/payments/orders/${encodeURIComponent(paymentOrderId)}`),
  createPayment: (request: CreatePaymentOrderRequest) =>
    authorized<PaymentOrder>("/api/payments/orders", { method: "POST", body: request }),
  checkout: (paymentOrderId: string) =>
    authorized<PaymentCheckout>(`/api/payments/orders/${paymentOrderId}/checkout`, { method: "POST" }),
});

export const playerApi = createPlayerApi(authorized);
export const playerRouteApi = createPlayerApi(authorizedJson);

export const adminApi = {
  shopPromotions: () => authorized<ShopPromotionsData>("/api/admin/shop-promotions"),
  announcements: () => authorized<GameAnnouncement[]>("/api/admin/announcements"),
  eventGifts: () => authorized<EventGift[]>("/api/admin/event-gifts"),
  eventGiftReport: (days: number) => authorized<AdminEventGiftReport>("/api/admin/event-gifts/report?days=" + days),
  dashboard: (query = "") => authorized<AdminDashboard>(`/api/admin/dashboard${query}`),
  gameActivity: (days: number) => authorized<AdminGameActivity>(`/api/admin/game-activity?days=${days}`),
  gameQuality: (query: string) => authorized<AdminGameQuality>(`/api/admin/game-activity/quality${query}`),
  gameMatchAnalytics: (query: string) => authorized<AdminMatchAnalytics>(`/api/admin/game-activity/matches${query}`),
  chatWords: () => authorized<ChatWordsData>("/api/admin/chat-words"),
  balanceAnalytics: (query: string) => authorized<BalanceAnalytics>(`/api/admin/balance-analytics${query}`),
  playerAIHistory: (id: string, page: number) => authorized<PlayerAIHistory>(`/api/admin/users/${encodeURIComponent(id)}/ai-history?page=${page}`),
  matchContent: () => authorized<MatchContent>("/api/admin/match-content"),
  finance: (query: string) => authorized<AdminFinanceReport>(`/api/admin/finance${query}`),
  economy: (query = "") => authorized<EconomyData>("/api/admin/economy" + query),
  economyHistory: (query: string) => authorized<EconomyAuditPage>("/api/admin/economy/history" + query),
  profileTuning: () => authorized<ProfileTuningData>("/api/admin/ai-profile"),
  remoteGameplayFields: () => authorized<RemoteGameplayField[]>("/api/admin/remote-fixed/gameplay-fields"),
  adaptive: (compatibility?: string) => authorized<AdaptiveAdminData>(
    `/api/admin/adaptive${compatibility ? `?compatibility=${encodeURIComponent(compatibility)}` : ""}`),
  matchAdaptive: (id: string) => authorized<AdaptiveMatchAudit>(`/api/admin/matches/${encodeURIComponent(id)}/adaptive`),
  matches: (query: string) => authorized<AdminMatchesPage>(`/api/admin/matches/logs${query}`),
  profileJobs: (query: string) => authorized<AdminProfileJobsPage>(`/api/admin/profile-jobs${query}`),
  match: (id: string) => authorized<AdminMatchDetail>(`/api/admin/matches/${encodeURIComponent(id)}`),
  rooms: (query = "") => authorized<AdminRoomSession[]>("/api/admin/rooms" + query),
  roomActivity: (days: number) => authorized<AdminRoomActivity>(`/api/admin/rooms/activity?days=${days}`),
  room: (id: string) => authorized<AdminRoomSession>(`/api/admin/rooms/${encodeURIComponent(id)}`),
  moderationHistory: (id: string) => authorized<AdminModerationAction[]>(`/api/admin/moderation/${encodeURIComponent(id)}`),
  moderationAdminNames: async (history: AdminModerationAction[]) => Object.fromEntries(await Promise.all(
    [...new Set(history.map((entry) => entry.adminUserId))].map(async (id) => {
      try { return [id, (await authorized<AdminUser>(`/api/admin/users/${encodeURIComponent(id)}`)).username]; }
      catch (error) { if (error instanceof BackendApiError && error.status === 404) return [id, "Quản trị viên"]; throw error; }
    }),
  )),
  users: (query: string) => authorized<AdminUsersPage>(`/api/admin/users${query}`),
  user: (id: string) => authorized<AdminUser>(`/api/admin/users/${encodeURIComponent(id)}`),
  userProgression: (id: string) => authorized<AdminUserProgression>(`/api/admin/users/${encodeURIComponent(id)}/experience`),
  playerInventory: (userId: string) => authorized<AdminInventory>(`/api/admin/users/${encodeURIComponent(userId)}/inventory`),
  paymentReferences: () => authorized<string[]>("/api/admin/payment-packages/references"),
  paymentPackages: (page: number) => authorized<AdminPaymentPackages>("/api/admin/payment-packages?page=" + page),
  payments: (query: string) => authorized<AdminPaymentsPage>(`/api/admin/payments${query}`),
  payment: (id: string) =>
    authorized<AdminPaymentDetail>(`/api/admin/payments/${encodeURIComponent(id)}`),
  walletTransaction: (id: string) => authorized<WalletDetail>(`/api/admin/wallet-transactions/${encodeURIComponent(id)}`),
  walletTransactions: (query: string) =>
    authorized<AdminWalletTransactionsPage>(`/api/admin/wallet-transactions${query}`),
  purchases: (query: string) => authorized<AdminPurchasesPage>(`/api/admin/purchases${query}`),
  remoteFixedStatus: () => authorized<RemoteFixedStatus>("/api/admin/remote-fixed/status"),
  salvageDefaultRules: () => authorized<SalvageRules>("/api/admin/salvage/default-rules"),
  unityBalanceDefaults: () => authorized<UnityBalanceDefaults>("/api/admin/remote-fixed/game-defaults"),
  remoteFixedVersions: (query: string) =>
    authorized<RemoteFixedVersionsPage>(`/api/admin/remote-fixed/versions${query}`),
  remoteFixedVersion: (version: string) =>
    authorized<RemoteFixedVersionDetail>(`/api/admin/remote-fixed/versions/${encodeURIComponent(version)}`),
  remoteFixedHistory: (query: string) =>
    authorized<RemoteFixedHistoryPage>(`/api/admin/remote-fixed/history${query}`),
};
