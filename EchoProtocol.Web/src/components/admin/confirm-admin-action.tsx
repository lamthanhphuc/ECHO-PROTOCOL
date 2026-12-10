"use client";

import { useEffect, useRef, useState } from "react";
import { AdminDialog } from "@/components/ui/admin-dialog";

export function useAdminConfirmation() {
  const [details, setDetails] = useState<{ title: string; target: string; impact: string; reason: string } | null>(null);
  const pending = useRef<((accepted: boolean) => void) | null>(null);

  useEffect(() => () => {
    pending.current?.(false);
    pending.current = null;
  }, []);

  function confirm(title: string, target: string, impact: string, reason = "") {
    if (pending.current) return Promise.resolve(false);
    return new Promise<boolean>((resolve) => {
      pending.current = resolve;
      setDetails({ title, target, impact, reason });
    });
  }

  function finish(accepted: boolean) {
    const resolve = pending.current;
    pending.current = null;
    setDetails(null);
    resolve?.(accepted);
  }

  const confirmation = details && <AdminDialog title={details.title} onDismiss={() => finish(false)}>
    {details.target && <p className="break-words font-semibold">{details.target}</p>}
    <p className="muted mt-1 text-sm">{details.impact}</p>
    {details.reason && <p className="mt-3 break-words text-sm"><strong>Lý do</strong> · {details.reason}</p>}
    <div className="mt-5 flex flex-wrap justify-end gap-2">
      <button type="button" className="button button-secondary" onClick={() => finish(false)}>Hủy</button>
      <button type="button" className="button" onClick={() => finish(true)}>Xác nhận</button>
    </div>
  </AdminDialog>;

  return { confirm, confirmation };
}
