"use client";

import { useRef, useState, type FormEvent } from "react";
import { useRouter } from "next/navigation";
import Link from "next/link";
import { AdminDialog } from "@/components/ui/admin-dialog";
import type { RemoteFixedVersionDetail } from "@/lib/types/admin";
import { queryString } from "@/lib/utils/format";
import { configurationLabel, salvageMap } from "@/lib/utils/match-configuration";

type Action = "activate" | "deactivate" | "archive" | "delete" | "rollback";
const labels: Record<Action, string> = {
  activate: "Kích hoạt cấu hình", deactivate: "Dùng mặc định",
  archive: "Ẩn khỏi danh sách", delete: "Xóa bản nháp", rollback: "Quay lại bản trước",
};

export function RemoteFixedActivation({ version, activeVersion, isActive, activationBlocked, scope, gameVersion, useDefault = false, lifecycle }: {
  version: string; activeVersion: string | null; isActive: boolean;
  activationBlocked: string | null; scope: string; gameVersion?: string;
  useDefault?: boolean;
  lifecycle?: Pick<RemoteFixedVersionDetail, "mapId" | "difficulty" | "hasBeenActivated" | "isArchived" | "contentHash">
    & Partial<Pick<RemoteFixedVersionDetail, "canRollback" | "previousActiveVersion">>;
}) {
  const router = useRouter();
  const [action, setAction] = useState<Action | null>(null);
  const [reason, setReason] = useState("");
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  const [error, setError] = useState("");
  const submitting = useRef(false);
  const draft = lifecycle && !isActive && !lifecycle.hasBeenActivated && !lifecycle.isArchived;
  const previous = lifecycle?.previousActiveVersion;
  const listPath = "/admin/remote-fixed" + queryString({ tab: "versions", mapId: lifecycle?.mapId,
    difficulty: lifecycle?.mapId === salvageMap ? undefined : lifecycle?.difficulty });
  const activating = action === "activate";
  const affectsSource = activating || action === "deactivate" || action === "rollback";
  const reasonRequired = activating || action === "deactivate";
  const destination = activating ? configurationLabel(version)
    : action === "rollback" && previous ? configurationLabel(previous) : "Mặc định trong game";

  function open(next: Action) {
    setReason("");
    setError("");
    setMessage("");
    setAction(next);
  }

  async function change(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!action || submitting.current || (activating && activationBlocked) || (reasonRequired && !reason.trim())) return;
    submitting.current = true;
    setBusy(true);
    setError("");
    const trimmed = reason.trim() || (action === "archive" ? labels.archive : "");
    try {
      const response = await fetch(`/api/bff/admin/remote-fixed/versions/${encodeURIComponent(version)}/${action}`, {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ expectedActiveVersion: activeVersion ?? "", expectedContentHash: lifecycle?.contentHash, reason: trimmed,
          ...(action === "rollback" ? { expectedPreviousVersion: previous ?? null } : {}),
          ...(activating && lifecycle?.isArchived ? { restoreArchived: true } : {}) }),
      });
      const payload = await response.json();
      if (!response.ok || !payload.success) {
        setError(response.status === 409
          ? "Cấu hình đã thay đổi. Hãy tải lại trang rồi thử lại."
          : "Không cập nhật được cấu hình. Hãy thử lại.");
        return;
      }
      if (action === "delete" || action === "archive") router.push(listPath);
      if (action === "rollback") {
        router.push(payload.data.activeVersion ? `/admin/remote-fixed/${encodeURIComponent(payload.data.activeVersion)}` : listPath);
      }
      setAction(null);
      setMessage(action === "deactivate" ? "Đã chuyển sang mặc định trong game." : "Đã cập nhật cấu hình.");
      router.refresh();
    } catch {
      setError("Không cập nhật được cấu hình. Hãy thử lại.");
    } finally {
      submitting.current = false;
      setBusy(false);
    }
  }

  return <div>
    {!useDefault && !isActive && activationBlocked && <p className="mb-3 text-sm text-rose-300">{activationBlocked}</p>}
    <div className="flex flex-wrap gap-2">
      {!useDefault && isActive && lifecycle &&
        <Link className="button" href={`/admin/remote-fixed?publish=${encodeURIComponent(version)}`}>Chỉnh sửa</Link>}
      {!useDefault && isActive && lifecycle?.canRollback &&
        <button className="button button-secondary" type="button" onClick={() => open("rollback")}>{labels.rollback}</button>}
      {isActive
        ? <button className={useDefault ? "admin-link text-left" : "button button-secondary"} type="button" onClick={() => open("deactivate")}>{labels.deactivate}</button>
        : <button className="button" type="button" disabled={!!activationBlocked} onClick={() => open("activate")}>{lifecycle?.isArchived ? "Kích hoạt lại" : labels.activate}</button>}
      {!useDefault && !isActive && lifecycle?.hasBeenActivated && !lifecycle.isArchived &&
        <button className="button button-secondary" type="button" onClick={() => open("archive")}>{labels.archive}</button>}
      {!useDefault && draft && <>
        <Link className="button button-secondary" href={`${listPath}&edit=${encodeURIComponent(version)}`}>Sửa bản nháp</Link>
        <button className="button button-secondary" type="button" onClick={() => open("delete")}>{labels.delete}</button>
      </>}
    </div>
    {message && <p role="status" className="mt-3 text-sm">{message}</p>}
    {action && <AdminDialog title={labels[action]} busy={busy} onDismiss={() => setAction(null)}>
      <form onSubmit={change} className="space-y-4">
        <p className="text-sm">{scope}{gameVersion && ` · Phiên bản ${gameVersion}`}</p>
        {affectsSource ? <>
          <dl className="space-y-2 text-sm">
            <div><dt className="muted">Bản đã chọn trên Web</dt><dd className="break-words">{activeVersion ? configurationLabel(activeVersion) : "Chưa có"}</dd></div>
            <div><dt className="muted">Sau khi xác nhận</dt><dd className="break-words">{destination}</dd></div>
          </dl>
          <p className="muted text-sm">Áp dụng khi bắt đầu trận mới. Trận đang chơi giữ cấu hình hiện tại.
            {lifecycle?.mapId === salvageMap && " Chuyến Thu hồi đã lưu giữ cấu hình cũ."}</p>
        </> : <p className="break-words text-sm">{configurationLabel(version)}</p>}
        {action !== "delete" && <label className="admin-field">Lý do thay đổi{!reasonRequired && " (không bắt buộc)"}
          <textarea className="input min-h-24" required={reasonRequired} maxLength={500}
            value={reason} onChange={event => setReason(event.target.value)} />
        </label>}
        {error && <p role="alert" className="text-sm text-rose-300">{error}</p>}
        <div className="flex flex-wrap justify-end gap-2">
          <button className="button button-secondary" type="button" disabled={busy} onClick={() => setAction(null)}>Hủy</button>
          <button className="button" type="submit" disabled={busy || (reasonRequired && !reason.trim())}>{busy ? "Đang cập nhật…" : "Xác nhận"}</button>
        </div>
      </form>
    </AdminDialog>}
  </div>;
}
