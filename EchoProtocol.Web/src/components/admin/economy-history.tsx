"use client";

import { useState, type FormEvent } from "react";
import { useRouter } from "next/navigation";
import { AdminDialog } from "@/components/ui/admin-dialog";
import { Panel } from "@/components/ui/panel";
import { RecordCell, RecordTable } from "@/components/ui/record-table";
import { StatusBadge } from "@/components/ui/status-badge";
import { formatAdminDate, formatNumber } from "@/lib/utils/format";
import type { EconomyData } from "@/lib/types/operations";
import { TableFilterPopover } from "./table-filter-popover";
import { useAdminConfirmation } from "./confirm-admin-action";

type Proposal = EconomyData["proposals"][number];
type Availability = NonNullable<EconomyData["availabilityHistory"]>[number];
type Entry = { kind: "price"; data: Proposal } | { kind: "availability"; data: Availability };

const labels: Record<string, string> = {
  SHOP_CREATE: "Thêm vật phẩm", SHOP_EDIT: "Sửa thông tin", SHOP_LIST: "Mở bán", SHOP_UNLIST: "Ngừng bán", SHOP_SCHEDULE: "Đổi lịch bán", SHOP_TOOL_RENTAL: "Cập nhật gói 24 giờ",
};
const itemId = (entry: Entry) => entry.kind === "price" ? entry.data.itemId : entry.data.targetId;
const timestamp = (entry: Entry) => entry.kind === "price" ? entry.data.reviewedAtUtc ?? entry.data.proposedAtUtc : entry.data.createdAtUtc;
const actionType = (entry: Entry) => entry.kind === "price" ? "PRICE" : entry.data.action;
const actionName = (entry: Entry) => entry.kind === "price"
  ? entry.data.previousPrice === entry.data.proposedPrice ? "Cấp mua" : entry.data.previousRequiredLevel !== entry.data.proposedRequiredLevel ? "Giá và cấp mua" : "Giá"
  : labels[entry.data.action] ?? "Thay đổi bán hàng";
const actorId = (entry: Entry) => entry.kind === "price" ? entry.data.reviewedByUserId ?? entry.data.proposedByUserId : entry.data.adminUserId;
const priceStatuses: Record<string, string> = { PENDING: "Chờ duyệt", APPROVED: "Đã duyệt", REJECTED: "Đã từ chối" };
const pageSize = 12;

