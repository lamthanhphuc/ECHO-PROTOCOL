export { formatVietnamDateTime as formatDate, formatVietnamDateTime as formatAdminDate } from "./vietnam-time";

export function formatNumber(value: number | null | undefined): string {
  return value == null ? "—" : new Intl.NumberFormat("vi-VN").format(value);
}

export function formatMoney(value: number, currency: string): string {
  return new Intl.NumberFormat("vi-VN", { style: "currency", currency }).format(value);
}

export function paymentProductCredits(reference: string, walletCreditAmount?: number | null): number | null {
  if (walletCreditAmount != null) return walletCreditAmount;
  const credits = /^WALLET_COIN_(\d+)$/.exec(reference);
  return credits ? Number(credits[1]) : null;
}

export function paymentProductLabel(reference: string, walletCreditAmount?: number | null): string {
  const credits = paymentProductCredits(reference, walletCreditAmount);
  return credits == null ? "Sản phẩm khác" : "Gói " + formatNumber(credits) + " Credits";
}

export function queryString(params: Record<string, string | number | undefined>): string {
  const search = new URLSearchParams();
  for (const [key, value] of Object.entries(params)) {
    if (value !== undefined && String(value).trim()) search.set(key, String(value));
  }
  const value = search.toString();
  return value ? `?${value}` : "";
}

export function param(value: string | string[] | undefined): string {
  return Array.isArray(value) ? value[0] ?? "" : value ?? "";
}

export function listReturnHref(path: string, from: string | string[] | undefined): string {
  const value = param(from);
  return value.startsWith(path + "?") && !/[\r\n]/.test(value) ? value : path;
}
