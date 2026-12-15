"use client";

import { unconfirmedKick } from "./connection-evidence";
import { TableRegion } from "@/components/ui/table-region";

import { useAdminConfirmation } from "./confirm-admin-action";

import { useRouter } from "next/navigation";
import { useRef, useState, type FormEvent } from "react";
import { AdminDialog } from "@/components/ui/admin-dialog";
import type { AdminModerationAction } from "@/lib/types/admin";
import { formatAdminDate as formatDate } from "@/lib/utils/format";

const labels: Record<AdminModerationAction["action"], string> = {
  FLAG_MATCH: "Đánh dấu cần kiểm tra",
  CLEAR_MATCH: "Bỏ đánh dấu",
  STOP_MATCH: "Dừng trận",
  KICK_PLAYER: "Đuổi người chơi khỏi trận",
  FLAG_USER: "Đánh dấu tài khoản cần kiểm tra",
  CLEAR_USER: "Bỏ đánh dấu tài khoản",
  LOCK_USER: "Khóa tài khoản",
  UNLOCK_USER: "Mở khóa tài khoản",
};

const impacts: Partial<Record<AdminModerationAction["action"], string>> = {
  STOP_MATCH: "Dừng trận và đóng phòng. Tất cả người chơi sẽ về menu chính khi game nhận lệnh.",
  LOCK_USER: "Tài khoản sẽ bị khóa.",
  UNLOCK_USER: "Tài khoản sẽ được mở khóa.",
  FLAG_MATCH: "Gắn cờ trận để quản trị viên kiểm tra.",
  CLEAR_MATCH: "Bỏ cờ kiểm tra của trận.",
  FLAG_USER: "Gắn cờ tài khoản để quản trị viên kiểm tra.",
  CLEAR_USER: "Bỏ cờ kiểm tra của tài khoản.",
};

