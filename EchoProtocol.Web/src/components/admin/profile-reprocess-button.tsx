"use client";

import { useRouter } from "next/navigation";
import { useRef, useState } from "react";
import { AdminDialog } from "@/components/ui/admin-dialog";

export function ProfileReprocessButton({ matchId }: { matchId: string }) {
  const router = useRouter();
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  const [open, setOpen] = useState(false);
  const [queued, setQueued] = useState(false);
  const inFlight = useRef(false);
  async function reprocess() {
    if (inFlight.current) return;
    inFlight.current = true;
    setBusy(true);
    setMessage("");
    try {
      const response = await fetch(`/api/bff/admin/matches/${encodeURIComponent(matchId)}/reprocess-profiles`, {
        method: "POST", headers: { "Content-Type": "application/json" }, body: "{}",
      });
      const payload = await response.json();
      if (!response.ok || !payload.success) throw new Error("Không đưa được trận vào hàng đợi.");
      setOpen(false);
      setQueued(true);
      router.refresh();
    } catch {
      setMessage("Chưa xác nhận được yêu cầu. Hãy kiểm tra trạng thái hồ sơ của trận.");
    } finally {
      inFlight.current = false;
      setBusy(false);
    }
  }
  return <div className="mt-2">
    <button className="button button-secondary" type="button" onClick={() => { setMessage(""); setOpen(true); }} disabled={busy || queued}>Xử lý lại hồ sơ trận</button>
    {queued && <p className="mt-2 text-sm" role="status">Đã đưa trận vào hàng đợi.</p>}
    {open && <AdminDialog title="Xử lý lại hồ sơ trận" busy={busy} onDismiss={() => setOpen(false)}>
      <p className="muted mb-4 text-sm">Đưa hồ sơ của trận đang xem trở lại hàng đợi xử lý.</p>
      {message && <p className="mb-3 text-sm text-rose-300" role="alert">{message}</p>}
      <div className="flex flex-wrap justify-end gap-2">
        <button className="button button-secondary" type="button" onClick={() => setOpen(false)} disabled={busy}>Hủy</button>
        <button className="button" type="button" onClick={reprocess} disabled={busy}>{busy ? "Đang gửi…" : "Xác nhận"}</button>
      </div>
    </AdminDialog>}
  </div>;
}
