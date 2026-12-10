"use client";

import { useRef, useState } from "react";
import { useRouter } from "next/navigation";
import { useAdminConfirmation } from "./confirm-admin-action";

export function PaymentRecoveryButton({ orderId }: { orderId: string }) {
  const router = useRouter();
  const { confirm, confirmation } = useAdminConfirmation();
  const requested = useRef(false);
  const [state, setState] = useState<"idle" | "busy" | "done" | "failed">("idle");

  async function recover() {
    if (requested.current || !await confirm("Yêu cầu cấp lại", orderId,
      "Thử cấp Credits hoặc vật phẩm cho đơn này.", "Đã đối chiếu thanh toán và đơn đang chờ cấp phát.")) return;
    requested.current = true;
    setState("busy");
    try {
      const response = await fetch(`/api/bff/admin/payments/${encodeURIComponent(orderId)}/retry-fulfillment`, {
        method: "POST", headers: { "Content-Type": "application/json" }, body: "{}",
      });
      const payload = await response.json();
      if (!response.ok || !payload.success) throw new Error("Payment recovery failed");
      setState("done");
      router.refresh();
    } catch {
      requested.current = false;
      setState("failed");
    }
  }

  return <div className="mt-3">
    <button type="button" className="button button-secondary" disabled={state === "busy" || state === "done"} onClick={recover}>
      {state === "busy" ? "Đang xử lý…" : state === "done" ? "Đã gửi yêu cầu" : "Yêu cầu cấp lại"}
    </button>
    {state === "done" && <p role="status" className="mt-2 text-sm">Đã gửi yêu cầu cấp lại. Đang cập nhật trạng thái đơn.</p>}
    {state === "failed" && <p role="alert" className="mt-2 text-sm text-rose-300">Chưa xác nhận được việc cấp lại. Kiểm tra lịch sử từ cổng thanh toán hoặc thử lại.</p>}
    {confirmation}
  </div>;
}
