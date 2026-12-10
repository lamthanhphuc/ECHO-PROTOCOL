"use client";

import { useState } from "react";
import Link from "next/link";
import { Panel } from "@/components/ui/panel";
import { RecordCell } from "@/components/ui/record-table";
import { StatusBadge } from "@/components/ui/status-badge";
import type { EventGift } from "@/lib/types/commerce";
import { formatAdminDate, formatNumber } from "@/lib/utils/format";
import { DashboardRefresh } from "./dashboard-refresh";
import { TimedOfferEditor } from "./timed-offer-editor";
import { TimedOfferList } from "./timed-offer-list";

const createLabel = "Tạo đợt phát quà";
const states = { OPEN: "Đang diễn ra", UPCOMING: "Sắp diễn ra", SOLD_OUT: "Hết suất", ENDED: "Đã kết thúc" };

export function EventGiftsPanel({ gifts }: { gifts: EventGift[] }) {
  const [editor, setEditor] = useState<EventGift | "new">();
  const [message, setMessage] = useState("");
  function open(value: EventGift | "new") {
    setEditor(value);
    setMessage("");
  }

  return <Panel>
    <div className="mb-4 flex flex-wrap items-center justify-between gap-3">
      <h2 className="admin-section-title">Danh sách phát quà</h2>
      <div className="flex flex-wrap gap-2">
        <DashboardRefresh label="Làm mới" />
        <button type="button" className="button" onClick={() => open("new")}>{createLabel}</button>
      </div>
    </div>
    {message && <p role="status" className="mb-3 text-sm">{message}</p>}
    <TimedOfferList rows={gifts} title="Danh sách phát quà" empty="Chưa có đợt phát quà." nameLabel="Tên đợt"
      columns={["Credits mỗi suất", "Đã nhận / Tổng suất"]} labels={states} name={gift => gift.titleVi}
      render={gift => <tr key={gift.id} role="row">
        <RecordCell label="Tên đợt"><span className="font-semibold break-words">{gift.titleVi}</span></RecordCell>
        <RecordCell label="Credits mỗi suất">{formatNumber(gift.credits)} Credits</RecordCell>
        <RecordCell label="Đã nhận / Tổng suất"><span className="tabular-nums">{formatNumber(gift.claimedCount)} / {formatNumber(gift.quantity)}</span>
          <small className="muted block">Còn {formatNumber(gift.remaining)} suất</small>
        </RecordCell>
        <RecordCell label="Thời gian"><span className="block">{formatAdminDate(gift.startsAtUtc)}</span>
          <span className="muted text-sm">Đến {formatAdminDate(gift.endsAtUtc)}</span></RecordCell>
        <RecordCell label="Trạng thái"><StatusBadge status={gift.state} label={states[gift.state]} /></RecordCell>
        <RecordCell label="Thao tác"><div className="flex flex-wrap gap-2">
          <button type="button" className="admin-link" onClick={() => open(gift)}>Chỉnh sửa</button>
          <Link className="admin-link" href={`/admin/wallet-transactions?type=EVENT_GIFT&reference=${gift.id}`}>Xem lượt nhận</Link>
        </div></RecordCell>
      </tr>} />
    {editor && <GiftEditor key={editor === "new" ? editor : editor.id}
      gift={editor === "new" ? undefined : editor} close={() => setEditor(undefined)} saved={() => {
        setMessage(editor === "new" ? "Đã tạo đợt phát quà." : "Đã cập nhật đợt phát quà.");
        setEditor(undefined);
      }} />}
  </Panel>;
}

function GiftEditor({ gift, close, saved }: { gift?: EventGift; close: () => void; saved: () => void }) {
  const [credits, setCredits] = useState(String(gift?.credits ?? 50));
  const [quantity, setQuantity] = useState(String(gift?.quantity ?? 1));
  const total = Number(credits) * Number(quantity);
  const validTotal = Number.isInteger(Number(credits)) && Number(credits) >= 1 && Number(credits) <= 10000
    && Number.isInteger(Number(quantity)) && Number(quantity) >= 1 && Number(quantity) <= 100000;
  return <TimedOfferEditor route="event-gifts" title={gift ? "Chỉnh " + gift.titleVi : createLabel}
    createLabel="Tạo đợt" entry={gift} close={close} saved={saved}
    values={data => {
      const titleVi = String(data.get("titleVi") ?? "").trim();
      const titleEn = String(data.get("titleEn") ?? "").trim();
      return titleVi && titleEn ? { titleVi, titleEn, credits: Number(credits), quantity: Number(quantity) }
        : "Nhập tên tiếng Việt và tiếng Anh.";
    }}>
    <label className="admin-field">Tên tiếng Việt<input className="input" name="titleVi" maxLength={100} defaultValue={gift?.titleVi} required /></label>
    <label className="admin-field">Tên tiếng Anh<input className="input" name="titleEn" maxLength={100} defaultValue={gift?.titleEn} required /></label>
    <label className="admin-field">Credits mỗi suất<input className="input" name="credits" type="number" min={1} max={10000} value={credits}
      onChange={event => setCredits(event.target.value)} required /></label>
    <label className="admin-field">Tổng suất<input className="input" name="quantity" type="number" min={Math.max(1, gift?.claimedCount ?? 0)} max={100000}
      value={quantity} onChange={event => setQuantity(event.target.value)} required /></label>
    <div className="rounded-lg border border-[var(--line)] bg-white/5 p-3 text-sm sm:col-span-2">
      {gift ? <p>Credits mới áp dụng cho các lượt nhận tiếp theo.</p>
        : <><p>Tổng Credits tối đa <output className="ml-2 font-semibold tabular-nums">{validTotal ? formatNumber(total) + " Credits" : "—"}</output></p>
          <p className="muted mt-1">Mỗi tài khoản nhận một suất mỗi đợt.</p></>}
    </div>
  </TimedOfferEditor>;
}
