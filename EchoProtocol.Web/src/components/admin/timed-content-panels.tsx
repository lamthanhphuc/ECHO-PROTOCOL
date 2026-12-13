"use client";

import { useState } from "react";
import { useRouter } from "next/navigation";
import type { GameAnnouncement } from "@/lib/types/operations";
import type { EventGift } from "@/lib/types/commerce";
import { AdminDialog } from "@/components/ui/admin-dialog";
import { Panel } from "@/components/ui/panel";
import { RecordCell } from "@/components/ui/record-table";
import { StatusBadge } from "@/components/ui/status-badge";
import { formatAdminDate, formatNumber } from "@/lib/utils/format";
import { TimedOfferEditor } from "./timed-offer-editor";
import { TimedOfferList } from "./timed-offer-list";

const states = { OPEN: "Đang hiển thị", UPCOMING: "Sắp hiển thị", ENDED: "Đã kết thúc" };

export function AnnouncementsPanel({ announcements, gifts, create }: {
  announcements: GameAnnouncement[]; gifts: EventGift[] | null; create: boolean;
}) {
  const router = useRouter();
  const [editing, setEditing] = useState(create ? "new" : "");
  const [preview, setPreview] = useState<GameAnnouncement | null>(null);
  const [message, setMessage] = useState("");
  const announcement = announcements.find(entry => entry.id === editing);
  const linkedGiftId = announcement?.eventGiftId ?? "";
  const availableGifts = gifts?.filter(gift => gift.state !== "ENDED" || gift.id === linkedGiftId) ?? [];

  function close() {
    setEditing("");
    if (create) router.replace("/admin/announcements", { scroll: false });
  }

  return <Panel>
    <div className="mb-4 flex flex-wrap items-center justify-between gap-2">
      <h2 className="admin-section-title">Danh sách thông báo</h2>
      <div className="flex flex-wrap gap-2">
        <button type="button" className="button button-secondary" onClick={() => router.refresh()}>Tải lại lượt đọc</button>
        <button type="button" className="button" onClick={() => { setMessage(""); setEditing("new"); }}>Đăng thông báo</button>
      </div>
    </div>
    {message && <p role="status" className="mb-3 text-sm">{message}</p>}
    <TimedOfferList rows={announcements} title="Danh sách thông báo" empty="Chưa có thông báo."
      nameLabel="Tiêu đề" labels={states} columns={["Lượt đọc"]} name={entry => entry.titleVi}
      render={entry => <tr role="row" key={entry.id}>
        <RecordCell label="Tiêu đề">
          <span className="font-semibold">{entry.titleVi}</span>
          {entry.blocksNewMatches && <span className="muted block text-xs">Bảo trì</span>}
        </RecordCell>
        <RecordCell label="Lượt đọc">{formatNumber(entry.readCount)}</RecordCell>
        <RecordCell label="Thời gian"><span>{formatAdminDate(entry.startsAtUtc)}</span>
          <span className="muted block text-xs">Đến {formatAdminDate(entry.endsAtUtc)}</span></RecordCell>
        <RecordCell label="Trạng thái"><StatusBadge status={entry.state} label={states[entry.state as keyof typeof states]} /></RecordCell>
        <RecordCell label="Thao tác">
          <div className="flex flex-wrap gap-3">
            <button type="button" className="admin-link" onClick={() => setPreview(entry)}
              aria-label={"Xem trước · " + entry.titleVi}>Xem trước</button>
            <button type="button" className="admin-link" aria-label={"Chỉnh sửa · " + entry.titleVi}
              onClick={() => { setMessage(""); setEditing(entry.id); }}>Chỉnh sửa</button>
          </div>
        </RecordCell>
      </tr>} />
    {preview && <AdminDialog title={"Xem trước · " + preview.titleVi} onDismiss={() => setPreview(null)}>
      <div className="grid gap-4 break-words">
        <section><h3 className="font-semibold">{preview.titleVi}</h3><p className="mt-1 whitespace-pre-wrap">{preview.bodyVi}</p></section>
        <section lang="en"><h3 className="font-semibold">{preview.titleEn}</h3><p className="mt-1 whitespace-pre-wrap">{preview.bodyEn}</p></section>
        <p className="muted text-sm">Đã đọc bản hiện tại: {formatNumber(preview.readCount)} tài khoản</p>
      </div>
    </AdminDialog>}
    {(editing === "new" || announcement) && <TimedOfferEditor key={editing} route="announcements" entry={announcement}
      title={announcement ? "Chỉnh sửa thông báo" : "Đăng thông báo"} createLabel="Đăng thông báo"
      close={close} saved={() => { setMessage(announcement ? "Đã lưu thông báo." : "Đã lên lịch thông báo."); close(); }}
      values={data => ({
        titleVi: data.get("titleVi"), titleEn: data.get("titleEn"), bodyVi: data.get("bodyVi"), bodyEn: data.get("bodyEn"),
        eventGiftId: (gifts === null ? linkedGiftId : data.get("eventGiftId")) || null, blocksNewMatches: data.has("blocksNewMatches"),
      })}
      confirmSave={(data, starts, ends) => {
        if (data.has("blocksNewMatches")) {
          return {
            title: "Áp dụng lịch bảo trì",
            target: `${formatAdminDate(starts)} – ${formatAdminDate(ends)}`,
            impact: "Trong thời gian này, người chơi không thể tạo phòng hoặc bắt đầu trận. Trận đang chơi vẫn tiếp tục và nhận thưởng.",
          };
        }
        return announcement?.blocksNewMatches
          ? { title: "Tắt bảo trì", target: announcement.titleVi, impact: "Thông báo vẫn được hiển thị theo lịch. Người chơi có thể tạo phòng và bắt đầu trận nếu không có lịch bảo trì khác." }
          : null;
      }}>
      <fieldset className="grid min-w-0 gap-3 rounded-lg border border-[var(--line)] p-3">
        <legend className="px-1 text-sm font-semibold">Tiếng Việt</legend>
        <label className="admin-field">Tiêu đề tiếng Việt<input name="titleVi" className="input" maxLength={100} defaultValue={announcement?.titleVi} required /></label>
        <label className="admin-field">Nội dung tiếng Việt<textarea name="bodyVi" className="input" maxLength={320} rows={3} defaultValue={announcement?.bodyVi} required /></label>
      </fieldset>
      <fieldset className="grid min-w-0 gap-3 rounded-lg border border-[var(--line)] p-3">
        <legend className="px-1 text-sm font-semibold">Tiếng Anh</legend>
        <label className="admin-field">Tiêu đề tiếng Anh<input name="titleEn" className="input" maxLength={100} defaultValue={announcement?.titleEn} required /></label>
        <label className="admin-field">Nội dung tiếng Anh<textarea name="bodyEn" className="input" maxLength={320} rows={3} defaultValue={announcement?.bodyEn} required /></label>
      </fieldset>
      <div className="min-w-0">
        <label className="admin-field">Quà sự kiện liên kết
          <select name="eventGiftId" className="input" defaultValue={linkedGiftId} disabled={gifts === null}
            aria-describedby={gifts === null ? "announcement-gift-unavailable" : undefined}>
            <option value="">Không liên kết</option>
            {linkedGiftId && !availableGifts.some(gift => gift.id === linkedGiftId) &&
              <option value={linkedGiftId}>Giữ quà hiện tại</option>}
            {availableGifts.map(gift => <option key={gift.id} value={gift.id}>{gift.titleVi}</option>)}
          </select>
        </label>
        {gifts === null && <p id="announcement-gift-unavailable" className="mt-1 text-sm text-amber-200">
          Chưa tải được danh sách quà. Bạn vẫn có thể lưu thông báo.
        </p>}
      </div>
      <label className="flex items-center gap-2 text-sm sm:col-span-2">
        <input type="checkbox" name="blocksNewMatches" defaultChecked={announcement?.blocksNewMatches} />
        Bảo trì · Khóa tạo phòng và bắt đầu trận
      </label>
    </TimedOfferEditor>}
  </Panel>;
}
