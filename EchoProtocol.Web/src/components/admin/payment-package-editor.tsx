"use client";

import { useState, type FormEvent } from "react";
import { useRouter } from "next/navigation";
import { AdminDialog } from "@/components/ui/admin-dialog";
import { PageHeader } from "@/components/ui/panel";
import { RecordCell, RecordTable } from "@/components/ui/record-table";
import type { PaymentPackage } from "@/lib/types/payment";
import { formatMoney, formatNumber } from "@/lib/utils/format";
import { useAdminConfirmation } from "./confirm-admin-action";

export function PaymentPackageEditor({ items }: { items: PaymentPackage[] }) {
  const router = useRouter();
  const { confirm, confirmation } = useAdminConfirmation();
  const [editing, setEditing] = useState<PaymentPackage | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const creating = editing?.revision === -1;

  function open(item?: PaymentPackage) {
    setError("");
    setNotice("");
    setEditing(item ?? { productReference: "TOPUP_" + crypto.randomUUID().replaceAll("-", ""),
      revision: -1, displayName: "", amount: 0, walletCredit: 0, isActive: true });
  }

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!editing || busy) return;
    const form = new FormData(event.currentTarget);
    const displayName = String(form.get("displayName") ?? "").trim();
    const amount = Number(form.get("amount"));
    const walletCredit = Number(form.get("walletCredit"));
    const isActive = form.has("isActive");
    if (!displayName) return setError("Nhập tên gói nạp.");
    if (editing.displayName === displayName && editing.amount === amount &&
        editing.walletCredit === walletCredit && editing.isActive === isActive) {
      return setError("Chưa có thay đổi để lưu.");
    }
    const terms = formatMoney(amount, "VND") + " · " + formatNumber(walletCredit) + " Credits";
    if (!await confirm(creating ? "Thêm gói nạp" : "Cập nhật gói nạp", displayName,
      terms + (isActive ? " · Mở bán" : " · Ngừng bán") + ". Đơn đã tạo giữ nguyên.", "")) return;
    setBusy(true);
    setError("");
    try {
      const response = await fetch("/api/bff/admin/payment-packages", {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ productReference: editing.productReference, expectedRevision: editing.revision,
          displayName, amount, walletCredit, isActive }),
      });
      if (!response.ok) {
        if (response.status === 409) {
          router.refresh();
          return setError("Gói đã thay đổi. Đóng cửa sổ và mở lại gói để xem bản mới.");
        }
        if (response.status === 400 && (await response.json().catch(() => null))?.errorCode === "PAYMENT_FULFILLMENT_TARGET_INVALID")
          return setError("Có ví không đủ hạn mức để nhận gói này. Hãy giảm số Credits.");
        return setError(response.status === 400 ? "Kiểm tra tên, giá và số Credits." : "Không thể lưu gói nạp. Kiểm tra lại phiên đăng nhập.");
      }
      setNotice((creating ? "Đã thêm " : "Đã cập nhật ") + displayName + ".");
      setEditing(null);
      router.refresh();
    } catch {
      setError("Chưa xác nhận được kết quả. Kiểm tra lịch sử trước khi thử lại.");
    } finally {
      setBusy(false);
    }
  }

  return <>
    <div className="mb-4 flex flex-wrap items-start justify-between gap-x-3">
      <PageHeader title="Quản lý gói nạp" />
      <button className="button" onClick={() => open()}>Thêm gói nạp</button>
    </div>
    {notice && <p role="status" className="operation-positive mb-3 break-words text-sm">{notice}</p>}
    {items.length ? <RecordTable label="Gói nạp" headings={["Tên gói", "Giá bán", "Credits", "Trạng thái", "Thao tác"]}>
      {items.map(item => <tr key={item.productReference}>
        <RecordCell label="Tên gói"><strong className="break-words">{item.displayName}</strong></RecordCell>
        <RecordCell label="Giá bán"><span className="tabular-nums">{formatMoney(item.amount, "VND")}</span></RecordCell>
        <RecordCell label="Credits"><span className="tabular-nums">{formatNumber(item.walletCredit)}</span></RecordCell>
        <RecordCell label="Trạng thái"><span className={item.isActive ? "operation-positive" : "muted"}>
          {item.isActive ? "Đang bán" : "Ngừng bán"}</span></RecordCell>
        <RecordCell label="Thao tác"><button className="admin-link" onClick={() => open(item)}
          aria-label={"Chỉnh sửa " + item.displayName}>Chỉnh sửa</button></RecordCell>
      </tr>)}
    </RecordTable> : <p className="muted">Chưa có gói nạp. Chọn Thêm gói nạp để tạo gói đầu tiên.</p>}
    {editing && <AdminDialog title={creating ? "Thêm gói nạp" : "Chỉnh sửa gói nạp"} busy={busy} onDismiss={() => setEditing(null)}>
      <form onSubmit={save} className="grid gap-4">
        <label className="admin-field">Tên gói
          <input className="input" name="displayName" required maxLength={100} defaultValue={editing.displayName} />
        </label>
        <div className="grid gap-4 sm:grid-cols-2">
          <label className="admin-field">Giá bán (VND)
            <input className="input" type="number" name="amount" required min={1} max={2147483647} defaultValue={editing.amount || ""} />
          </label>
          <label className="admin-field">Số Credits
            <input className="input" type="number" name="walletCredit" required min={1} max={2147483647} defaultValue={editing.walletCredit || ""} />
          </label>
        </div>
        <label className="flex items-center gap-2 text-sm">
          <input type="checkbox" name="isActive" defaultChecked={editing.isActive} />Mở bán
        </label>
        {error && <p role="alert" className="text-sm text-amber-200">{error}</p>}
        <div className="flex flex-wrap justify-end gap-2">
          <button type="button" disabled={busy} className="button button-secondary" onClick={() => setEditing(null)}>Hủy</button>
          <button className="button" disabled={busy}>{busy ? "Đang lưu…" : "Lưu gói"}</button>
        </div>
      </form>
    </AdminDialog>}
    {confirmation}
  </>;
}