export function ModerationPanel({ targetId, targetLabel, actions, history, usernames = {}, adminNames = {}, account = false, hasRoom = false, matchLive = false }: {
  targetId: string;
  targetLabel: string;
  actions: AdminModerationAction["action"][];
  history: AdminModerationAction[];
  usernames?: Record<string, string>;
  adminNames?: Record<string, string>;
  account?: boolean;
  hasRoom?: boolean;
  matchLive?: boolean;
}) {
  const router = useRouter();
  const { confirm, confirmation } = useAdminConfirmation();
  const [selection, setSelection] = useState<AdminModerationAction["action"]>(actions[0]);
  const action = actions.includes(selection) ? selection : actions[0];
  const impact = action === "STOP_MATCH" && !hasRoom
    ? "Trận không liên kết với phòng. Chỉ có thể dừng ghi nhận trận trên hệ thống."
    : impacts[action] ?? labels[action];
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  const [recordId, setRecordId] = useState("");
  const [dialogOpen, setDialogOpen] = useState(false);
  const [dialogError, setDialogError] = useState("");
  const sending = useRef(false);

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (sending.current) return;
    const form = event.currentTarget;
    const reason = String(new FormData(form).get("reason") || "").trim();
    if (reason.length < 10 || reason.length > 500) {
      if (account) setDialogError("Nhập lý do dài 10–500 ký tự.");
      else setMessage("Nhập lý do dài 10–500 ký tự.");
      return;
    }
    if (!account && !await confirm(labels[action], targetLabel, impact, reason)) return;
    sending.current = true;
    setBusy(true);
    setMessage("");
    setDialogError("");
    setRecordId("");
    try {
      const response = await fetch(`/api/bff/admin/moderation/${encodeURIComponent(targetId)}`, {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ action, reason }),
      });
      const payload = await response.json();
      if (!response.ok || !payload.success) throw new Error("Không thực hiện được thao tác.");
      form.reset();
      setDialogOpen(false);
      setMessage("Đã ghi nhận thao tác.");
      setRecordId(payload.data?.id ?? "moderation-history");
      router.refresh();
    } catch {
      const error = "Chưa xác nhận được thao tác. Hãy kiểm tra lại trạng thái.";
      if (account) setDialogError(error);
      else setMessage(error);
    } finally { sending.current = false; setBusy(false); }
  }

  return <section className="panel mt-5 rounded-lg p-5">
    <h2 className="admin-section-title">{account ? "Trạng thái và lịch sử" : "Kiểm tra và can thiệp"}</h2>
    {account && actions.length > 0 && <div className="mt-3 flex flex-wrap gap-2">
      {actions.map(item => <button key={item} type="button" className="button button-secondary" onClick={() => {
        setSelection(item);
        setDialogError("");
        setDialogOpen(true);
      }}>{labels[item]}</button>)}
    </div>}
    {account && dialogOpen && <AdminDialog title={labels[action]} busy={busy} onDismiss={() => setDialogOpen(false)}>
      <form onSubmit={submit} className="grid gap-4">
        <p className="break-words text-sm">{targetLabel}</p>
        <p className="muted text-sm">{action === "LOCK_USER" ? "Bình thường → Đã khóa. Tài khoản mất quyền truy cập."
          : action === "UNLOCK_USER" ? "Đã khóa → Bình thường. Tài khoản có thể đăng nhập lại."
          : action === "FLAG_USER" ? "Đưa vào diện cần kiểm tra." : "Bỏ dấu cần kiểm tra."}</p>
        <label className="admin-field">Lý do<input className="input" name="reason" required minLength={10} maxLength={500} disabled={busy} /></label>
        {dialogError && <p role="alert" className="text-sm text-rose-300">{dialogError}</p>}
        <div className="flex flex-wrap justify-end gap-2">
          <button className="button button-secondary" type="button" disabled={busy} onClick={() => setDialogOpen(false)}>Hủy</button>
          <button className="button" disabled={busy}>{busy ? "Đang xác nhận…" : "Xác nhận"}</button>
        </div>
      </form>
    </AdminDialog>}
    {!account && actions.length > 0 && <form onSubmit={submit} className="mt-4 grid gap-4 md:grid-cols-[minmax(0,1fr)_minmax(0,2fr)_auto] md:items-end">
      <label className="admin-field">Thao tác<select className="input" value={action} onChange={(event) => setSelection(event.target.value as AdminModerationAction["action"])}>{actions.map((item) => <option key={item} value={item}>{labels[item]}</option>)}</select></label>
      <label className="admin-field">Lý do<input className="input" name="reason" required minLength={10} maxLength={500} placeholder="Ghi rõ căn cứ để kiểm tra lại" /></label>
      <button className="button" type="submit" disabled={busy}>{busy ? "Đang lưu…" : "Xác nhận"}</button>
    </form>}
    {action === "STOP_MATCH" && <p className="muted mt-3 text-sm">{impact}</p>}
    {message && <p role="status" className="mt-3 text-sm text-red-300">{message}</p>}
    {recordId && <a className="admin-link mt-2 inline-block text-sm" href={recordId === "moderation-history" ? "#moderation-history" : "#moderation-" + recordId}>Xem lịch sử can thiệp</a>}
    {history.length > 0 && <div id="moderation-history" className="mt-4">
      <TableRegion label="Lịch sử can thiệp"><table aria-label="Lịch sử can thiệp">
        <thead><tr><th scope="col">Thời gian</th><th scope="col">Thao tác</th>
          {!account && <><th scope="col">Người chơi</th><th scope="col">Trạng thái thực thi</th></>}
          <th scope="col">Lý do</th><th scope="col">Quản trị viên</th></tr></thead>
        <tbody>{history.map(entry => <tr key={entry.id} id={"moderation-" + entry.id}>
          <td>{formatDate(entry.createdAtUtc)}</td><td>{labels[entry.action] ?? "Thao tác khác"}</td>
          {!account && <><td>{entry.targetUserId ? usernames[entry.targetUserId] ?? "Tài khoản không xác định" : "—"}</td>
            <td>{entry.action === "KICK_PLAYER" ? entry.hostExecutedAtUtc
              ? <>Chủ phòng đã xác nhận · {formatDate(entry.hostExecutedAtUtc)}</>
              : matchLive ? "Đã gửi yêu cầu · Chờ chủ phòng xác nhận" : unconfirmedKick
              : "Đã ghi nhận"}</td></>}
          <td>{entry.reason}</td><td>{adminNames[entry.adminUserId] ?? "Quản trị viên"}</td>
        </tr>)}</tbody>
      </table></TableRegion>
    </div>}
    {confirmation}
  </section>;
}
