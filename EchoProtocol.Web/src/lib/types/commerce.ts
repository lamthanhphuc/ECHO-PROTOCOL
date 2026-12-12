export interface CatalogItem {
  itemId: string;
  name: string;
  description: string;
  category: string;
  price: number;
  requiredLevel: number;
  parentItemId?: string | null;
  saleBatch?: SaleBatch | null;
  promotion?: { id: string; originalPrice: number; price: number; startsAtUtc: string; endsAtUtc: string } | null;
  dailyRental?: { quantity: number; soldCount: number; remaining: number; resetsAtUtc: string } | null;
}

export interface SaleBatch {
  id: string;
  startsAtUtc: string;
  endsAtUtc: string;
  quantity: number;
  soldCount: number;
  remaining: number;
  state: "UPCOMING" | "OPEN" | "SOLD_OUT" | "ENDED";
}

export const saleStates = {
  UPCOMING: "Sắp mở bán", OPEN: "Đang bán", SOLD_OUT: "Hết suất", ENDED: "Đã kết thúc",
};

export interface InventoryItem {
  inventoryItemId?: string;
  itemId: string;
  itemName: string;
  category: string;
  parentItemId?: string | null;
  acquiredAtUtc: string;
  expiresAtUtc?: string | null;
  isUsable?: boolean;
  source?: string;
  walletTransactionId?: string | null;
  paymentOrderId?: string | null;
  pricePaid?: number | null;
  paymentAmount?: number | null;
  paymentCurrency?: string | null;
}

export interface CommercePage<T> {
  refreshAtUtc?: string | null;
  items: T[];
  page: number;
  totalPages: number;
}

export interface WalletEntry {
  id: string;
  type: string;
  amount: number;
  balanceAfter: number;
  itemName?: string | null;
  createdAtUtc: string;
}

export interface EventGift {
  id: string;
  titleVi: string;
  titleEn: string;
  credits: number;
  quantity: number;
  claimedCount: number;
  remaining: number;
  startsAtUtc: string;
  endsAtUtc: string;
  state: "UPCOMING" | "OPEN" | "SOLD_OUT" | "ENDED";
  version: number;
}

export interface AdminEventGiftReport {
  gifts: EventGift[];
  accountsInPeriod: number;
  campaigns: Record<string, { accountsInPeriod: number; creditsInPeriod: number; creditsIssued: number }>;
}

export interface WalletDetail {
  adminGrant?: { reason: string; adminUserId: string | null; adminUsername: string | null } | null;
  entry: WalletEntry & { userId: string; balanceBefore: number; referenceId: string; eventGiftTitle?: string | null; purchase: {
    purchaseId: string; itemName: string; priceAtPurchase: number; status: string; shopItemId: string; shopSaleBatchId?: string | null; expiresAtUtc?: string | null;
    originalPriceAtPurchase?: number | null; shopPromotionId?: string | null;
  } | null };
  payment?: { paymentOrderId: string; productReference: string; provider: string; amount: number;
    currency: string; status: string; paidAtUtc: string | null; fulfilledAtUtc: string | null } | null;
  match?: { matchId: string; mapId: string | null; difficulty: string | null; outcome: string; endedAtUtc: string; experience: number | null } | null;
}

export const walletTypes: Record<string, string> = {
  PURCHASE: "Mua vật phẩm", MATCH_REWARD: "Thưởng trận", PAYMENT_FULFILLMENT: "Nạp Credits", ADMIN_GRANT: "Quản trị cấp Credits", EVENT_GIFT: "Quà sự kiện",
};

export const inventorySources: Record<string, string> = {
  PURCHASE: "Đã mua bằng Credits", PAYMENT: "Đã mua qua thanh toán", ADMIN_GRANT: "Quản trị cấp", DEFAULT: "Mặc định",
};

export interface AdminInventory {
  holdings: (InventoryItem & { source: string })[];
  catalog: Pick<InventoryItem, "itemId" | "itemName" | "category">[];
  history: { id: string; targetId: string; action: string; reason: string; createdAtUtc: string }[];
}

export interface PreferredLoadout {
  revision: number;
  character: EquippedItem | null;
  outfit: EquippedItem | null;
  pet: EquippedItem | null;
  petSkin: EquippedItem | null;
  teamTools: EquippedItem[];
}

interface EquippedItem { itemId: string; slotId: string; }

export const catalogCategories: Record<string, string> = {
  CHARACTER: "Nhân vật", CHARACTER_OUTFIT: "Trang phục", PET: "Thú cưng",
  PET_SKIN: "Ngoại hình thú cưng", TEAM_TOOL: "Dụng cụ đội",
};
