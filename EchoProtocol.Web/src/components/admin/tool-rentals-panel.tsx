"use client";

import { useState, type FormEvent } from "react";
import { useRouter } from "next/navigation";
import { Panel } from "@/components/ui/panel";
import { AdminDialog } from "@/components/ui/admin-dialog";
import { RecordCell, RecordTable } from "@/components/ui/record-table";
import { ShopItemImage } from "@/components/ui/shop-item-image";
import type { EconomyData } from "@/lib/types/operations";
import { formatNumber } from "@/lib/utils/format";

type Item = EconomyData["items"][number];

export function ToolRentalsPanel({ data }: { data: EconomyData }) {
  const [selected, setSelected] = useState<string>();
  const [message, setMessage] = useState("");
  const tools = data.items.filter(item => item.category === "TEAM_TOOL");
  const editing = tools.find(item => item.itemId === selected);
  const reference = data.rewardTelemetry?.normalExpeditionWinCreditsMedian;
  return <Panel>
    <h2 className="admin-section-title mb-2">Dụng cụ 24 giờ</h2>
    <p className="muted mb-2 text-sm">Suất bán làm mới lúc 00:00 giờ Việt Nam.</p>
    {reference != null && <details className="muted mb-3 text-sm">
      <summary>Giá tham chiếu · {formatNumber(reference)} Credits</summary>
      <p>Trung vị từ {formatNumber(data.rewardTelemetry?.normalExpeditionWinGrants ?? 0)} lượt nhận thưởng khi thắng Khám phá độ khó Thường trong mẫu 30 ngày.</p>
    </details>}
    {message && <p role="status" className="mb-3 text-sm">{message}</p>}
    {tools.length ? <RecordTable label="Dụng cụ 24 giờ" headings={["Dụng cụ", "Giá (Credits)", "Suất/ngày", "Đã bán hôm nay", "Còn lại", "Thao tác"]}>
      {tools.map(item => {
        const sold = data.toolRentalSoldToday?.[item.itemId] ?? 0;
        const quota = item.dailyRentalLimit ?? 0;
        return <tr role="row" key={item.itemId}>
          <RecordCell label="Dụng cụ"><div className="flex items-center gap-2"><ShopItemImage itemId={item.itemId} name={item.itemName} />
            <div>{item.itemName}{quota === 0 && <small className="muted block">Tạm dừng bán</small>}</div></div></RecordCell>
          <RecordCell label="Giá (Credits)">{formatNumber(item.price)}</RecordCell>
          <RecordCell label="Suất/ngày">{formatNumber(quota)}</RecordCell>
          <RecordCell label="Đã bán hôm nay">{formatNumber(sold)}</RecordCell>
          <RecordCell label="Còn lại">{formatNumber(Math.max(0, quota - sold))}</RecordCell>
          <RecordCell label="Thao tác"><button type="button" className="admin-link" onClick={() => { setSelected(item.itemId); setMessage(""); }}>Chỉnh sửa</button></RecordCell>
        </tr>;
      })}
    </RecordTable> : <p className="muted">Chưa có dụng cụ.</p>}
    {editing && <RentalEditor key={editing.itemId} item={editing} reference={reference}
      close={() => setSelected(undefined)} onSaved={setMessage} />}
  </Panel>;
}

function RentalEditor({ item, reference, close, onSaved }: {
  item: Item; reference?: number | null; close: () => void; onSaved: (message: string) => void;
}) {
  const router = useRouter();
  const [price, setPrice] = useState(String(item.price));
  const [limit, setLimit] = useState(String(item.dailyRentalLimit ?? 0));
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy) return;
    setBusy(true);
    setMessage("");
    try {
      const response = await fetch("/api/bff/admin/economy/tool-rentals", {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ itemId: item.itemId, price: Number(price), dailyLimit: Number(limit), expectedUpdatedAtUtc: item.updatedAtUtc }),
      });
      const result = await response.json();
      if (!response.ok || !result.success) throw new Error("Không cập nhật được dụng cụ. Tải lại để kiểm tra giá và số suất hiện tại.");
      onSaved("Đã cập nhật gói 24 giờ.");
      close();
      router.refresh();
    } catch (error) {
      setMessage(error instanceof Error ? error.message : "Không kết nối được máy chủ.");
    } finally { setBusy(false); }
  }
  return <AdminDialog title={"Gói 24 giờ · " + item.itemName} busy={busy} onDismiss={close}>
    <p className="muted mb-3 text-sm">Giá hiện tại · {formatNumber(item.price)} Credits</p>
    <form aria-label={item.itemName} onSubmit={submit} className="grid gap-3 sm:grid-cols-2">
      <label className="admin-field">Giá gói (Credits)<input className="input" type="number" min={0} max={1000000} required
        value={price} onChange={event => setPrice(event.target.value)} /></label>
      <label className="admin-field">Suất mỗi ngày<input className="input" type="number" min={0} max={100000} required
        value={limit} onChange={event => setLimit(event.target.value)} /></label>
      <p className="muted text-sm sm:col-span-2">Đặt 0 suất để tạm dừng bán. Gói đã mua vẫn dùng đủ 24 giờ.</p>
      <div className="flex flex-wrap gap-2 sm:col-span-2">
        <button className="button" disabled={busy || (Number(price) === item.price && Number(limit) === (item.dailyRentalLimit ?? 0))}>Lưu gói 24 giờ</button>
        {reference != null && <button type="button" className="button button-secondary" onClick={() => setPrice(String(reference))}>Dùng giá tham chiếu</button>}
        <button type="button" className="button button-secondary" disabled={busy} onClick={close}>Hủy</button>
      </div>
      {message && <p className="text-sm sm:col-span-2" role="status">{message}</p>}
    </form>
  </AdminDialog>;
}
