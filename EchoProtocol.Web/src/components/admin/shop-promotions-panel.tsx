"use client";

import { useState } from "react";
import type { ShopPromotionConfig, ShopPromotionsData } from "@/lib/types/operations";
import { formatAdminDate, formatNumber } from "@/lib/utils/format";
import { Panel } from "@/components/ui/panel";
import { RecordCell } from "@/components/ui/record-table";
import { ShopItemImage } from "@/components/ui/shop-item-image";
import { StatusBadge } from "@/components/ui/status-badge";
import { DashboardRefresh } from "./dashboard-refresh";
import { TimedOfferEditor } from "./timed-offer-editor";
import { TimedOfferList } from "./timed-offer-list";

const states = { OPEN: "Đang diễn ra", UPCOMING: "Sắp diễn ra", ENDED: "Đã kết thúc", UNAVAILABLE: "Giá ưu đãi không còn hợp lệ", OFF_SALE: "Vật phẩm chưa mở bán hoặc đã ngừng bán" };
const percent = new Intl.NumberFormat("vi-VN", { style: "percent", maximumFractionDigits: 2 });
const createLabel = "Tạo ưu đãi";

function discountLabel(base: number, price: number) {
  return base > 0 && price >= 0 && price < base ? percent.format((base - price) / base) : "—";
}

export function PromotionsPanel({ data }: { data: ShopPromotionsData }) {
  const [editor, setEditor] = useState<ShopPromotionConfig | "new">();
  const [message, setMessage] = useState("");
  const eligible = data.items.filter(item => item.price > 0);
  function open(value: ShopPromotionConfig | "new") {
    setEditor(value);
    setMessage("");
  }

  return <Panel>
    <div className="mb-4 flex flex-wrap items-center justify-between gap-3">
      <h2 className="admin-section-title">Danh sách ưu đãi</h2>
      <div className="flex flex-wrap gap-2">
        <DashboardRefresh label="Làm mới" />
        <button type="button" className="button" disabled={!eligible.length} onClick={() => open("new")}>{createLabel}</button>
      </div>
    </div>
    {!eligible.length && <p className="muted mb-3 text-sm">Chưa có trang phục hoặc ngoại hình thú cưng có giá phù hợp để tạo ưu đãi.</p>}
    {message && <p role="status" className="mb-3 text-sm">{message}</p>}
    {data.promotions.some(promotion => promotion.purchasesDuring != null) &&
      <p className="muted mb-3 text-sm">Lượt mua trước và trong ưu đãi được tính trên hai khoảng thời gian bằng nhau. Ưu đãi đang diễn ra chỉ tính đến hiện tại.</p>}
    <TimedOfferList rows={data.promotions} title="Danh sách ưu đãi" empty="Chưa có ưu đãi nào." nameLabel="Vật phẩm"
      columns={["Giá và mức giảm", "Đã dùng ưu đãi", "Lượt mua trước / trong"]} labels={states} name={promotion => promotion.itemName}
      render={promotion => {
        const discount = discountLabel(promotion.originalPrice, promotion.price);
        const { purchasesWithOffer, creditsPaid, creditsDiscounted, purchasesBefore, purchasesDuring } = promotion;
        const change = purchasesBefore && purchasesDuring != null
          ? (purchasesDuring - purchasesBefore) / purchasesBefore
          : null;
        return <tr key={promotion.id} role="row">
          <RecordCell label="Vật phẩm"><div className="flex items-center gap-2">
            <ShopItemImage itemId={promotion.shopItemId} name={promotion.itemName} />
            <span className="font-semibold break-words">{promotion.itemName}</span>
          </div></RecordCell>
          <RecordCell label="Giá và mức giảm">
            <small className="muted block">Giá thường hiện tại {formatNumber(promotion.originalPrice)} Credits</small>
            <span className="tabular-nums">{formatNumber(promotion.price)} Credits{discount !== "—" && " · Giảm " + discount}</span>
          </RecordCell>
          <RecordCell label="Đã dùng ưu đãi">
            <span className="font-semibold tabular-nums">{purchasesWithOffer == null ? "—" : formatNumber(purchasesWithOffer) + " lượt mua"}</span>
            {creditsPaid != null && <small className="muted block">Đã trả {formatNumber(creditsPaid)} Credits</small>}
            {creditsDiscounted != null && <small className="muted block">Giảm {formatNumber(creditsDiscounted)} Credits</small>}
          </RecordCell>
          <RecordCell label="Lượt mua trước / trong">
            <span className="font-semibold tabular-nums">{purchasesDuring == null ? "—" : formatNumber(purchasesBefore) + " → " + formatNumber(purchasesDuring)}</span>
            {change != null && <small className="muted block">{change === 0 ? "Bằng nhau" : (change > 0 ? "Tăng " : "Giảm ") + percent.format(Math.abs(change))}</small>}
          </RecordCell>
          <RecordCell label="Thời gian"><span className="block">{formatAdminDate(promotion.startsAtUtc)}</span>
            <span className="muted text-sm">Đến {formatAdminDate(promotion.endsAtUtc)}</span></RecordCell>
          <RecordCell label="Trạng thái"><StatusBadge status={promotion.state} label={states[promotion.state]} /></RecordCell>
          <RecordCell label="Thao tác"><button type="button" className="admin-link" onClick={() => open(promotion)}>Chỉnh sửa</button>
            <details className="muted mt-1 text-sm"><summary>Chi tiết kỹ thuật</summary>
              <p className="break-all">Mã ưu đãi {promotion.id}</p><p className="break-all">Mã vật phẩm {promotion.shopItemId}</p>
            </details>
          </RecordCell>
        </tr>;
      }} />
    {editor && <PromotionEditor key={editor === "new" ? editor : editor.id} items={eligible}
      promotion={editor === "new" ? undefined : editor} close={() => setEditor(undefined)} saved={() => {
        setMessage(editor === "new" ? "Đã tạo ưu đãi." : "Đã cập nhật ưu đãi.");
        setEditor(undefined);
      }} />}
  </Panel>;
}

