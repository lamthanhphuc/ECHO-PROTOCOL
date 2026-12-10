export interface PurchaseHistoryItem {
  purchaseId: string;
  itemId: string;
  itemName: string;
  category: string;
  pricePaid: number;
  status: string;
  purchasedAtUtc: string;
  expiresAtUtc?: string | null;
}

export interface PurchaseHistoryPage {
  items: PurchaseHistoryItem[];
  page: number;
  pageSize: number;
  totalItems: number;
  totalPages: number;
}
