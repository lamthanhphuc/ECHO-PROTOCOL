"use client";

import { useRef, useState, type FormEvent, type ReactNode } from "react";
import { useRouter } from "next/navigation";
import { AdminDialog } from "@/components/ui/admin-dialog";
import { useAdminConfirmation } from "./confirm-admin-action";
import { VietnamDateTimeFields } from "@/components/ui/vietnam-date-time-fields";
import { scheduledVietnamUtc, vietnamDateTimeInput, vietnamDateTimeValue } from "@/lib/utils/vietnam-time";

const knownErrors = new Set([
  "Nội dung hoặc thời gian chưa hợp lệ.",
  "Chọn quà sự kiện có thời gian trùng với lịch thông báo.",
  "Thông báo đã thay đổi. Hãy tải lại.",
  "Vật phẩm đang tắt bán hoặc lịch bán không trùng với ưu đãi.",
  "Tên, Credits, số suất hoặc thời gian chưa hợp lệ.",
  "Quà vừa được chỉnh sửa. Hãy tải lại.",
  "Tổng suất phải ít nhất bằng số suất đã nhận.",
  "Giá hoặc khung giờ ưu đãi chưa hợp lệ.",
  "Ưu đãi giờ vàng áp dụng cho trang phục và ngoại hình thú cưng.",
  "Giá ưu đãi phải thấp hơn giá gốc hiện tại.",
  "Mặt hàng đã có ưu đãi trùng khung giờ.",
  "Ưu đãi vừa thay đổi. Hãy tải lại.",
  "Không tìm thấy ưu đãi của vật phẩm.",
]);

export function TimedOfferEditor({ route, title, createLabel, entry, close, saved, values, confirmSave, children }: {
  route: "event-gifts" | "shop-promotions" | "announcements"; title: string; createLabel: string;
  entry?: { id: string; version: number; startsAtUtc: string; endsAtUtc: string };
  close: () => void; saved: () => void; values: (data: FormData) => object | string; children: ReactNode;
  confirmSave?: (data: FormData, startsAtUtc: string, endsAtUtc: string) => { title: string; target: string; impact: string } | null;
}) {
  const router = useRouter();
  const { confirm, confirmation } = useAdminConfirmation();
  const inFlight = useRef(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [scheduleErrors, setScheduleErrors] = useState<{ starts?: string; ends?: string }>({});

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (inFlight.current) return;
    const data = new FormData(event.currentTarget);
    const startsAtUtc = scheduledVietnamUtc(vietnamDateTimeValue(data, "starts"), entry?.startsAtUtc);
    const endsAtUtc = scheduledVietnamUtc(vietnamDateTimeValue(data, "ends"), entry?.endsAtUtc);
    setError("");
    if (!startsAtUtc || !endsAtUtc) {
      setScheduleErrors({
        starts: startsAtUtc ? undefined : "Chọn ngày giờ bắt đầu hợp lệ.",
        ends: endsAtUtc ? undefined : "Chọn ngày giờ kết thúc hợp lệ.",
      });
      return;
    }
    if (Date.parse(endsAtUtc) <= Date.parse(startsAtUtc)) {
      setScheduleErrors({ ends: "Giờ kết thúc phải sau giờ bắt đầu." });
      return;
    }
    setScheduleErrors({});
    const fields = values(data);
    if (typeof fields === "string") {
      setError(fields);
      return;
    }

    const review = confirmSave?.(data, startsAtUtc, endsAtUtc);
    if (review && !await confirm(review.title, review.target, review.impact)) return;
    inFlight.current = true;
    setBusy(true);
    try {
      const response = await fetch("/api/bff/admin/" + route + (entry ? "/" + entry.id : ""), {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ ...fields, startsAtUtc, endsAtUtc, expectedVersion: entry?.version }),
      });
      const result = await response.json().catch(() => null);
      if (!response.ok || !result?.success) {
        setError(knownErrors.has(result?.message) ? result.message
          : response.status === 403 ? "Bạn không có quyền lưu thay đổi này."
          : "Chưa xác nhận đã lưu. Hãy làm mới danh sách để kiểm tra trước khi thử lại.");
        return;
      }
      saved();
      router.refresh();
    } catch {
      setError("Mất kết nối khi lưu. Hãy làm mới danh sách để kiểm tra trước khi thử lại.");
    } finally {
      inFlight.current = false;
      setBusy(false);
    }
  }

  return <AdminDialog title={title} onDismiss={close} busy={busy}>
    <form aria-label={title} onSubmit={submit} className="grid gap-4">
      <fieldset disabled={busy} className="grid min-w-0 gap-3 sm:grid-cols-2">{children}</fieldset>
      <fieldset disabled={busy} className="min-w-0">
        <legend className="text-sm font-semibold">Lịch áp dụng</legend>
        <div className="mt-2 grid gap-3">
          <VietnamDateTimeFields scheduleRow name="starts" label="Bắt đầu" value={vietnamDateTimeInput(entry?.startsAtUtc)} error={scheduleErrors.starts} required />
          <VietnamDateTimeFields scheduleRow name="ends" label="Kết thúc" value={vietnamDateTimeInput(entry?.endsAtUtc)} error={scheduleErrors.ends} required />
        </div>
      </fieldset>
      {error && <p role="alert" className="text-sm text-rose-300">{error}</p>}
      <div className="flex flex-wrap justify-end gap-2 border-t border-[var(--line)] pt-4">
        <button type="button" className="button button-secondary" disabled={busy} onClick={close}>Hủy</button>
        <button type="submit" className="button" disabled={busy}>{busy ? "Đang lưu…" : entry ? "Lưu thay đổi" : createLabel}</button>
      </div>
    </form>
    {confirmation}
  </AdminDialog>;
}
