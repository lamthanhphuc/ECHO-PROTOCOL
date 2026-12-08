"use client";

import { useState } from "react";
import { useRouter } from "next/navigation";

export function RemoteFixedActivation({ version, activeVersion, isActive, activationBlocked, scope, useDefault = false, lifecycle }: {
  version: string; activeVersion: string | null; isActive: boolean;
  activationBlocked: string | null; scope: string;
  useDefault?: boolean;
  lifecycle?: { snapshotJson: string; contentHash: string; hasBeenActivated?: boolean; isArchived?: boolean };
}) {
  const router = useRouter();
  const [reason, setReason] = useState("");
  const [snapshotJson, setSnapshotJson] = useState(lifecycle?.snapshotJson ?? "");
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  const replacing = activeVersion !== null && activeVersion !== version;
  const canEdit = !isActive && lifecycle?.hasBeenActivated === false && lifecycle.isArchived === false;
  const canArchive = !isActive && lifecycle?.hasBeenActivated === true && lifecycle.isArchived === false;

  async function change(action: "activate" | "deactivate" | "edit" | "delete" | "archive") {
    if (action === "activate" && activationBlocked) return;
    const trimmed = reason.trim();
    const draftChange = action === "edit" || action === "delete";
    if (!draftChange && !trimmed) return setMessage("Vui lòng nhập lý do.");
    const confirmation = {
      edit: "",
      delete: `Xóa bản nháp ${version}?`,
      archive: `Lưu trữ ${version}?`,
      deactivate: `Dùng mặc định trong game thay cho ${version} trên ${scope}?`,
      activate: replacing ? `Dùng ${version} thay cho ${activeVersion} trên ${scope}?` : `Kích hoạt ${version} cho ${scope}?`,
    }[action];
    if (confirmation && !window.confirm(confirmation)) return;
    setBusy(true); setMessage("");
    try {
      const expectedContentHash = lifecycle?.contentHash;
      const body = action === "edit" ? { expectedContentHash, snapshotJson }
        : action === "delete" ? { expectedContentHash }
          : { expectedActiveVersion: activeVersion ?? "", expectedContentHash, reason: trimmed };
      const response = await fetch(`/api/bff/admin/remote-fixed/versions/${encodeURIComponent(version)}/${action}`, {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify(body),
      });
      const payload = await response.json();
      if (response.status === 409) throw new Error("Cấu hình đang áp dụng đã thay đổi. Hãy tải lại trang trước khi thử lại.");
      if (!response.ok || !payload.success) throw new Error(payload.message || "Không đổi được trạng thái.");
      if (action === "delete") router.replace("/admin/remote-fixed");
      else {
        setReason(""); setMessage("Đã cập nhật cấu hình."); router.refresh();
      }
    } catch (error) { setMessage(error instanceof Error ? error.message : "Không kết nối được máy chủ."); }
    finally { setBusy(false); }
  }

  return <div>
    <p className="muted mb-3 text-sm">{scope}{!isActive && replacing ? ` · Sẽ thay thế ${activeVersion}` : ""}</p>
    {!isActive && activationBlocked && <p className="mb-3 text-sm text-rose-300">{activationBlocked}</p>}
    {!lifecycle?.isArchived && <label className="admin-field">Lý do thay đổi<textarea className="input min-h-24" required maxLength={500} value={reason} onChange={(e) => setReason(e.target.value)} /></label>}
    {!lifecycle?.isArchived && <div className="mt-3 flex flex-wrap gap-3">
      {isActive
        ? <button className="button" type="button" disabled={busy} onClick={() => change("deactivate")}>{useDefault ? "Dùng mặc định trong game" : "Ngừng kích hoạt"}</button>
        : <button className="button" type="button" disabled={busy || !!activationBlocked} onClick={() => change("activate")}>{replacing ? "Thay cấu hình đang áp dụng" : "Kích hoạt cấu hình"}</button>}
      {canArchive && <button className="button button-secondary" type="button" disabled={busy}
        onClick={() => change("archive")}>Lưu trữ cấu hình</button>}
    </div>}
    {canEdit && <details className="mt-4">
      <summary className="cursor-pointer">Sửa bản nháp</summary>
      <label className="admin-field mt-2">JSON cấu hình
        <textarea className="input min-h-56 font-mono" value={snapshotJson} onChange={(e) => setSnapshotJson(e.target.value)} />
      </label>
      <div className="mt-3 flex gap-3">
        <button className="button" type="button" disabled={busy} onClick={() => change("edit")}>Lưu bản nháp</button>
        <button className="button button-secondary" type="button" disabled={busy} onClick={() => change("delete")}>Xóa bản nháp</button>
      </div>
    </details>}
    {message && <p role="status" className="mt-3 text-sm">{message}</p>}
  </div>;
}
