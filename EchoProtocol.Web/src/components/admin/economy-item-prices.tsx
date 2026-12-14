"use client";

import { useState, type FormEvent } from "react";
import { useRouter } from "next/navigation";
import { Panel } from "@/components/ui/panel";
import { RecordCell, RecordTable } from "@/components/ui/record-table";
import { AdminDialog } from "@/components/ui/admin-dialog";
import { ShopItemImage } from "@/components/ui/shop-item-image";
import { VietnamDateTimeFields } from "@/components/ui/vietnam-date-time-fields";
import { scheduledVietnamUtc, vietnamDateTimeInput, vietnamDateTimeValue } from "@/lib/utils/vietnam-time";
import { formatNumber } from "@/lib/utils/format";
import { shopItemLabel } from "@/lib/utils/game-labels";
import type { EconomyData } from "@/lib/types/operations";
import { ShopImageEditor } from "./shop-image-editor";
import { useAdminConfirmation } from "./confirm-admin-action";
import { economyCategories } from "./economy-labels";

type Item = EconomyData["items"][number];
const percent = new Intl.NumberFormat("vi-VN", { style: "percent", maximumFractionDigits: 1 });

type Template = NonNullable<EconomyData["availableItems"]>[number];

export function EconomyItemPrices({ items, available = [], usage }: { items: Item[]; available?: Template[]; usage?: EconomyData["itemUsage"] }) {
  const [category, setCategory] = useState("");
  const [search, setSearch] = useState("");
  const [listing, setListing] = useState<Item | "new">();
  const [selected, setSelected] = useState<string>();
  const [message, setMessage] = useState("");
  const selectedItem = items.find(item => item.itemId === selected);
  const query = search.trim().toLocaleLowerCase("vi");
  const visible = items.filter(item => (!category || item.category === category)
    && [item.itemName, shopItemLabel(item.itemId, item.itemName)].some(name => name.toLocaleLowerCase("vi").includes(query)));

  return <Panel>
    <div className="mb-3 flex flex-wrap items-center justify-between gap-2">
      <h2 className="admin-section-title">Giá vật phẩm</h2>
      <button className="button button-secondary" onClick={() => setListing("new")}>Thêm vật phẩm</button>
    </div>
    {listing && <ListingDialog item={listing === "new" ? undefined : listing} available={available}
      close={() => setListing(undefined)} onSaved={setMessage} />}
    <div className="mb-4 grid max-w-xl gap-3 sm:grid-cols-2">
      <label className="admin-field">Tìm vật phẩm<input type="search" className="input" value={search}
        onChange={event => setSearch(event.target.value)} /></label>
      <label className="admin-field">Danh mục<select className="input" value={category} onChange={event => setCategory(event.target.value)}>
        <option value="">Tất cả</option>
        {Object.entries(economyCategories).filter(([key]) => items.some(item => item.category === key))
          .map(([key, name]) => <option key={key} value={key}>{name}</option>)}
      </select></label>
    </div>
    {message && <p role="status" className="mb-3 text-sm">{message}</p>}
    {visible.length ? <RecordTable label="Giá vật phẩm" headings={["Vật phẩm", "Giá (Credits)", "Cấp mua",
      ...(usage ? ["Có quyền dùng", "Đang trang bị", "Tỷ lệ trang bị"] : []), "Thao tác"]}>
      {visible.map(item => {
        const holders = usage?.[item.itemId]?.holders ?? 0;
        const equipped = usage?.[item.itemId]?.equipped ?? 0;
        return <tr role="row" key={item.itemId}>
          <RecordCell label="Vật phẩm"><div className="flex items-center gap-2">
            <ShopItemImage itemId={item.itemId} name={shopItemLabel(item.itemId, item.itemName)} />
            <div className="min-w-0"><strong>{shopItemLabel(item.itemId, item.itemName)}</strong>
              <small className="muted block">{economyCategories[item.category] ?? "Danh mục khác"}{!item.isActive && " · Ngừng bán"}</small>
            </div>
          </div></RecordCell>
          <RecordCell label="Giá (Credits)">{formatNumber(item.price)}</RecordCell>
          <RecordCell label="Cấp mua">{item.requiredLevel}</RecordCell>
          {usage && <>
            <RecordCell label="Có quyền dùng">{formatNumber(holders)}</RecordCell>
            <RecordCell label="Đang trang bị">{formatNumber(equipped)}</RecordCell>
            <RecordCell label="Tỷ lệ trang bị">{holders > 0 ? percent.format(equipped / holders) : "—"}</RecordCell>
          </>}
          <RecordCell label="Thao tác"><div className="flex flex-wrap gap-x-3 gap-y-1">
            <button type="button" className="admin-link" onClick={() => setListing(item)}>Thông tin</button>
            <button type="button" className="admin-link whitespace-nowrap" onClick={() => { setSelected(item.itemId); setMessage(""); }}>Chỉnh sửa</button>
          </div></RecordCell>
        </tr>;
      })}
    </RecordTable> : <p className="muted">Không có vật phẩm phù hợp.</p>}
    {usage && visible.length > 0 && <details className="muted mt-3 text-sm">
      <summary className="cursor-pointer">Cách tính tỷ lệ trang bị</summary>
      <p className="mt-1">Số người đã lưu món trong trang bị chia cho số người có quyền dùng món.
        Quyền dùng gồm sở hữu vĩnh viễn và thuê còn hạn. Mỗi tài khoản người chơi tính một lần cho mỗi món.</p>
    </details>}
    {selectedItem && <ItemEditor key={selectedItem.itemId} item={selectedItem} close={() => setSelected(undefined)} onSaved={setMessage} />}
  </Panel>;
}

