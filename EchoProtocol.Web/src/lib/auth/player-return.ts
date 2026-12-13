const receiptPath = /^\/wallet\/ledger\/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const walletHistoryPath = /^\/wallet\/(?:history(?:\/purchases|\/[0-9a-f-]{36})?|ledger)(?:\?[^#\r\n]*)?$/i;
const destinations = ["/wallet/payment/return", "/wallet/payment/cancel", "/shop", "/inventory", "/profile"];

export function playerReturnPath(path: string | null | undefined): string | undefined {
  if (!path) return;
  if (receiptPath.test(path) || walletHistoryPath.test(path) || destinations.includes(path) || /^\/wallet(?:\?product=[A-Za-z0-9_-]+)?$/.test(path)) return path;
}

export function withPlayerReturn(path: string, next: string | null | undefined): string {
  const destination = playerReturnPath(next);
  return destination ? path + (path.includes("?") ? "&" : "?") + "next=" + encodeURIComponent(destination) : path;
}
