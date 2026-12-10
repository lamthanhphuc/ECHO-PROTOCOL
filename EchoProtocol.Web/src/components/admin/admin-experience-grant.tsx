"use client";

import { useRef, useState, type FormEvent } from "react";
import { useRouter } from "next/navigation";
import { AdminDialog } from "@/components/ui/admin-dialog";
import type { AdminExperienceReceipt, AdminUserProgression } from "@/lib/types/admin";
import { formatAdminDate, formatNumber } from "@/lib/utils/format";

export function AdminExperienceGrant({ userId, recipient, data }: {
  userId: string; recipient: string; data: AdminUserProgression;
}) {
  const router = useRouter();
  const [open, setOpen] = useState(false);
  const [amount, setAmount] = useState("");
  const [reason, setReason] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [receipt, setReceipt] = useState<AdminExperienceReceipt | null>(null);
  const [pending, setPending] = useState(false);
  const requestId = useRef<string | null>(null);
  const sending = useRef(false);
  const value = Number(amount);
  const valid = Number.isInteger(value) && value > 0 && value <= 100000 && !!reason.trim();

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (sending.current || !valid) return;
    requestId.current ??= crypto.randomUUID();
    sending.current = true;
    setBusy(true);
    setPending(true);
    setError("");
    try {
      const response = await fetch(`/api/bff/admin/users/${encodeURIComponent(userId)}/experience`, {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ requestId: requestId.current, amount: value, reason: reason.trim() }),
      });
      if ([400, 401, 403, 404, 409, 422].includes(response.status)) {
        requestId.current = null;
        setPending(false);
        setError("Yêu cầu chưa được chấp nhận. Hãy kiểm tra hồ sơ và số XP.");
        return;
      }
      const body = await response.json();
      if (!response.ok || !body.success || !body.data) throw new Error();
      setReceipt(body.data);
      requestId.current = null;
      setPending(false);
      setAmount("");
      setReason("");
      setOpen(false);
      router.refresh();
    } catch {
      setError("Chưa xác nhận được kết quả. Thử lại sẽ gửi cùng yêu cầu.");
    } finally {
      sending.current = false;
      setBusy(false);
    }
  }

  const grants = receipt && !data.grants.some(grant => grant.id === receipt.id)
    ? [receipt, ...data.grants].slice(0, 20) : data.grants;
  return <div>
    <button type="button" className="button button-secondary" onClick={() => setOpen(true)}>Cấp XP</button>
    {receipt && <div role="status" className="mt-2 text-sm">
      <p>Đã cộng {formatNumber(receipt.amount)} XP · Cấp {receipt.levelBefore} → {receipt.levelAfter}</p>
      <a className="admin-link" href={"#xp-grant-" + receipt.id}
        onClick={() => { const details = document.getElementById("xp-grant-history"); if (details instanceof HTMLDetailsElement) details.open = true; }}>Xem lần cấp XP</a>
    </div>}
    {grants.length > 0 && <details id="xp-grant-history" className="mt-3 text-sm">
      <summary className="cursor-pointer">Lịch sử cấp XP</summary>
      {grants.map(grant => <div key={grant.id} id={"xp-grant-" + grant.id} className="mt-2 border-t border-[var(--line)] py-2">
        <p>+{formatNumber(grant.amount)} XP · Cấp {grant.levelBefore} → {grant.levelAfter} · {formatAdminDate(grant.createdAtUtc)}</p>
        <p className="muted break-words">{grant.reason}</p>
        <details className="muted text-xs"><summary>Chi tiết kỹ thuật</summary><p className="break-all">Mã quản trị viên · {grant.adminUserId}</p></details>
      </div>)}
    </details>}
    {open && <AdminDialog title="Cấp XP" busy={busy} onDismiss={() => setOpen(false)}>
      <form onSubmit={submit} className="grid gap-4">
        <p className="break-words text-sm">{recipient} · Cấp {data.profile.level} · {formatNumber(data.profile.experiencePoints)} XP</p>
        <label className="admin-field">Số XP cần cộng
          <input className="input" type="number" min={1} max={100000} step={1} required readOnly={pending}
            value={amount} onChange={event => setAmount(event.target.value)} />
        </label>
        {!pending && value > 0 && <p className="muted text-sm">XP dự kiến · {formatNumber(data.profile.experiencePoints + value)} XP</p>}
        <label className="admin-field">Lý do
          <input className="input" required maxLength={200} readOnly={pending} value={reason} onChange={event => setReason(event.target.value)} />
        </label>
        {error && <p role="alert" className="text-sm text-rose-300">{error}</p>}
        <div className="flex flex-wrap justify-end gap-2">
          <button type="button" className="button button-secondary" disabled={busy} onClick={() => setOpen(false)}>Hủy</button>
          <button className="button" disabled={busy || !valid}>{busy ? "Đang xác nhận…" : pending ? "Thử lại" : "Xác nhận cấp XP"}</button>
        </div>
      </form>
    </AdminDialog>}
  </div>;
}
