"use client";

import Link from "next/link";
import { useRouter } from "next/navigation";
import { useRef, useState, type FormEvent } from "react";
import { AdminDialog } from "@/components/ui/admin-dialog";
import { formatNumber } from "@/lib/utils/format";

type CreditRequest = { requestId: string; amount: number; reason: string };
type CreditReceipt = { transactionId: string; amount: number; balanceAfter: number };

export function AdminCreditGrant({ userId, adminId, currentBalance, recipient }: {
  userId: string; adminId: string; currentBalance: number; recipient: string;
}) {
  const router = useRouter();
  const [open, setOpen] = useState(false);
  const [amount, setAmount] = useState("");
  const [reason, setReason] = useState("");
  const [pending, setPending] = useState<CreditRequest | null>(null);
  const [receipt, setReceipt] = useState<CreditReceipt | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const sending = useRef(false);
  const storageKey = `admin-credit:${adminId}:${userId}`;
  const walletHistory = `/admin/wallet-transactions?userId=${encodeURIComponent(userId)}&type=ADMIN_GRANT`;
  const value = Number(amount);
  const validAmount = Number.isInteger(value) && value >= 1 && value <= 100000;
  const valid = validAmount && reason.trim().length > 0;

  function remember(request: CreditRequest | null) {
    setPending(request);
    try {
      if (request) sessionStorage.setItem(storageKey, JSON.stringify(request));
      else sessionStorage.removeItem(storageKey);
    } catch { /* The pending request remains available while this page is open. */ }
  }

  function show() {
    let request = pending;
    try {
      const saved = sessionStorage.getItem(storageKey);
      if (saved) request = JSON.parse(saved) as CreditRequest;
    } catch { /* Use the pending request in memory. */ }
    setPending(request);
    setAmount(request ? String(request.amount) : "");
    setReason(request?.reason ?? "");
    setError(request ? "Chưa xác nhận được lần cộng trước. Có thể kiểm tra lịch sử hoặc thử lại cùng yêu cầu." : "");
    setOpen(true);
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (sending.current || (!pending && !valid)) return;
    const request = pending ?? { requestId: crypto.randomUUID(), amount: value, reason: reason.trim() };
    sending.current = true;
    setBusy(true);
    setError("");
    remember(request);
    try {
      const response = await fetch(`/api/bff/admin/users/${encodeURIComponent(userId)}/wallet/credit`, {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify(request),
      });
      if ([400, 401, 403, 404, 409, 422].includes(response.status)) {
        if (!pending || response.status === 409) remember(null);
        setError(response.status === 409 ? "Yêu cầu đã được dùng. Hãy kiểm tra lịch sử cấp Credits."
          : pending ? "Chưa xác nhận được lần cộng trước. Hãy kiểm tra lịch sử hoặc đăng nhập lại rồi thử cùng yêu cầu."
            : "Yêu cầu chưa được chấp nhận. Hãy kiểm tra tài khoản và số Credits.");
        return;
      }
      const payload = await response.json();
      if (!response.ok || !payload.success || !payload.data) throw new Error();
      remember(null);
      setReceipt(payload.data);
      setOpen(false);
      router.refresh();
    } catch {
      setError("Chưa xác nhận được kết quả. Thử lại sẽ gửi cùng yêu cầu.");
    } finally {
      sending.current = false;
      setBusy(false);
    }
  }

  return <div>
    <button type="button" className="button button-secondary" onClick={show}>Cộng Credits</button>
    {receipt && <div role="status" className="mt-2 text-sm">
      <p>Đã cộng {formatNumber(receipt.amount)} Credits · Số dư sau giao dịch {formatNumber(receipt.balanceAfter)} Credits</p>
      <Link className="admin-link" href={"/admin/wallet-transactions/" + receipt.transactionId}>Xem giao dịch cấp Credits</Link>
    </div>}
    {open && <AdminDialog title="Cộng Credits" busy={busy} onDismiss={() => setOpen(false)}>
      <form className="grid gap-4" onSubmit={submit}>
        <p className="break-words text-sm">{recipient} · Ví Credits</p>
        <dl className="grid gap-3 text-sm sm:grid-cols-2">
          <div><dt className="muted">Số dư hiện tại</dt><dd>{formatNumber(currentBalance)} Credits</dd></div>
          {!pending && validAmount && <div><dt className="muted">Số dư dự kiến</dt><dd>{formatNumber(currentBalance + value)} Credits</dd></div>}
        </dl>
        <label className="admin-field">Số Credits cần cộng
          <input className="input" type="number" min={1} max={100000} step={1} required readOnly={!!pending} value={amount}
            onChange={event => setAmount(event.target.value)} />
        </label>
        <label className="admin-field">Lý do
          <input className="input" required maxLength={200} readOnly={!!pending} value={reason}
            onChange={event => setReason(event.target.value)} />
        </label>
        {error && <p role="alert" className="text-sm text-rose-300">{error}</p>}
        {pending && !busy && <Link className="admin-link text-sm" href={walletHistory}>Xem lịch sử cấp Credits</Link>}
        <div className="flex flex-wrap justify-end gap-2">
          <button className="button button-secondary" type="button" disabled={busy} onClick={() => setOpen(false)}>Hủy</button>
          <button className="button" disabled={busy || (!pending && !valid)}>
            {busy ? "Đang xác nhận…" : pending ? "Thử lại" : "Xác nhận cộng Credits"}
          </button>
        </div>
      </form>
    </AdminDialog>}
  </div>;
}