async function saveItem(path: string, body: object) {
  const response = await fetch("/api/bff/admin/economy/" + path, {
    method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body),
  });
  const result = await response.json();
  if (!response.ok || !result.success) throw new Error("Không lưu được thay đổi. Tải lại nếu vật phẩm vừa được cập nhật.");
}

function ListingDialog({ item, available, close, onSaved }: {
  item?: Item; available: Template[]; close: () => void; onSaved: (message: string) => void;
}) {
  const router = useRouter();
  const { confirm, confirmation } = useAdminConfirmation();
  const [id, setId] = useState(available[0]?.itemId);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const current = item ?? available.find(entry => entry.itemId === id);
  const title = item ? "Sửa thông tin" : "Thêm vật phẩm";

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!current || busy) return;
    const fields = new FormData(event.currentTarget);
    const value = (name: string) => String(fields.get(name) ?? "").trim();
    const listing = { itemName: value("itemName"), description: value("description"), reason: value("reason") };
    if (!listing.itemName || !listing.description || listing.reason.length < 10) {
      setError("Nhập tên, mô tả và lý do từ 10 ký tự.");
      return;
    }
    const price = Number(value("price"));
    const isActive = fields.has("isActive");
    const impact = item ? item.itemName + " → " + listing.itemName : formatNumber(price) + " Credits · " + (isActive ? "Mở bán" : "Chưa mở bán");
    if (!await confirm(title, current.itemName, impact, listing.reason)) return;
    setBusy(true);
    try {
      if (item) await saveItem("items/" + item.itemId + "/details", { listing, expectedUpdatedAtUtc: item.updatedAtUtc });
      else await saveItem("items", { itemId: current.itemId, price, isActive, listing });
      onSaved(item ? "Đã cập nhật thông tin." : "Đã thêm vật phẩm.");
      close();
      router.refresh();
    } catch (error) {
      setError(error instanceof Error ? error.message : "Không kết nối được máy chủ.");
    } finally { setBusy(false); }
  }

  return <AdminDialog title={title} busy={busy} onDismiss={close}>
    {!current ? <p>Tất cả vật phẩm của bản game này đã có trong danh mục.</p> :
      <form onSubmit={save} className="grid gap-3">
        {!item && <label className="admin-field">Vật phẩm trong game
          <select className="input" value={id} onChange={event => setId(event.target.value)}>
            {available.map(entry => <option key={entry.itemId} value={entry.itemId}>{entry.itemName}</option>)}
          </select>
        </label>}
        <fieldset key={current.itemId} className="grid min-w-0 gap-3">
          <div className="flex items-center gap-2 text-sm">
            <ShopItemImage itemId={current.itemId} name={current.itemName} />
            <span className="break-all">{economyCategories[current.category] ?? current.category} · {current.itemId}</span>
          </div>
          <label className="admin-field">Tên vật phẩm<input className="input" name="itemName" required maxLength={100} defaultValue={current.itemName} /></label>
          <label className="admin-field">Mô tả<textarea className="input" name="description" required maxLength={1000} defaultValue={current.description} /></label>
          {!item && <>
            <label className="admin-field">Giá (Credits)<input className="input" type="number" name="price" required min={0} max={1000000} defaultValue={current.price} /></label>
            <label><input type="checkbox" name="isActive" /> Mở bán ngay</label>
          </>}
          <label className="admin-field">Lý do thay đổi<textarea className="input" name="reason" required minLength={10} maxLength={500} /></label>
        </fieldset>
        {error && <p role="alert">{error}</p>}
        <button className="button" disabled={busy}>Lưu vật phẩm</button>
      </form>}
    {confirmation}
  </AdminDialog>;
}