export function EconomyHistory({ data, actorNames }: { data: EconomyData; actorNames: Record<string, string> }) {
  const router = useRouter();
  const { confirm, confirmation } = useAdminConfirmation();
  const [search, setSearch] = useState("");
  const [action, setAction] = useState("");
  const [status, setStatus] = useState("");
  const [page, setPage] = useState(1);
  const [selection, setSelection] = useState<string>();
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  const items = new Map(data.items.map(item => [item.itemId, item]));
  const name = (id: string) => items.get(id)?.itemName ?? "Vật phẩm chưa xác định";
  const actor = (id?: string | null) => (id && actorNames[id]) || "Chưa xác định";
  const entries: Entry[] = [
    ...data.proposals.map(proposal => ({ kind: "price" as const, data: proposal })),
    ...(data.availabilityHistory ?? []).map(event => ({ kind: "availability" as const, data: event })),
  ];
  const query = search.trim().toLocaleLowerCase("vi");
  const filtered = entries.filter(entry => (!action || actionType(entry) === action)
    && (!status || (entry.kind === "price" && entry.data.status === status))
    && (!query || [name(itemId(entry)), actor(actorId(entry))].some(value => value.toLocaleLowerCase("vi").includes(query))))
    .sort((a, b) => Number(b.kind === "price" && b.data.status === "PENDING") - Number(a.kind === "price" && a.data.status === "PENDING")
      || Date.parse(timestamp(b)) - Date.parse(timestamp(a)));
  const totalPages = Math.max(1, Math.ceil(filtered.length / pageSize));
  const currentPage = Math.min(page, totalPages);
  const selected = entries.find(entry => entry.data.id === selection);
  const proposal = selected?.kind === "price" ? selected.data : null;
  const item = selected && items.get(itemId(selected));
  const stale = proposal?.status === "PENDING" && item && (item.price !== proposal.previousPrice
    || (proposal.previousRequiredLevel != null && item.requiredLevel !== proposal.previousRequiredLevel));

  async function review(event: FormEvent<HTMLFormElement>, entry: Proposal) {
    event.preventDefault();
    const approve = (event.nativeEvent as SubmitEvent).submitter?.getAttribute("value") === "approve";
    const reason = String(new FormData(event.currentTarget).get("reason") ?? "").trim();
    if (busy || reason.length < 10 || (approve && stale)) return;
    if (!await confirm(approve ? "Duyệt giá" : "Từ chối đề xuất", name(entry.itemId),
      approve ? "Áp dụng giá và cấp mua trong đề xuất." : "Đóng đề xuất đang chờ.", reason)) return;
    setBusy(true);
    setMessage("");
    try {
      const response = await fetch("/api/bff/admin/economy/prices/" + entry.id + "/review", {
        method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ approve, reason }),
      });
      const payload = await response.json();
      if (!response.ok || !payload.success) throw new Error("Không xử lý được đề xuất. Tải lại để kiểm tra trạng thái mới nhất.");
      setMessage("Đã ghi nhận quyết định.");
      setSelection(undefined);
      router.refresh();
    } catch (error) {
      setMessage(error instanceof Error ? error.message : "Không kết nối được máy chủ.");
    } finally { setBusy(false); }
  }

  function actionFilter() {
    return <label className="admin-field">Loại thay đổi<select className="input" value={action} onChange={event => { setAction(event.target.value); setPage(1); }}>
      <option value="">Tất cả</option><option value="PRICE">Giá và cấp mua</option>
      {Object.entries(labels).map(([key, value]) => <option key={key} value={key}>{value}</option>)}
    </select></label>;
  }

  function statusFilter() {
    return <label className="admin-field">Trạng thái<select className="input" value={status} onChange={event => { setStatus(event.target.value); setPage(1); }}>
      <option value="">Tất cả</option>
      {Object.entries(priceStatuses).map(([key, label]) => <option key={key} value={key}>{label}</option>)}
    </select></label>;
  }

  return <Panel>
    <h2 className="admin-section-title">Lịch sử thay đổi</h2>
    <p className="muted mb-3 mt-1 text-sm">Tối đa 100 đề xuất giá và 30 thay đổi bán hàng gần đây.</p>
    <div className="mb-4 grid gap-3 sm:grid-cols-3">
      <label className="admin-field">Vật phẩm hoặc người thực hiện<input className="input" type="search" value={search}
        onChange={event => { setSearch(event.target.value); setPage(1); }} /></label>
      <div className="grid gap-3 md:hidden sm:col-span-2 sm:grid-cols-2">
        {actionFilter()}
        {statusFilter()}
      </div>
    </div>
    {message && !selected && <p className="mb-3 text-sm" role="status">{message}</p>}
    <RecordTable label="Lịch sử thay đổi" headings={["Vật phẩm", "Loại thay đổi", "Trước → Sau", "Người thực hiện", "Thời gian", "Trạng thái", "Chi tiết"]}
      headingControls={{
        "Loại thay đổi": <TableFilterPopover id="economy-history-action" label="Loại thay đổi" active={Boolean(action)}>{actionFilter()}</TableFilterPopover>,
        "Trạng thái": <TableFilterPopover id="economy-history-status" label="Trạng thái" active={Boolean(status)}>{statusFilter()}</TableFilterPopover>,
      }}>
      {filtered.slice((currentPage - 1) * pageSize, currentPage * pageSize).map(entry => <tr role="row" key={entry.data.id}>
        <RecordCell label="Vật phẩm">{name(itemId(entry))}</RecordCell>
        <RecordCell label="Loại thay đổi">{actionName(entry)}</RecordCell>
        <RecordCell label="Trước → Sau">{entry.kind === "price" ? <>
          {entry.data.previousPrice !== entry.data.proposedPrice && <div>{formatNumber(entry.data.previousPrice)} → {formatNumber(entry.data.proposedPrice)} Credits</div>}
          {entry.data.proposedRequiredLevel != null && entry.data.previousRequiredLevel !== entry.data.proposedRequiredLevel &&
            <div>Cấp {entry.data.previousRequiredLevel ?? "—"} → {entry.data.proposedRequiredLevel}</div>}
        </> : "—"}</RecordCell>
        <RecordCell label="Người thực hiện">{actor(actorId(entry))}</RecordCell>
        <RecordCell label="Thời gian">{formatAdminDate(timestamp(entry))}</RecordCell>
        <RecordCell label="Trạng thái">{entry.kind === "price" ? <StatusBadge status={entry.data.status} label={priceStatuses[entry.data.status] ?? "Chưa xác định"} /> : "—"}</RecordCell>
        <RecordCell label="Chi tiết"><button type="button" className="admin-link" onClick={() => { setSelection(entry.data.id); setMessage(""); }}>Xem chi tiết</button></RecordCell>
      </tr>)}
      {filtered.length === 0 && <tr role="row"><td role="cell" colSpan={7} className="muted">Chưa có thay đổi phù hợp.</td></tr>}
    </RecordTable>
    {totalPages > 1 && <nav className="mt-4 flex flex-wrap items-center gap-2" aria-label="Phân trang lịch sử">
      <button type="button" className="button button-secondary" disabled={currentPage === 1} onClick={() => setPage(currentPage - 1)}>Trang trước</button>
      <span className="muted text-sm">Trang {currentPage} / {totalPages}</span>
      <button type="button" className="button button-secondary" disabled={currentPage === totalPages} onClick={() => setPage(currentPage + 1)}>Trang sau</button>
    </nav>}
    {selected && <AdminDialog title={actionName(selected) + " · " + name(itemId(selected))} busy={busy} onDismiss={() => { setSelection(undefined); setMessage(""); }}>
      <div className="grid gap-2 text-sm">
        {proposal ? <>
          <p><StatusBadge status={proposal.status} label={priceStatuses[proposal.status] ?? "Chưa xác định"} /></p>
          <p>Giá · {formatNumber(proposal.previousPrice)} → {formatNumber(proposal.proposedPrice)} Credits</p>
          {proposal.proposedRequiredLevel != null && <p>Cấp mua · {proposal.previousRequiredLevel ?? "—"} → {proposal.proposedRequiredLevel}</p>}
          <p>Lý do · {proposal.reason}</p>
          <p>Người gửi · {actor(proposal.proposedByUserId)} · {formatAdminDate(proposal.proposedAtUtc)}</p>
          {proposal.reviewedAtUtc && <p>Người xử lý · {actor(proposal.reviewedByUserId)} · {formatAdminDate(proposal.reviewedAtUtc)}</p>}
          {proposal.reviewReason && <p>Lý do xử lý · {proposal.reviewReason}</p>}
          {stale && <p className="text-amber-200">Vật phẩm đã thay đổi. Cần gửi lại đề xuất để áp dụng giá.</p>}
          {proposal.status === "PENDING" && <form className="grid gap-2" onSubmit={event => review(event, proposal)}>
            <label className="admin-field">Lý do xử lý<textarea className="input" name="reason" required minLength={10} maxLength={500} /></label>
            <div className="flex flex-wrap gap-2">
              <button className="button" type="submit" value="approve" disabled={busy || !!stale}>Duyệt giá</button>
              <button className="button button-secondary" type="submit" value="reject" disabled={busy}>Từ chối</button>
            </div>
          </form>}
        </> : <><p>Lý do · {selected.data.reason}</p>
          <p>Người thực hiện · {actor(actorId(selected))} · {formatAdminDate(timestamp(selected))}</p>
        </>}
        <details className="muted">
          <summary>Mã tra cứu</summary>
          <p className="break-all">Bản ghi · {selected.data.id}</p>
          <p className="break-all">Vật phẩm · {itemId(selected)}</p>
          <p className="break-all">Người thực hiện · {actorId(selected) ?? "—"}</p>
          {proposal && <p className="break-all">Người gửi · {proposal.proposedByUserId}</p>}
        </details>
        {message && <p role="status">{message}</p>}
      </div>
    </AdminDialog>}
    {confirmation}
  </Panel>;
}
