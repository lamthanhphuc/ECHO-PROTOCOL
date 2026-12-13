"use client";

import { useEffect, useRef, useState } from "react";
import { notifyPlayerChange, usePlayerRefresh } from "./player-refresh";
import { useRouter } from "next/navigation";

import { AdminDialog as Dialog } from "@/components/ui/admin-dialog";
import { formatAdminDate, formatNumber } from "@/lib/utils/format";
import type { CatalogItem } from "@/lib/types/commerce";

export function RefreshCatalogAt({ refreshAtUtc, watchAvailability }: {
  refreshAtUtc?: string | null;
  watchAvailability: boolean;
}) {
  const router = useRouter();
  usePlayerRefresh(watchAvailability);
  useEffect(() => {
    const next = Date.parse(refreshAtUtc ?? "");
    if (!Number.isFinite(next)) return;
    const timer = window.setTimeout(() => router.refresh(), Math.min(2147483647, Math.max(250, next - Date.now() + 250)));
    return () => window.clearTimeout(timer);
  }, [refreshAtUtc, router]);
  return null;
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

type PurchaseQuote = CatalogItem & { walletBalance: number };

function sameOffer(a: CatalogItem, b: CatalogItem) {
  return a.itemId === b.itemId && a.price === b.price && a.promotion?.id === b.promotion?.id
    && a.saleBatch?.id === b.saleBatch?.id && a.saleBatch?.remaining === b.saleBatch?.remaining
    && a.dailyRental?.remaining === b.dailyRental?.remaining && a.dailyRental?.resetsAtUtc === b.dailyRental?.resetsAtUtc;
}

export function ShopBuyButton({ item }: { item: CatalogItem }) {
  const { itemId, dailyRental: rental } = item;
  const router = useRouter();
  const attempt = useRef<{ key: string; offer: CatalogItem } | null>(null);
  const pending = useRef(false);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  const [purchased, setPurchased] = useState(false);
  const [retry, setRetry] = useState(false);

  const [review, setReview] = useState<{ offer: PurchaseQuote; expiry: string } | null>(null);

  async function buy(confirmed?: PurchaseQuote) {
    if (pending.current || purchased) return;
    pending.current = true;
    setBusy(true);
    setReview(null);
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
        const offer = quoted.data as PurchaseQuote;
        const limited = offer.saleBatch;
        const rentalOffer = offer.dailyRental;
        if ((limited && limited.state !== "OPEN") || (rentalOffer && rentalOffer.remaining <= 0)) {
          setMessage(limited?.state === "UPCOMING" ? "Đợt bán chưa mở." :
            limited?.state === "ENDED" ? "Đợt bán đã kết thúc." : "Đợt bán đã hết suất.");
          router.refresh();
          return;
        }
        if (!sameOffer(offer, item) || (confirmed && !sameOffer(offer, confirmed))
          || (rentalOffer && Date.parse(rentalOffer.resetsAtUtc) <= Date.now())) {
          setMessage("Giá hoặc số suất vừa thay đổi. Hãy kiểm tra lại trước khi mua.");
          router.refresh();
          return;
        }
        if (!Number.isSafeInteger(offer.walletBalance) || offer.walletBalance < offer.price) {
          setMessage("Số dư Credits không đủ hoặc chưa cập nhật được. Hãy kiểm tra lại ví.");
          router.refresh();
          return;
        }
        if (!confirmed || confirmed.walletBalance !== offer.walletBalance) {
          if (confirmed) setMessage("Số dư vừa thay đổi. Vui lòng xác nhận lại.");
          setReview({ offer, expiry: rentalOffer ? formatAdminDate(new Date(Date.now() + 86400000).toISOString()) : "" });
          return;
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
        notifyPlayerChange();
        setPurchased(true);
        setMessage("Đã thêm vào kho đồ.");
      } else {
        setMessage(errors[result.errorCode] ?? "Chưa xác nhận được giao dịch. Bạn có thể thử lại.");
        if (response.status < 500) attempt.current = null;
        else setRetry(true);
      }
      if (response.status < 500) router.refresh();
    } catch {
      setRetry(!!attempt.current);
      setMessage(attempt.current ? "Mất kết nối. Bấm Thử lại để kiểm tra giao dịch vừa gửi."
        : "Chưa tải được báo giá. Vui lòng thử lại.");
    } finally {
      pending.current = false;
      setBusy(false);
    }
  }
  return <div>
    <button className="button" type="button" disabled={purchased} aria-disabled={busy || purchased} aria-busy={busy} onClick={() => buy()}>
      {purchased ? "Đã mua" : busy ? "Đang xử lý…" : retry ? "Thử lại" : rental ? "Thuê 24 giờ" : "Mua"}
    </button>
    {message && !review && <p className="mt-2 text-sm" role="status">{message}</p>}
    {review && <Dialog title={review.offer.dailyRental ? "Xác nhận thuê 24 giờ" : "Xác nhận mua vật phẩm"}
      onDismiss={() => { setReview(null); setMessage(""); }}>
      {message && <p className="mb-3 text-amber-200" role="alert">{message}</p>}
      <h3 className="text-lg font-semibold [overflow-wrap:anywhere]">{item.name}</h3>
      <p className="muted mt-1 text-sm">{review.offer.dailyRental
        ? `Thuê 24 giờ · Dự kiến hết hạn ${review.expiry} (giờ Việt Nam)`
        : "Sở hữu vĩnh viễn trong kho đồ."}</p>
      <dl className="my-5 space-y-3 tabular-nums">
        <div className="flex flex-wrap justify-between gap-2"><dt>Số dư hiện tại</dt><dd>{formatNumber(review.offer.walletBalance)} Credits</dd></div>
        <div className="flex flex-wrap justify-between gap-2"><dt>{review.offer.dailyRental ? "Giá thuê" : "Giá mua"}</dt>
          <dd>−{formatNumber(review.offer.price)} Credits</dd></div>
        <div className="flex flex-wrap justify-between gap-2 border-t border-[var(--line)] pt-3 font-semibold">
          <dt>Số dư dự kiến</dt><dd>{formatNumber(review.offer.walletBalance - review.offer.price)} Credits</dd></div>
      </dl>
      <div className="flex flex-wrap justify-end gap-3">
        <button type="button" className="button button-secondary" onClick={() => { setReview(null); setMessage(""); }}>Hủy</button>
        <button type="button" className="button" disabled={busy} onClick={() => buy(review.offer)}>
          {review.offer.dailyRental ? "Xác nhận thuê" : "Xác nhận mua"}
        </button>
      </div>
    </Dialog>}
  </div>;
}
