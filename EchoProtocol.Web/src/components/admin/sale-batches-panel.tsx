"use client";

import { RecordCell, RecordTable } from "@/components/ui/record-table";
import { Pagination } from "@/components/ui/pagination";
import { StatusBadge } from "@/components/ui/status-badge";

import { useState, type FormEvent } from "react";
import { useRouter } from "next/navigation";
import type { EconomyData } from "@/lib/types/operations";
import { formatAdminDate, formatNumber, queryString } from "@/lib/utils/format";
import { VietnamDateTimeFields } from "@/components/ui/vietnam-date-time-fields";
import { vietnamDateTimeValue, vietnamMinuteUtc } from "@/lib/utils/vietnam-time";
import { AdminDialog } from "@/components/ui/admin-dialog";
import { Panel } from "@/components/ui/panel";

const percent = new Intl.NumberFormat("vi-VN", { style: "percent", maximumFractionDigits: 1 });

export function SaleBatchesPanel({ data }: { data: EconomyData }) {
  const { items, saleBatches: batches = [], batchPage = 1, batchPages = 1 } = data;
  const filter = data.batchItemId ?? "";
  const path = "/admin/economy";
  const router = useRouter();
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  const [scheduleError, setScheduleError] = useState("");
  const [editing, setEditing] = useState<"new" | string>();
  const ending = batches.find(batch => batch.id === editing);
  const itemName = (id: string) => items.find(item => item.itemId === id)?.itemName ?? "Vật phẩm chưa xác định";
  function close() { setEditing(undefined); setScheduleError(""); }
  const eligible = items.filter((item) => item.category === "CHARACTER_OUTFIT" || item.category === "PET_SKIN");
  function selectItem(batchItemId: string) {
    router.replace(path + queryString({ tab: "items", batchItemId }), { scroll: false });
  }

  async function create(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy) return;
    const form = event.currentTarget;
    const fields = new FormData(form);
    const itemId = String(fields.get("itemId") ?? "");
    const startsAtUtc = vietnamMinuteUtc(vietnamDateTimeValue(fields, "starts"));
    const endsAtUtc = vietnamMinuteUtc(vietnamDateTimeValue(fields, "ends"));
    if (!itemId || !startsAtUtc || !endsAtUtc || endsAtUtc <= startsAtUtc) {
      setScheduleError("Giờ kết thúc phải sau giờ bắt đầu.");
      return;
    }
    setScheduleError("");
    const auditReason = String(fields.get("auditReason") ?? "").trim() || null;
    setBusy(true);
    setMessage("");
    try {
      const response = await fetch("/api/bff/admin/economy/sale-batches", {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ itemId, quantity: Number(fields.get("quantity")), startsAtUtc, endsAtUtc,
          returnToRegularSale: fields.get("after") === "regular", auditReason }),
      });
      const payload = await response.json();
      if (!response.ok || !payload.success) throw new Error("Không tạo được đợt bán.");
      close();
      if (filter !== itemId || batchPage !== 1) selectItem(itemId);
      setMessage("Đã lưu đợt bán. Cửa hàng sẽ áp dụng theo thời gian đã chọn.");
      router.refresh();
    } catch (error) {
      setMessage(error instanceof Error ? error.message : "Không kết nối được máy chủ.");
    } finally { setBusy(false); }
  }

  async function end(event: FormEvent<HTMLFormElement>, batchId: string) {
    event.preventDefault();
    if (busy) return;
    const fields = new FormData(event.currentTarget);
    const returnToRegularSale = fields.get("after") === "regular";
    const auditReason = String(fields.get("auditReason") ?? "").trim() || null;
    setBusy(true);
    setMessage("");
    try {
      const response = await fetch("/api/bff/admin/economy/sale-batches/" + batchId + "/end", {
        method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ returnToRegularSale, auditReason }),
      });
      const payload = await response.json();
      if (!response.ok || !payload.success) throw new Error("Không kết thúc được đợt bán.");
      close();
      setMessage("Đã kết thúc đợt bán.");
      router.refresh();
    } catch (error) {
      setMessage(error instanceof Error ? error.message : "Không kết nối được máy chủ.");
    } finally { setBusy(false); }
  }

  return <Panel>
    <div className="mb-3 flex flex-wrap items-center justify-between gap-2">
      <h2 className="admin-section-title">Đợt bán giới hạn</h2>
      <button type="button" className="button" disabled={!eligible.length} onClick={() => { setMessage(""); setEditing("new"); }}>Tạo đợt bán</button>
    </div>
    {message && !editing && <p className="mb-3 text-sm" role="status">{message}</p>}
    {(batches.length > 0 || filter) && <label className="admin-field mb-3 max-w-sm">Vật phẩm<select className="input" value={filter} onChange={event => selectItem(event.target.value)}>
      <option value="">Tất cả</option>
      {eligible.map(item => <option key={item.itemId} value={item.itemId}>{item.itemName}</option>)}
    </select></label>}
    {batches.length ? <RecordTable label="Đợt bán giới hạn" headings={["Vật phẩm", "Đã bán / Tổng suất", "Credits đã thu", "Bắt đầu", "Kết thúc", "Trạng thái", "Thao tác"]}>
      {batches.map(batch => <tr role="row" key={batch.id}>
        <RecordCell label="Vật phẩm">{itemName(batch.shopItemId)}</RecordCell>
        <RecordCell label="Đã bán / Tổng suất">
          <span className="tabular-nums">{formatNumber(batch.soldCount)} / {formatNumber(batch.quantity)}</span>
          <small className="muted block">{percent.format(batch.soldCount / batch.quantity)} đã bán</small>
        </RecordCell>
        <RecordCell label="Credits đã thu">
          <span className="tabular-nums">{formatNumber(batch.creditsCollected)}</span>
          {batch.purchases != null && <small className="muted block">{formatNumber(batch.purchases)} giao dịch</small>}
        </RecordCell>
        <RecordCell label="Bắt đầu">{formatAdminDate(batch.startsAtUtc)}</RecordCell>
        <RecordCell label="Kết thúc">{formatAdminDate(batch.endedEarlyAtUtc ?? batch.endsAtUtc)}
          {batch.endedEarlyAtUtc && <small className="block muted">Kết thúc sớm</small>}</RecordCell>
        <RecordCell label="Trạng thái"><StatusBadge status={batch.state} /></RecordCell>
        <RecordCell label="Thao tác">{batch.state === "ENDED" ? (batch.returnToRegularSale ? "Trở lại bán thường" : "Đóng bán") :
          <button type="button" className="admin-link" onClick={() => { setMessage(""); setEditing(batch.id); }}>Kết thúc sớm</button>}</RecordCell>
      </tr>)}
    </RecordTable> : <p className="muted">Chưa có đợt bán phù hợp.</p>}
    <Pagination pathname={path} page={batchPage} totalPages={batchPages} params={{ tab: "items", batchItemId: filter }} />
    {editing === "new" && <AdminDialog title="Tạo đợt bán giới hạn" busy={busy} onDismiss={close}>
    <form className="grid gap-3 sm:grid-cols-2" aria-label="Tạo đợt bán giới hạn" onSubmit={create}>
      <label className="admin-field">Mặt hàng<select className="input" name="itemId" defaultValue="" required>
        <option value="">Chọn trang phục hoặc ngoại hình</option>
        {eligible.map((item) => <option key={item.itemId} value={item.itemId}>{item.itemName}</option>)}
      </select></label>
      <label className="admin-field">Tổng suất<input className="input" name="quantity" type="number" min={1} max={100000} required /></label>
      <VietnamDateTimeFields name="starts" label="Bắt đầu (giờ Việt Nam)" required />
      <VietnamDateTimeFields name="ends" label="Kết thúc (giờ Việt Nam)" error={scheduleError} required />
      <label className="admin-field">Khi đợt kết thúc<select className="input" name="after">
        <option value="close">Đóng bán</option><option value="regular">Trở lại bán thường</option>
      </select></label>
      <label className="admin-field sm:col-span-2">Lý do (không bắt buộc)<textarea className="input" name="auditReason" maxLength={500} rows={2} /></label>
      <div className="flex flex-wrap gap-2 sm:col-span-2">
        <button className="button" disabled={busy}>Tạo đợt bán</button>
        <button type="button" className="button button-secondary" onClick={close} disabled={busy}>Hủy</button>
      </div>
    </form>
      {message && <p role="status" className="mt-3 text-sm">{message}</p>}
    </AdminDialog>}
    {ending && <AdminDialog title={"Kết thúc sớm · " + itemName(ending.shopItemId)} busy={busy} onDismiss={close}>
      <form className="grid gap-3" onSubmit={event => end(event, ending.id)}>
        <p className="muted text-sm">Người chơi giữ các vật phẩm đã mua trong đợt này.</p>
        <label className="admin-field">Sau khi kết thúc<select className="input" name="after" defaultValue={ending.returnToRegularSale ? "regular" : "close"}>
          <option value="close">Đóng bán</option><option value="regular">Trở lại bán thường</option>
        </select></label>
        <label className="admin-field">Lý do (không bắt buộc)<textarea className="input" name="auditReason" maxLength={500} rows={2} /></label>
        <div className="flex flex-wrap gap-2">
          <button className="button" disabled={busy}>Xác nhận kết thúc</button>
          <button type="button" className="button button-secondary" onClick={close} disabled={busy}>Hủy</button>
        </div>
      </form>
      {message && <p role="status" className="mt-3 text-sm">{message}</p>}
    </AdminDialog>}
  </Panel>;
}