function ItemEditor({ item, close, onSaved }: { item: Item; close: () => void; onSaved: (message: string) => void }) {
  const router = useRouter();
  const { confirm, confirmation } = useAdminConfirmation();
  const [price, setPrice] = useState("");
  const [level, setLevel] = useState("");
  const [reason, setReason] = useState("");
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  const [scheduleError, setScheduleError] = useState("");
  const nextPrice = price === "" ? item.price : Number(price);
  const nextLevel = level === "" ? item.requiredLevel : Number(level);
  const maxLevel = item.category === "TEAM_TOOL" && !["12000000-0000-0000-0000-000000000006", "12000000-0000-0000-0000-000000000001"].includes(item.itemId) ? 1 : 12;
  const changes = nextPrice !== item.price || nextLevel !== item.requiredLevel;
  const validReason = reason.trim().length >= 10;

  async function send(path: string, body: object, success: string, dismiss = false) {
    setBusy(true);
    setMessage("");
    try {
      await saveItem(path, body);
      if (dismiss) { onSaved(success); close(); }
      else { setMessage(success); setReason(""); }
      router.refresh();
    } catch (error) {
      setMessage(error instanceof Error ? error.message : "Không kết nối được máy chủ.");
    } finally { setBusy(false); }
  }

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!changes || !validReason || busy) return;
    const impact = "Giá " + item.price + " → " + nextPrice + " Credits · Cấp " + item.requiredLevel + " → " + nextLevel;
    if (!await confirm("Áp dụng giá và cấp mua", shopItemLabel(item.itemId, item.itemName), impact, reason.trim())) return;
    await send("prices/apply", { itemId: item.itemId, price: nextPrice, requiredLevel: nextLevel,
      expectedPrice: item.price, expectedRequiredLevel: item.requiredLevel, reason: reason.trim() }, "Đã lưu giá và cấp mua.", true);
  }

  async function availability(form?: HTMLFormElement) {
    if (!validReason || busy) return;
    const fields = form ? new FormData(form) : null;
    const start = fields ? vietnamDateTimeValue(fields, "saleStart") : "";
    const end = fields ? vietnamDateTimeValue(fields, "saleEnd") : "";
    const saleStartsAtUtc = scheduledVietnamUtc(start, item.saleStartsAtUtc);
    const saleEndsAtUtc = scheduledVietnamUtc(end, item.saleEndsAtUtc);
    if ((start && !saleStartsAtUtc) || (end && !saleEndsAtUtc) ||
        (saleStartsAtUtc && saleEndsAtUtc && Date.parse(saleStartsAtUtc) >= Date.parse(saleEndsAtUtc))) {
      setScheduleError("Chọn ngày hợp lệ và giờ kết thúc sau giờ mở bán.");
      return;
    }
    setScheduleError("");
    const isActive = fields ? item.isActive : !item.isActive;
    const action = fields ? "Lưu lịch bán" : isActive ? "Mở bán" : "Ngừng bán";
    if (!await confirm(action, shopItemLabel(item.itemId, item.itemName), "Quyền sở hữu đã có vẫn được giữ.", reason.trim())) return;
    await send("items/" + item.itemId + "/availability", { isActive, expectedUpdatedAtUtc: item.updatedAtUtc,
      reason: reason.trim(), updateSchedule: Boolean(fields), saleStartsAtUtc, saleEndsAtUtc }, "Đã " + action.toLocaleLowerCase("vi") + ".");
  }

  return <AdminDialog title={"Chỉnh sửa · " + shopItemLabel(item.itemId, item.itemName)} busy={busy} onDismiss={close}>
    <p className="muted mb-3 text-sm">Hiện tại · {formatNumber(item.price)} Credits · Cấp {item.requiredLevel}</p>
    <form className="grid gap-3 sm:grid-cols-2" onSubmit={save}>
      <label className="admin-field">Giá mới (Credits)<input className="input" type="number" min={0} max={1000000}
        value={price} placeholder={String(item.price)} onChange={event => setPrice(event.target.value)} /></label>
      <label className="admin-field">Cấp mua mới<input className="input" type="number" min={1} max={maxLevel}
        value={level} placeholder={String(item.requiredLevel)} onChange={event => setLevel(event.target.value)} /></label>
      <p className="muted text-sm sm:col-span-2">{changes ? "Sau khi lưu · " + formatNumber(nextPrice) + " Credits · Cấp " + nextLevel
        : "Để trống trường muốn giữ nguyên."}</p>
      <label className="admin-field sm:col-span-2">Lý do thay đổi<textarea className="input" required minLength={10} maxLength={500}
        value={reason} onChange={event => setReason(event.target.value)} /></label>
      <div className="flex flex-wrap gap-2 sm:col-span-2">
        <button className="button" disabled={!changes || !validReason || busy}>Lưu thay đổi</button>
        <button type="button" className="button button-secondary" disabled={busy} onClick={close}>Hủy</button>
      </div>
      <details className="sm:col-span-2 border-t border-[var(--line)] pt-3">
        <summary className="font-semibold">Trạng thái và lịch bán</summary>
        <div key={item.updatedAtUtc} className="mt-3 grid gap-3 sm:grid-cols-2">
          <VietnamDateTimeFields name="saleStart" label="Mở bán (giờ Việt Nam)" value={vietnamDateTimeInput(item.saleStartsAtUtc)} />
          <VietnamDateTimeFields name="saleEnd" label="Kết thúc (giờ Việt Nam)" value={vietnamDateTimeInput(item.saleEndsAtUtc)} error={scheduleError} />
          <div className="flex flex-wrap gap-2 sm:col-span-2">
            <button type="button" className="button button-secondary" disabled={!validReason || busy}
              onClick={event => { if (event.currentTarget.form) void availability(event.currentTarget.form); }}>Lưu lịch bán</button>
            <button type="button" className="button button-secondary" disabled={!validReason || busy}
              onClick={() => void availability()}>{item.isActive ? "Ngừng bán" : "Mở bán"}</button>
          </div>
        </div>
      </details>
      {message && <p role="status" className="text-sm sm:col-span-2">{message}</p>}
    </form>
    <ShopImageEditor itemId={item.itemId} name={shopItemLabel(item.itemId, item.itemName)} />
    {confirmation}
  </AdminDialog>;
}
