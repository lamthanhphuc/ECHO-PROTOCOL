"use client";

import { unconfirmedKick } from "./connection-evidence";
import { useAdminConfirmation } from "./confirm-admin-action";

import Link from "next/link";
import { useRouter } from "next/navigation";
import { useEffect, useRef, useState } from "react";
import { StatusBadge } from "@/components/ui/status-badge";
import type { AdminMatchDetail, AdminModerationAction } from "@/lib/types/admin";
import { formatAdminDate as formatDate } from "@/lib/utils/format";

type Player = AdminMatchDetail["players"][number];
const playerName = (player: Player) => player.displayName || player.username || "Tài khoản chưa có tên";

function ConnectionStatus({ player, active, inMatch, kickConfirmed }: {
  player: Player; active: boolean; inMatch: boolean; kickConfirmed: boolean;
}) {
  if (player.kickedAtUtc) {
    if (kickConfirmed) return <StatusBadge status="UNKNOWN" label="Đã mời ra khỏi phòng" />;
    return active ? <StatusBadge status="PENDING" label="Đang chờ mời ra" />
      : <StatusBadge status="UNKNOWN" label={unconfirmedKick} />;
  }
  if (player.disconnectedAtUtc) return <StatusBadge status="EXPIRED" label={inMatch ? "Đã rời trận" : "Đã rời phòng"} />;
  if (!active) return null;
  if (!player.lastRoomSignalAtUtc) return <StatusBadge status="UNKNOWN" label="Chưa có dữ liệu" />;
  return player.hasRecentRoomSignal
    ? <StatusBadge status="ACTIVE" label="Đang kết nối" />
    : <StatusBadge status="PENDING" label="Mất tín hiệu" />;
}

