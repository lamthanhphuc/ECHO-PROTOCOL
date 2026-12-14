"use client";

import Link from "next/link";
import { useRef, useState } from "react";
import type { ApiResponse } from "@/lib/types/common";
import type { PaymentCheckout, PaymentOrder } from "@/lib/types/payment";

const paymentErrors: Record<string, string> = {
  PAYMENT_PACKAGE_CHANGED: "Gói nạp đã thay đổi. Tải lại trang để kiểm tra giá và Credits.",
  PAYMENT_PRODUCT_INVALID: "Gói này hiện không còn bán. Hãy tải lại trang và chọn gói khác.",
  PAYMENT_PROVIDER_UNAVAILABLE: "Cổng thanh toán tạm thời gián đoạn. Hãy thử lại sau.",
  PAYMENT_ORDER_EXPIRED: "Đơn đã hết hạn. Bạn có thể tạo đơn mới nếu chưa chuyển tiền.",
  PAYMENT_CHECKOUT_RECOVERY_PENDING: "Đơn đang được kiểm tra. Hãy xem lịch sử thanh toán trước khi thử lại.",
  PAYMENT_ORDER_CONFLICT: "Có đơn chưa hoàn tất. Hãy kiểm tra lịch sử thanh toán trước khi thử lại.",
  PAYMENT_INVALID_STATE_TRANSITION: "Đơn này không thể thanh toán tiếp. Hãy kiểm tra lịch sử thanh toán.",
};

function paymentError(response: Response, code: string | null | undefined, fallback: string) {
  if (response.status === 401) return "Phiên đăng nhập đã hết hạn. Hãy đăng nhập lại để tiếp tục.";
  return code && Object.hasOwn(paymentErrors, code) ? paymentErrors[code] : fallback;
}

export function PaymentFlowButton({ productReference, provider = "PAYOS", expectedRevision }: {
  productReference: string; provider?: "PAYOS"; expectedRevision?: number;
}) {
  const attempt = useRef<{ key: string; orderId?: string } | null>(null);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState("");

  async function start() {
    if (loading) return;
    setLoading(true);
    setError("");
    let failureMessage = "Chưa tạo được đơn thanh toán. Hãy thử lại.";
    try {
      const current = attempt.current ??= { key: crypto.randomUUID() };
      if (!current.orderId) {
        const response = await fetch("/api/bff/payments/orders", {
          method: "POST", headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ productReference, provider, expectedRevision, idempotencyKey: current.key }),
        });
        const payload = await response.json() as ApiResponse<PaymentOrder>;
        if (!response.ok || !payload.data?.paymentOrderId) {
          setError(paymentError(response, payload.errorCode, failureMessage));
          return;
        }
        current.orderId = payload.data.paymentOrderId;
      }

      failureMessage = "Chưa mở được liên kết thanh toán. Hãy kiểm tra đơn trong lịch sử hoặc thử lại.";
      const response = await fetch("/api/bff/payments/orders/" + encodeURIComponent(current.orderId) + "/checkout", { method: "POST" });
      const payload = await response.json() as ApiResponse<PaymentCheckout>;
      if (!response.ok || !payload.data) {
        if (payload.errorCode === "PAYMENT_ORDER_EXPIRED") attempt.current = null;
        setError(paymentError(response, payload.errorCode, failureMessage));
        return;
      }

      const checkout = new URL(payload.data.checkoutUrl);
      if (checkout.protocol !== "https:") {
        setError(failureMessage);
        return;
      }
      sessionStorage.setItem("echo.pendingPaymentOrderId", current.orderId);
      window.location.assign(checkout.toString());
    } catch {
      setError(failureMessage);
    } finally {
      setLoading(false);
    }
  }

  return <div>
    <button type="button" className="button" onClick={start} disabled={loading}>
      {loading ? "Đang tạo liên kết…" : "Nạp Credits"}
    </button>
    {error && <div className="mt-2 space-y-1 text-sm">
      <p className="text-rose-300" role="alert">{error}</p>
      <Link className="admin-link" href="/wallet/history">Xem lịch sử thanh toán</Link>
    </div>}
  </div>;
}