function PromotionEditor({ items, promotion, close, saved }: {
  items: ShopPromotionsData["items"]; promotion?: ShopPromotionConfig; close: () => void; saved: () => void;
}) {
  const [itemId, setItemId] = useState(promotion?.shopItemId ?? "");
  const [price, setPrice] = useState(promotion ? String(promotion.price) : "");
  const item = items.find(row => row.itemId === itemId);
  const base = item?.price ?? promotion?.originalPrice;
  const discount = base != null && price !== "" ? discountLabel(base, Number(price)) : "—";

  return <TimedOfferEditor route="shop-promotions" title={promotion ? "Chỉnh " + promotion.itemName : createLabel}
    createLabel={createLabel} entry={promotion} close={close} saved={saved}
    values={() => {
      if (!itemId || base == null) return "Chọn vật phẩm đủ điều kiện ưu đãi.";
      if (!price || !Number.isInteger(Number(price)) || Number(price) < 0 || Number(price) > 1000000)
        return "Nhập giá ưu đãi hợp lệ.";
      return Number(price) < base ? { itemId, price: Number(price) } : "Giá ưu đãi phải thấp hơn giá thường hiện tại.";
    }}>
    {promotion ? <p className="font-semibold sm:col-span-2">{promotion.itemName}</p>
      : <label className="admin-field sm:col-span-2">Vật phẩm
        <select name="itemId" className="input" value={itemId} onChange={event => setItemId(event.target.value)} required>
          <option value="">Chọn trang phục hoặc ngoại hình thú cưng</option>
          {items.map(row => <option value={row.itemId} key={row.itemId}>{row.itemName}</option>)}
        </select>
      </label>}
    <label className={base == null ? "admin-field sm:col-span-2" : "admin-field"}>Giá ưu đãi (Credits)<input name="price" className="input" type="number" min={0} max={1000000}
      value={price} onChange={event => setPrice(event.target.value)} required /></label>
    {base != null && <div className="rounded-lg border border-[var(--line)] bg-white/5 p-3 text-sm">
      <p>Giá thường hiện tại <strong className="tabular-nums">{formatNumber(base)} Credits</strong></p>
      <p className="mt-1">Mức giảm <output className="ml-1 font-semibold tabular-nums">{discount}</output></p>
    </div>}
  </TimedOfferEditor>;
}