export function KickPlayersPanel({ matchId, status, hostUserId, closed, players, history, title = "Thành viên trong phòng",
  historyHref = "#moderation-history" }: {
  matchId: string | null;
  status?: "Lobby" | "InMatch" | "Ended";
  hostUserId: string;
  closed: boolean;
  players: Player[];
  history: AdminModerationAction[];
  title?: string;
  historyHref?: string;
}) {
  const router = useRouter();
  const { confirm, confirmation } = useAdminConfirmation();
  const [selected, setSelected] = useState<string[]>([]);
  const [reason, setReason] = useState("");
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  const [recorded, setRecorded] = useState(0);
  const actionIds = useRef<Record<string, string>>({});
  const active = !closed && (status === "Lobby" || status === "InMatch") && Boolean(matchId);
  const eligible = players.filter((player) => !player.kickedAtUtc && (status === "Lobby" ? !player.disconnectedAtUtc : player.participated));
  const remaining = eligible.filter((player) => !selected.includes(player.userId) && !player.disconnectedAtUtc);

  useEffect(() => {
    if (!active) return;
    const refresh = () => {
      if (document.visibilityState === "visible") router.refresh();
    };
    const timer = window.setInterval(refresh, 10000);
    document.addEventListener("visibilitychange", refresh);
    return () => {
      window.clearInterval(timer);
      document.removeEventListener("visibilitychange", refresh);
    };
  }, [active, router]);

  async function kickSelected() {
    if (busy) return;
    const note = reason.trim();
    if (!matchId || !active || selected.length === 0 || note.length < 10 || note.length > 500) {
      setMessage("Chọn người chơi và nhập lý do dài 10–500 ký tự.");
      return;
    }
    if (selected.includes(hostUserId) && remaining.length === 0) {
      setMessage("Cần giữ lại ít nhất một người chơi để làm chủ phòng.");
      return;
    }
    const targets = [...selected].sort((a, b) => Number(a === hostUserId) - Number(b === hostUserId));
    const names = eligible.filter((player) => selected.includes(player.userId))
      .map(playerName);
    if (names.length !== selected.length) {
      setMessage("Danh sách thành viên đã thay đổi. Hãy chọn lại người chơi.");
      return;
    }
    if (!await confirm(`Mời ${targets.length} người ra khỏi phòng`, names.join(", "),
      selected.includes(hostUserId)
        ? "Game sẽ chuyển quyền chủ phòng cho một người chơi còn lại trước khi chủ phòng rời đi."
        : "Những người đã chọn sẽ rời phòng khi game xử lý yêu cầu.", note)) return;
    setBusy(true);
    setRecorded(0);
    setMessage("");
    let done = 0;
    try {
      for (const userId of targets) {
        actionIds.current[userId] ??= crypto.randomUUID();
        const response = await fetch(`/api/bff/admin/matches/${encodeURIComponent(matchId)}/players/${encodeURIComponent(userId)}/kick`, {
          method: "POST", headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ actionId: actionIds.current[userId], reason: note }),
        });
        const payload = await response.json();
        if (!response.ok || !payload.success) throw new Error("Không gửi được yêu cầu. Hãy thử lại.");
        delete actionIds.current[userId];
        done++;
        setSelected((current) => current.filter((id) => id !== userId));
      }
      setMessage(`Đã gửi ${done} yêu cầu. Đang chờ game xác nhận.`);
    } catch (error) {
      setMessage(`Đã gửi ${done}/${targets.length} yêu cầu. ${error instanceof Error ? error.message : "Lỗi kết nối."} Có thể thử lại các người còn được chọn.`);
    } finally {
      setRecorded(done);
      setBusy(false);
      router.refresh();
    }
  }

  return <section aria-labelledby="room-players-heading" className="panel mt-5 p-5">
    <h2 id="room-players-heading" className="admin-section-title mb-2">{title}</h2>
    {players.length === 0 ? <p className="muted text-sm">Chưa có danh sách thành viên.</p> :
      <ul className="divide-y divide-[var(--line)]">
        {players.map(player => {
          const name = playerName(player);
          const decision = history.find(entry => entry.action === "KICK_PLAYER" && entry.targetUserId === player.userId);
          const selectable = active && eligible.some(item => item.userId === player.userId);
          return <li key={player.userId} className="grid grid-cols-[auto_minmax(0,1fr)] items-start gap-x-3 gap-y-2 py-3 md:grid-cols-[auto_minmax(0,1fr)_minmax(0,1.15fr)_minmax(0,1fr)]">
            {active ? <input type="checkbox" className="mt-1" aria-label={"Chọn " + name} checked={selected.includes(player.userId)} disabled={!selectable || busy}
              onChange={event => setSelected(current => event.target.checked ? [...current, player.userId] : current.filter(id => id !== player.userId))} />
              : <span className="w-3" aria-hidden="true" />}
            <div className="min-w-0">
              <Link className="admin-link break-words text-sm font-semibold" href={"/admin/users/" + player.userId}>{name}</Link>
              <p className="muted mt-1 text-xs">{player.userId === hostUserId ? "Chủ phòng" : "Người chơi"}</p>
            </div>
            <div className="col-start-2 min-w-0 text-sm md:col-start-3">
              <ConnectionStatus player={player} active={active} inMatch={status === "InMatch" || player.participated}
                kickConfirmed={!!decision?.hostExecutedAtUtc} />
              {player.hadGameplayDisconnect && <p className="mt-1 text-xs text-amber-300">Có gián đoạn trong trận</p>}
            </div>
            <details className="muted col-start-2 min-w-0 text-xs md:col-start-4">
              <summary className="cursor-pointer">Chi tiết kết nối</summary>
              {decision?.hostExecutedAtUtc && <p className="mt-1">Chủ phòng đã xác nhận lúc {formatDate(decision.hostExecutedAtUtc)}</p>}
              <dl className="mt-1 space-y-1">
                <div><dt className="inline">Tham gia trận · </dt><dd className="inline">{player.participated ? "Có" : "Chưa"}</dd></div>
                <div><dt className="inline">Vào phòng · </dt><dd className="inline">{formatDate(player.boundAtUtc)}</dd></div>
                {active && !player.kickedAtUtc && !player.disconnectedAtUtc && <div>
                  <dt className="inline">Tín hiệu phòng gần nhất · </dt>
                  <dd className="inline">{player.lastRoomSignalAtUtc ? formatDate(player.lastRoomSignalAtUtc) : "Chưa ghi nhận"}</dd>
                </div>}
                <div><dt className="inline">Cập nhật thành viên · </dt><dd className="inline">{formatDate(player.lastSeenAtUtc)}</dd></div>
                <div><dt className="inline">Rời phòng · </dt><dd className="inline">{formatDate(player.disconnectedAtUtc)}</dd></div>
              </dl>
            </details>
            {!player.displayName && !player.username && <details className="muted col-start-2 min-w-0 text-xs">
              <summary>Chi tiết kỹ thuật</summary>
              <p className="break-all">Mã tài khoản · {player.userId}</p>
            </details>}
          </li>;
        })}
      </ul>}
    {active && selected.length > 0 && <div className="mt-5 grid max-w-xl gap-3">
      <label className="admin-field">Lý do mời ra khỏi phòng (10–500 ký tự)<textarea className="input min-h-24" value={reason} maxLength={500} onChange={(event) => setReason(event.target.value)} disabled={busy} /></label>
      <button className="button button-secondary justify-self-start" type="button" onClick={kickSelected} disabled={busy || selected.length === 0}>{busy ? "Đang xử lý…" : `Mời ${selected.length} người đã chọn ra khỏi phòng`}</button>
      {selected.includes(hostUserId) && <p className="text-sm text-amber-200">Chủ phòng sẽ rời sau khi game bàn giao phòng cho người khác.</p>}
    </div>}
    {message && <p role="status" className="mt-3 text-sm text-amber-200">{message}</p>}
    {recorded > 0 && <Link className="admin-link mt-2 inline-block text-sm" href={historyHref}>Xem lịch sử can thiệp</Link>}
    {confirmation}
  </section>;
}
