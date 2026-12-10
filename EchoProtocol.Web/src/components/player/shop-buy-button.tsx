"use client";

import { useEffect, useRef, useState, useTransition } from "react";
import { useRouter } from "next/navigation";

import { formatAdminDate } from "@/lib/utils/format";
import type { CatalogItem } from "@/lib/types/commerce";

export function RefreshCatalogAt({ refreshAtUtc, watchAvailability }: {
  refreshAtUtc?: string | null;
  watchAvailability: boolean;
}) {
  const router = useRouter();
  const [refreshing, startRefresh] = useTransition();
  useEffect(() => {
    function refreshVisibleShop() {
      if (document.visibilityState === "visible") router.refresh();
    }
    window.addEventListener("focus", refreshVisibleShop);
    document.addEventListener("visibilitychange", refreshVisibleShop);
    const interval = watchAvailability ? window.setInterval(refreshVisibleShop, 15000) : undefined;
    return () => {
      window.removeEventListener("focus", refreshVisibleShop);
      document.removeEventListener("visibilitychange", refreshVisibleShop);
      if (interval !== undefined) window.clearInterval(interval);
    };
  }, [watchAvailability, router]);
  useEffect(() => {
    const next = Date.parse(refreshAtUtc ?? "");
    if (!Number.isFinite(next)) return;
    const timer = window.setTimeout(() => router.refresh(), Math.min(2147483647, Math.max(250, next - Date.now() + 250)));
    return () => window.clearTimeout(timer);
  }, [refreshAtUtc, router]);
  return <button className="button button-secondary" type="button" disabled={refreshing}
    onClick={() => startRefresh(() => router.refresh())}>
    {refreshing ? "Đang tải lại…" : "Tải lại cửa hàng"}
  </button>;
}

export function ShopOfferCountdown({ untilUtc, label }: { untilUtc: string; label: string }) {
  const deadline = Date.parse(untilUtc);
  const [seconds, setSeconds] = useState<number | null>(null);
  useEffect(() => {
    if (!Number.isFinite(deadline)) return;
    const tick = () => setSeconds(Math.max(0, Math.ceil((deadline - Date.now()) / 1000)));
    const initial = window.setTimeout(tick, 0);
    const interval = window.setInterval(tick, 1000);
    return () => {
      window.clearTimeout(initial);
      window.clearInterval(interval);
    };
  }, [deadline]);

  if (!Number.isFinite(deadline)) return null;
  if (seconds === null) return <span>Đến {formatAdminDate(untilUtc)}</span>;
  if (seconds === 0) return <span>Đang cập nhật…</span>;
  const hours = Math.floor(seconds / 3600);
  const minutes = Math.floor(seconds / 60) % 60;
  const clock = hours >= 24 ? Math.floor(hours / 24) + " ngày " + (hours % 24) + " giờ"
    : hours > 0 ? hours + " giờ " + minutes + " phút"
    : String(minutes).padStart(2, "0") + ":" + String(seconds % 60).padStart(2, "0");
  return <span>{label} {clock}</span>;
}

export function RentalTimeLeft({ expiresAtUtc }: { expiresAtUtc: string }) {
  const router = useRouter();
  const expiry = Date.parse(expiresAtUtc);
  const [remaining, setRemaining] = useState<number | null>(null);
  useEffect(() => {
    const tick = () => {
      const minutes = Math.max(0, Math.ceil((expiry - Date.now()) / 60000));
      setRemaining(minutes);
      return minutes > 0;
    };
    if (!Number.isFinite(expiry)) return;
    const update = () => {
      if (tick()) return;
      window.clearInterval(timer);
      router.refresh();
    };
    const timer = window.setInterval(update, 1000);
    const initial = window.setTimeout(update, 0);
    return () => {
      window.clearTimeout(initial);
      window.clearInterval(timer);
    };
  }, [expiry, router]);

  if (!Number.isFinite(expiry)) return null;
  if (remaining === 0) return <p className="muted text-sm">Đã hết hạn thuê</p>;
  if (remaining == null) return <p className="muted text-sm">Dùng đến {formatAdminDate(expiresAtUtc)}</p>;
  const hours = Math.floor(remaining / 60);
  return <p className="muted text-sm">
    Còn {hours > 0 && <>{hours} giờ </>}{remaining % 60} phút · Đến {formatAdminDate(expiresAtUtc)}
  </p>;
}

