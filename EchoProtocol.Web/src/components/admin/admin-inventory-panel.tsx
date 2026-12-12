"use client";

import Link from "next/link";
import { ShopItemImage } from "@/components/ui/shop-item-image";
import { useRef, useState, type FormEvent } from "react";
import { useRouter } from "next/navigation";
import { AdminDialog } from "@/components/ui/admin-dialog";
import { Panel } from "@/components/ui/panel";
import { catalogCategories, inventorySources, type AdminInventory, type InventoryItem } from "@/lib/types/commerce";
import { formatAdminDate, formatMoney, formatNumber, queryString } from "@/lib/utils/format";
import { shopItemLabel } from "@/lib/utils/game-labels";

const filters = [
  { value: "", label: "Tất cả" },
  { value: "purchased", label: "Đã mua" },
  { value: "active", label: "Còn hiệu lực" },
  { value: "expired", label: "Hết hạn thuê" },
];

function isPurchased(item: InventoryItem) {
  return item.source === "PURCHASE" || item.source === "PAYMENT";
}

export function AdminInventoryPanel({ userId, recipient, data, from, filter, walletTransactionId, inventoryItemId }: {
  userId: string; recipient: string; data: AdminInventory; from: string; filter: string;
  walletTransactionId: string; inventoryItemId: string;
}) {
  const router = useRouter();
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  const [error, setError] = useState("");
  const [operation, setOperation] = useState<"grant" | "revoke" | null>(null);
  const [selected, setSelected] = useState("");
  const sending = useRef(false);
  const owned = new Set(data.holdings.filter((item) => item.isUsable !== false).map(({ itemId }) => itemId));
  const grantable = data.catalog.filter(item => !owned.has(item.itemId));
  const revocable = data.holdings.filter(item => item.source === "ADMIN_GRANT");
  const title = operation === "grant" ? "Cấp vật phẩm" : "Thu hồi vật phẩm";
  const fromReceipt = Boolean(walletTransactionId || inventoryItemId);
  const activeFilter = fromReceipt ? "" : filters.find(option => option.value === filter)?.value ?? "";
  const visibleItems = data.holdings.filter(item => {
    if (activeFilter === "purchased") return isPurchased(item);
    if (activeFilter === "active") return item.isUsable !== false;
    if (activeFilter === "expired") return item.expiresAtUtc != null && item.isUsable === false;
    return true;
  });
  const targetItem = fromReceipt ? data.holdings.find(item => walletTransactionId
    ? item.walletTransactionId === walletTransactionId
    : item.inventoryItemId === inventoryItemId) : undefined;

  function show(action: "grant" | "revoke") {
    setSelected("");
    setError("");
    setOperation(action);
  }

  async function change(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (sending.current || !operation || !selected) return;
    const fields = new FormData(event.currentTarget);
    const grant = operation === "grant";
    const reason = String(fields.get("reason") ?? "").trim();
    if (reason.length < 10 || reason.length > 500) {
      setError("Nhập lý do dài 10–500 ký tự.");
      return;
    }
    sending.current = true;
    setMessage("");
    setError("");
    setBusy(true);
    try {
      const response = await fetch(`/api/bff/admin/users/${userId}/inventory`, {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ itemId: selected, grant, reason }),
      });
      const payload = await response.json();
      if (!response.ok || !payload.success) {
        const knownErrors = [
          "Tài khoản đã sở hữu vật phẩm vĩnh viễn.", "Gói thuê của tài khoản vẫn còn hiệu lực.",
          "Tài khoản cần sở hữu nhân vật hoặc thú cưng gốc.", "Vật phẩm đang được giữ cho một đơn thanh toán.",
          "Chỉ có thể thu hồi vật phẩm do quản trị viên cấp.",
        ];
        setError(knownErrors.includes(payload.message) ? payload.message : "Không cập nhật được kho đồ. Hãy kiểm tra và thử lại.");
        return;
      }
      setOperation(null);
      setMessage(grant ? "Đã cấp quyền sở hữu vĩnh viễn." : "Đã thu hồi vật phẩm.");
      router.refresh();
    } catch {
      setError("Chưa xác nhận được kết quả. Hãy kiểm tra lại kho đồ.");
    } finally { sending.current = false; setBusy(false); }
  }
  return <Panel><div id="inventory">
    <div className="mb-4 flex flex-wrap items-center justify-between gap-3">
      <h2 className="admin-section-title">Kho đồ tài khoản</h2>
      <div className="flex flex-wrap gap-2">
        {grantable.length > 0 && <button className="button button-secondary" type="button" onClick={() => show("grant")}>Cấp vật phẩm</button>}
        {revocable.length > 0 && <button className="button button-secondary" type="button" onClick={() => show("revoke")}>Thu hồi vật phẩm</button>}
      </div>
    </div>
    <nav aria-label="Lọc kho đồ" className="mb-4 flex flex-wrap gap-2">
      {filters.map(({ value, label }) => <Link key={value}
        className="portal-nav-link text-sm" aria-current={value === activeFilter ? "page" : undefined}
        href={`/admin/users/${encodeURIComponent(userId)}` + queryString({ tab: "inventory", inventoryFilter: value, from })}>
        {label}
      </Link>)}
    </nav>
    {fromReceipt && !targetItem && <p id="inventory-item" className="muted mb-4 scroll-mt-24 text-sm">
      Vật phẩm của giao dịch này không còn trong kho hiện tại.
    </p>}
    {visibleItems.length === 0 ? <p className="muted text-sm">{activeFilter ? "Không có vật phẩm phù hợp." : "Chưa có vật phẩm."}</p>
      : <ul aria-label="Vật phẩm trong kho" className="divide-y divide-[var(--line)]">
        {visibleItems.map(item => {
          const focused = item === targetItem;
          const price = item.pricePaid != null ? formatNumber(item.pricePaid) + " Credits"
            : item.paymentAmount != null && item.paymentCurrency ? formatMoney(item.paymentAmount, item.paymentCurrency) : null;
          return <li key={item.inventoryItemId ?? item.itemId} id={focused ? "inventory-item" : undefined}
            className={`grid scroll-mt-24 gap-2 px-2 py-3 sm:grid-cols-[minmax(0,1fr)_auto] sm:gap-4 ${focused ? "rounded-md ring-1 ring-inset ring-[var(--signal)]" : ""}`}>
            <div className="flex min-w-0 items-start gap-3">
              <ShopItemImage itemId={item.itemId} name={shopItemLabel(item.itemId, item.itemName)} />
              <div className="min-w-0 break-words">
                <p className="font-semibold">{shopItemLabel(item.itemId, item.itemName)}</p>
                <p className="muted text-sm">{catalogCategories[item.category] ?? "Vật phẩm"}
                  {item.source && ` · ${inventorySources[item.source] ?? "Nguồn khác"}`} · {formatAdminDate(item.acquiredAtUtc)}</p>
                <p className="text-sm">{item.expiresAtUtc
                  ? (item.isUsable === false ? "Đã hết hạn thuê" : "Đang thuê · Hết hạn lúc") + " " + formatAdminDate(item.expiresAtUtc)
                  : "Sở hữu vĩnh viễn"}</p>
              </div>
            </div>
            <div className="flex flex-wrap items-baseline gap-x-3 gap-y-1 text-sm sm:block sm:text-right">
              {price != null ? <p className="font-semibold">Đã trả {price}</p>
                : isPurchased(item) && <p className="muted">Chưa ghi nhận giá mua</p>}
              {item.walletTransactionId && <Link className="admin-link block" href={`/admin/wallet-transactions/${item.walletTransactionId}`}>Xem giao dịch</Link>}
              {item.paymentOrderId && <Link className="admin-link block" href={`/admin/payments/${item.paymentOrderId}`}>Xem đơn thanh toán</Link>}
            </div>
          </li>;
        })}
      </ul>}
    {operation && <AdminDialog title={title} busy={busy} onDismiss={() => setOperation(null)}>
      <form onSubmit={change} className="grid gap-4">
        <p className="break-words text-sm">{recipient} · Kho đồ</p>
        <label className="admin-field">Vật phẩm
          <select className="input" required value={selected} disabled={busy} onChange={event => setSelected(event.target.value)}>
            <option value="">Chọn vật phẩm</option>
            {(operation === "grant" ? grantable : revocable).map(item => <option key={item.itemId} value={item.itemId}>{shopItemLabel(item.itemId, item.itemName)}</option>)}
          </select>
        </label>
        <p className="muted text-sm">{operation === "grant" ? "Cấp quyền sở hữu vĩnh viễn." : "Thu hồi quyền đã cấp và gỡ khỏi trang bị nếu đang dùng."}</p>
        <label className="admin-field">Lý do<input className="input" name="reason" required minLength={10} maxLength={500} disabled={busy} /></label>
        {error && <p role="alert" className="text-sm text-rose-300">{error}</p>}
        <div className="flex flex-wrap justify-end gap-2">
          <button className="button button-secondary" type="button" disabled={busy} onClick={() => setOperation(null)}>Hủy</button>
          <button className="button" disabled={busy}>{busy ? "Đang xác nhận…" : "Xác nhận"}</button>
        </div>
      </form>
    </AdminDialog>}
    {message && <p role="status" className="mt-3">{message}</p>}
    {!!data.history.length && <details className="mt-4">
      <summary>Lịch sử cấp và thu hồi</summary>
      <ul className="mt-2">{data.history.map((entry) => <li key={entry.id}>
        {formatAdminDate(entry.createdAtUtc)} · {entry.action === "INVENTORY_GRANT" ? "Cấp" : "Thu hồi"} {data.catalog.find((item) => item.itemId === entry.targetId)?.itemName ?? "Vật phẩm chưa xác định"} · {entry.reason}
      </li>)}</ul>
    </details>}
  </div></Panel>;
}
