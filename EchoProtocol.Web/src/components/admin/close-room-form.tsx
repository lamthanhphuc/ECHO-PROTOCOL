"use client";

import { useRouter } from "next/navigation";
import { useEffect, useRef, useState, type FormEvent } from "react";
import { AdminDialog } from "@/components/ui/admin-dialog";
import { adminRoomClosePending } from "./connection-evidence";
import { DashboardRefresh } from "./dashboard-refresh";

export function RoomCloseRefresh({ remainingMs }: { remainingMs: number }) {
  const router = useRouter();
  useEffect(() => {
    if (!remainingMs) return;
    const timers = [2500, 6000, 12000].filter(delay => delay < remainingMs)
      .concat(remainingMs + 250).map(delay => setTimeout(() => router.refresh(), delay));
    return () => timers.forEach(clearTimeout);
  }, [remainingMs, router]);
  return remainingMs ? <DashboardRefresh label="Kiểm tra xác nhận" /> : null;
}

export function CloseRoomForm({ roomInstanceId, roomName }: { roomInstanceId: string; roomName: string }) {
  const router = useRouter();
  const pending = useRef<{ actionId: string; reason: string } | null>(null);
  const sending = useRef(false);
  const [open, setOpen] = useState(false);
  const [draftReason, setDraftReason] = useState("");
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  const [closed, setClosed] = useState(false);

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (sending.current || closed) return;
    const reason = String(new FormData(event.currentTarget).get("reason") || "").trim();
    if (reason.length < 10 || reason.length > 500) {
      setMessage("Nhập lý do dài 10–500 ký tự.");
      return;
    }
    if (!pending.current || pending.current.reason !== reason) pending.current = { actionId: crypto.randomUUID(), reason };
    sending.current = true;
    setBusy(true);
    setMessage("");
    try {
      const response = await fetch(`/api/bff/admin/rooms/${encodeURIComponent(roomInstanceId)}/close`, {
        method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(pending.current),
      });
      const payload = await response.json();
      if (!response.ok || !payload.success) throw new Error();
      pending.current = null;
      setClosed(true);
      setOpen(false);
      router.refresh();
    } catch {
      setMessage("Chưa xác nhận được yêu cầu. Hãy kiểm tra trạng thái phòng hoặc thử gửi lại.");
    } finally {
      sending.current = false;
      setBusy(false);
    }
  }

  return <div>
    {closed ? <p role="status" className="text-sm text-amber-200">{adminRoomClosePending}</p>
      : <button className="button button-secondary" type="button" onClick={() => {
        setDraftReason(pending.current?.reason ?? "");
        setMessage("");
        setOpen(true);
      }}>Đóng phòng</button>}
    {open && <AdminDialog title="Đóng phòng" busy={busy} onDismiss={() => setOpen(false)}>
      <form className="grid gap-4" onSubmit={submit}>
        <p className="break-words">{roomName}</p>
        <p className="muted text-sm">Phòng ngừng nhận người chơi. Game sẽ xác nhận sau khi xử lý yêu cầu.</p>
        <label className="admin-field">Lý do đóng
          <input className="input" name="reason" required minLength={10} maxLength={500} disabled={busy}
            defaultValue={draftReason} />
        </label>
        {message && <p role="alert" className="text-sm text-rose-300">{message}</p>}
        <div className="flex flex-wrap justify-end gap-2">
          <button className="button button-secondary" type="button" onClick={() => setOpen(false)} disabled={busy}>Hủy</button>
          <button className="button" disabled={busy}>{busy ? "Đang gửi…" : "Xác nhận đóng phòng"}</button>
        </div>
      </form>
    </AdminDialog>}
  </div>;
}
