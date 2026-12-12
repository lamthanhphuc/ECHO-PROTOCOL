"use client";

import { useState, type FormEvent } from "react";
import { useRouter } from "next/navigation";
import { Panel } from "@/components/ui/panel";
import { AdminDialog } from "@/components/ui/admin-dialog";
import { RecordCell, RecordTable } from "@/components/ui/record-table";
import { ShopItemImage } from "@/components/ui/shop-item-image";
import type { EconomyData } from "@/lib/types/operations";
import { formatNumber } from "@/lib/utils/format";
import { shopItemLabel } from "@/lib/utils/game-labels";

type Item = EconomyData["items"][number];
const percent = new Intl.NumberFormat("vi-VN", { style: "percent", maximumFractionDigits: 1 });

export function ToolRentalsPanel({ data }: { data: EconomyData }) {
  const [selected, setSelected] = useState<string>();
  const [message, setMessage] = useState("");
  const tools = data.items.filter(item => item.category === "TEAM_TOOL");
  const editing = tools.find(item => item.itemId === selected);
  const reference = data.rewardTelemetry?.normalExpeditionWinCreditsMedian;
  const rentalsLast30Days = data.toolRentalCountLast30Days;
  const rentalStats = data.toolRentalStatsLast30Days;
  return <Panel>
    <h2 className="admin-section-title mb-2">Dụng cụ 24 giờ</h2>
    <p className="muted mb-2 text-sm">Suất bán làm mới lúc 00:00 giờ Việt Nam.</p>
    {reference != null && <details className="muted mb-3 text-sm">
      <summary>Giá tham chiếu · {formatNumber(reference)} Credits</summary>
      <p>Trung vị từ {formatNumber(data.rewardTelemetry?.normalExpeditionWinGrants ?? 0)} lượt nhận thưởng khi thắng Khám phá độ khó Thường trong mẫu 30 ngày.</p>
    </details>}
    {message && <p role="status" className="mb-3 text-sm">{message}</p>}
    {tools.length ? <RecordTable label="Dụng cụ 24 giờ" headings={["Dụng cụ", "Giá (Credits)", "Suất mỗi ngày", "Thuê hôm nay",
      "Còn lại", ...(rentalsLast30Days ? ["Lượt thuê 30 ngày"] : []),
      ...(rentalStats ? ["Credits thuê 30 ngày", "Thuê lại trong 7 ngày"] : []), "Thao tác"]}>
      {tools.map(item => {
        const sold = data.toolRentalSoldToday?.[item.itemId] ?? 0;
        const quota = item.dailyRentalLimit ?? 0;
        const stats = rentalStats?.[item.itemId];
        const name = shopItemLabel(item.itemId, item.itemName);
        return <tr role="row" key={item.itemId}>
          <RecordCell label="Dụng cụ"><div className="flex items-center gap-2"><ShopItemImage itemId={item.itemId} name={name} />
            <div>{name}{quota === 0 && <small className="muted block">Tạm dừng bán</small>}</div></div></RecordCell>
          <RecordCell label="Giá (Credits)">{formatNumber(item.price)}</RecordCell>
          <RecordCell label="Suất mỗi ngày">{formatNumber(quota)}</RecordCell>
          <RecordCell label="Thuê hôm nay">{formatNumber(sold)}</RecordCell>
          <RecordCell label="Còn lại">{formatNumber(Math.max(0, quota - sold))}</RecordCell>
          {rentalsLast30Days && <RecordCell label="Lượt thuê 30 ngày">{formatNumber(rentalsLast30Days[item.itemId] ?? 0)}</RecordCell>}
          {rentalStats && <>
            <RecordCell label="Credits thuê 30 ngày">{formatNumber(stats?.creditsSpent ?? 0)}</RecordCell>
            <RecordCell label="Thuê lại trong 7 ngày">{stats && stats.observed > 0 ? <>
              <span className="font-semibold tabular-nums">{percent.format(stats.repeated / stats.observed)}</span>
              <span className="muted block whitespace-nowrap text-xs">{formatNumber(stats.repeated)} / {formatNumber(stats.observed)} người</span>
            </> : "—"}</RecordCell>
          </>}
          <RecordCell label="Thao tác"><button type="button" className="admin-link whitespace-nowrap" onClick={() => { setSelected(item.itemId); setMessage(""); }}>Chỉnh sửa</button></RecordCell>
        </tr>;
      })}
    </RecordTable> : <p className="muted">Chưa có dụng cụ.</p>}
    {rentalStats && tools.length > 0 && <details className="muted mt-3 text-sm">
      <summary className="cursor-pointer">Cách tính tỷ lệ thuê lại</summary>
      <p className="mt-1">Tính trên người thuê dụng cụ đó lần đầu trong 30 ngày gần đây và đã đủ 7 ngày theo dõi.
        Mỗi người tính một lần nếu thuê lại cùng dụng cụ trong 7 ngày từ lần thuê đầu.</p>
    </details>}
    {editing && <RentalEditor key={editing.itemId} item={editing} reference={reference}
      close={() => setSelected(undefined)} onSaved={setMessage} />}
  </Panel>;
}

function RentalEditor({ item, reference, close, onSaved }: {
  item: Item; reference?: number | null; close: () => void; onSaved: (message: string) => void;
}) {
  const router = useRouter();
  const name = shopItemLabel(item.itemId, item.itemName);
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
  return <AdminDialog title={"Gói 24 giờ · " + name} busy={busy} onDismiss={close}>
    <p className="muted mb-3 text-sm">Giá hiện tại · {formatNumber(item.price)} Credits</p>
    <form aria-label={name} onSubmit={submit} className="grid gap-3 sm:grid-cols-2">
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
