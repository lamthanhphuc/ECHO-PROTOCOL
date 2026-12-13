"use client";

import { notifyPlayerChange } from "@/components/player/player-refresh";
import Link from "next/link";
import { useEffect, useState } from "react";
import type { ApiResponse } from "@/lib/types/common";
import type { PaymentOrder, PaymentStatus } from "@/lib/types/payment";
import type { PlayerProfile } from "@/lib/types/player";
import { formatNumber } from "@/lib/utils/format";

const states: Record<PaymentStatus, { title: string; detail: string }> = {
  CREATED: { title: "Đã tạo đơn thanh toán", detail: "Đang chờ thanh toán được xác nhận." },
  PENDING_PAYMENT: { title: "Đang chờ xác nhận thanh toán", detail: "Trang sẽ tự cập nhật khi máy chủ nhận được kết quả." },
  PAID: { title: "Đã nhận tiền · Đang xử lý đơn", detail: "Credits sẽ vào ví khi cấp phát hoàn tất." },
  FULFILLED: { title: "Đã cộng Credits", detail: "" },
  FAILED: { title: "Thanh toán thất bại", detail: "Mở lịch sử thanh toán để xem lại đơn." },
  CANCELLED: { title: "Đơn thanh toán đã hủy", detail: "Mở lịch sử thanh toán để xem lại đơn." },
  EXPIRED: { title: "Đơn thanh toán đã hết hạn", detail: "Mở lịch sử thanh toán nếu bạn đã chuyển tiền." },
};

const pendingOrderKey = "echo.pendingPaymentOrderId";

export function PaymentStatusMonitor() {
  const [order, setOrder] = useState<PaymentOrder | null>(null);
  const [balance, setBalance] = useState<number | null>(null);
  const [issue, setIssue] = useState("");
  const [canRetry, setCanRetry] = useState(false);
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    const orderId = sessionStorage.getItem(pendingOrderKey);
    const controller = new AbortController();
    const { signal } = controller;
    let polls = 0;
    let timer: ReturnType<typeof setTimeout>;
    const poll = async () => {
      if (!orderId) {
        setIssue("Mở lịch sử thanh toán để tìm đơn của bạn.");
        return;
      }
      try {
        const response = await fetch("/api/bff/payments/orders/" + encodeURIComponent(orderId), { cache: "no-store", signal });
        const payload = await response.json() as ApiResponse<PaymentOrder>;
        if (signal.aborted) return;
        if (!response.ok || !payload.data) throw new Error("Không thể kiểm tra trạng thái đơn.");
        const current = payload.data;
        setOrder(current);
        if (current.status === "FULFILLED") {
          notifyPlayerChange();
          if (sessionStorage.getItem(pendingOrderKey) === orderId) sessionStorage.removeItem(pendingOrderKey);
          if (current.fulfillmentKind !== "INVENTORY_ITEM") {
            const profile = await fetch("/api/bff/player/profile", { cache: "no-store", signal })
              .then(async (result) => result.ok ? await result.json() as ApiResponse<PlayerProfile> : null)
              .catch(() => null);
            if (!signal.aborted && profile?.data) setBalance(profile.data.walletBalance);
          }
          return;
        }
        if (["FAILED", "CANCELLED", "EXPIRED"].includes(current.status)) return;
        if (++polls < 40) timer = setTimeout(poll, 2500);
        else {
          setIssue("Đã dừng tự kiểm tra. Bạn có thể kiểm tra lại đơn.");
          setCanRetry(true);
        }
      } catch {
        if (signal.aborted) return;
        setIssue("Không thể kiểm tra trạng thái đơn. Hãy thử lại hoặc mở lịch sử thanh toán.");
        setCanRetry(true);
      }
    };
    timer = setTimeout(poll, 0);
    return () => {
      controller.abort();
      clearTimeout(timer);
    };
  }, [attempt]);

  const isItem = order?.fulfillmentKind === "INVENTORY_ITEM";
  const status = order && states[order.status];
  const title = isItem && order.status === "FULFILLED" ? "Đã thêm vật phẩm vào kho đồ"
    : status?.title ?? (issue ? "Chưa xác nhận được đơn" : "Đang tìm đơn thanh toán…");
  const detail = isItem && order.status === "PAID" ? "Vật phẩm đang chờ được cấp vào kho đồ." : status?.detail;

  return <div className="panel max-w-3xl rounded-lg p-5 sm:p-6">
    <div role="status">
      <h1 className="page-title font-semibold text-white">{title}</h1>
      {detail && <p className="muted mt-2">{detail}</p>}
      {balance !== null && <p className="mt-3 text-emerald-300">Số dư mới {formatNumber(balance)} Credits</p>}
    </div>
    {issue && <p role="alert" className="mt-4 rounded border border-amber-800 bg-amber-950/20 p-3 text-amber-200">{issue}</p>}
    <div className="mt-5 flex flex-wrap items-center gap-3">
      {canRetry ? <button className="button" type="button" onClick={() => {
        setIssue("");
        setCanRetry(false);
        setAttempt((current) => current + 1);
      }}>Kiểm tra lại</button>
        : order?.status === "FULFILLED"
          ? <Link className="button" href={isItem ? "/inventory" : "/wallet"}>{isItem ? "Xem kho đồ" : "Quay lại ví"}</Link>
          : <Link className="button" href={order ? "/wallet/history/" + encodeURIComponent(order.paymentOrderId) : "/wallet/history"}>
            {order ? "Xem chi tiết đơn" : "Lịch sử thanh toán"}
          </Link>}
      {(canRetry || order?.status === "FULFILLED") && <Link className="admin-link text-sm"
        href={order ? "/wallet/history/" + encodeURIComponent(order.paymentOrderId) : "/wallet/history"}>
        {order ? "Xem chi tiết đơn" : "Lịch sử thanh toán"}
      </Link>}
    </div>
  </div>;
}