const errors: Record<string, string> = {
  SHOP_SOLD_OUT: "Đợt bán đã hết suất.",
  SHOP_SALE_NOT_OPEN: "Đợt bán hiện chưa mở hoặc đã kết thúc.",
  SHOP_SALE_CHANGED: "Đợt bán đã thay đổi. Kiểm tra lại cửa hàng.",
  SHOP_PRICE_CHANGED: "Giá đã đổi. Vui lòng kiểm tra giá mới.",
  SHOP_ITEM_INACTIVE: "Vật phẩm đã ngừng bán.",
  SHOP_ITEM_ALREADY_OWNED: "Bạn đã sở hữu vật phẩm này.",
  SHOP_PARENT_REQUIRED: "Bạn cần sở hữu nhân vật hoặc thú cưng gốc.",
  SHOP_LEVEL_REQUIRED: "Bạn chưa đủ cấp để mua vật phẩm.",
  INSUFFICIENT_WALLET_BALANCE: "Số dư Credits không đủ.",
  PAYMENT_ORDER_CONFLICT: "Vật phẩm đang được giữ cho một đơn thanh toán.",
};

export function ShopBuyButton({ item }: { item: CatalogItem }) {
  const { itemId, dailyRental: rental } = item;
  const router = useRouter();
  const attempt = useRef<{ key: string; offer: CatalogItem } | null>(null);
  const pending = useRef(false);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  const [purchased, setPurchased] = useState(false);
  const [retry, setRetry] = useState(false);

  async function buy() {
    if (pending.current || purchased) return;
    pending.current = true;
    setBusy(true);
    setMessage("");
    setRetry(false);
    try {
      if (!attempt.current) {
        const quote = await fetch("/api/bff/player/purchase/quote?itemId=" + encodeURIComponent(itemId), { cache: "no-store" });
        const quoted = await quote.json();
        if (!quote.ok || !quoted.success) {
          setMessage(errors[quoted.errorCode] ?? "Chưa cập nhật được giá và số suất. Hãy thử lại.");
          if (quote.status === 404) router.refresh();
          return;
        }
        const offer = quoted.data as CatalogItem;
        const limited = offer.saleBatch;
        const rentalOffer = offer.dailyRental;
        if ((limited && limited.state !== "OPEN") || (rentalOffer && rentalOffer.remaining <= 0)) {
          setMessage(limited?.state === "UPCOMING" ? "Đợt bán chưa mở." :
            limited?.state === "ENDED" ? "Đợt bán đã kết thúc." : "Đợt bán đã hết suất.");
          router.refresh();
          return;
        }
        if (offer.price !== item.price || offer.promotion?.id !== item.promotion?.id
          || limited?.id !== item.saleBatch?.id || limited?.remaining !== item.saleBatch?.remaining
          || rentalOffer?.remaining !== rental?.remaining || rentalOffer?.resetsAtUtc !== rental?.resetsAtUtc) {
          setMessage("Giá hoặc số suất vừa thay đổi. Hãy kiểm tra lại trước khi mua.");
          router.refresh();
          return;
        }

        if (rentalOffer) {
          const expiry = formatAdminDate(new Date(Date.now() + 24 * 60 * 60 * 1000).toISOString());
          const confirmed = window.confirm("Thuê gói 24 giờ, còn " + rentalOffer.remaining + " suất hôm nay với "
            + offer.price.toLocaleString("vi-VN") + " Credits?\nDự kiến hết hạn " + expiry);
          if (!confirmed || Date.parse(rentalOffer.resetsAtUtc) <= Date.now()) {
            if (confirmed) setMessage("Suất thuê đã được làm mới. Hãy kiểm tra lại.");
            router.refresh();
            return;
          }
        }
        attempt.current = { key: crypto.randomUUID(), offer };
      }
      const { key, offer } = attempt.current;
      const response = await fetch("/api/bff/player/purchase", {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ itemId, expectedPrice: offer.price, expectedSaleBatchId: offer.saleBatch?.id ?? null,
          expectedPromotionId: offer.promotion?.id ?? null, accepts24HourRental: !!offer.dailyRental || undefined, idempotencyKey: key }),
      });
      const result = await response.json();
      if (response.ok && result.success) {
        setPurchased(true);
        setMessage("Đã thêm vào kho đồ.");
      } else {
        setMessage(errors[result.errorCode] ?? "Chưa xác nhận được giao dịch. Bạn có thể thử lại.");
        if (response.status < 500) attempt.current = null;
        else setRetry(true);
      }
      if (response.status < 500) router.refresh();
    } catch {
      setRetry(true);
      setMessage("Mất kết nối. Bấm Thử lại để kiểm tra giao dịch vừa gửi.");
    } finally {
      pending.current = false;
      setBusy(false);
    }
  }
  return <div>
    <button className="button" type="button" disabled={busy || purchased} onClick={buy}>
      {purchased ? "Đã mua" : busy ? "Đang xử lý…" : retry ? "Thử lại" : rental ? "Thuê 24 giờ" : "Mua"}
    </button>
    {message && <p className="mt-2 text-sm" role="status">{message}</p>}
  </div>;
}
