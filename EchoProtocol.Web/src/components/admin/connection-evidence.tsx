import type { AdminMatch, AdminUser } from "@/lib/types/admin";
import { formatAdminDate } from "@/lib/utils/format";
import { StatusBadge } from "@/components/ui/status-badge";

export const adminRoomClosePending = "Đã đóng trên hệ thống · Chưa có xác nhận từ chủ phòng";

export const unconfirmedKick = "Phiên đã kết thúc · Chưa xác nhận mời ra";

export function roomAckWaitMs(closedAtUtc: string, observedAtUtc: string) {
  const age = Date.parse(observedAtUtc) - Date.parse(closedAtUtc);
  return Number.isFinite(age) ? Math.max(0, 30_000 - Math.max(0, age)) : 0;
}

export function roomExpired(leaseExpiresAtUtc: string | undefined, observedAtUtc: string) {
  return !!leaseExpiresAtUtc && Date.parse(leaseExpiresAtUtc) <= Date.parse(observedAtUtc);
}

export function RoomStatus({ room, observedAtUtc }: {
  room: {
    closedAtUtc: string | null; activatedAtUtc: string | null; leaseExpiresAtUtc?: string;
    matchInProgress?: boolean | null; adminCloseRequested?: boolean | null; hostExecutedAtUtc?: string | null;
  };
  observedAtUtc: string;
}) {
  if (room.closedAtUtc && room.adminCloseRequested && !room.hostExecutedAtUtc) {
    return roomAckWaitMs(room.closedAtUtc, observedAtUtc)
      ? <StatusBadge status="PENDING" label={adminRoomClosePending} />
      : <StatusBadge status="CLOSED" label="Đã đóng · Thiếu xác nhận từ chủ phòng" />;
  }
  if (room.closedAtUtc) return <StatusBadge status="CLOSED" />;
  if (roomExpired(room.leaseExpiresAtUtc, observedAtUtc)) {
    return <StatusBadge status="EXPIRED" label="Phòng đã hết hạn" />;
  }
  if (!room.activatedAtUtc) return <StatusBadge status="PENDING" label="Đang mở phòng" />;
  return room.matchInProgress ? <StatusBadge status="InMatch" /> : <StatusBadge status="OPEN" label="Đang mở" />;
}

export function MatchStatus({ match }: { match: AdminMatch }) {
  if (match.wasStopped) return <StatusBadge status="Stopped" />;
  if (match.status !== "Ended" && !match.isLive) return <StatusBadge status="EXPIRED" label="Không còn hoạt động" />;
  return <StatusBadge status={match.status} />;
}

export function accountStatusLabel(status: string) {
  return status === "ACTIVE" ? "Bình thường" : status === "LOCKED" ? "Đã khóa" : "Chưa rõ";
}

export function playerGameActivity(user: AdminUser) {
  if (user.role !== "PLAYER") return { connection: "—", lastActivity: "—" };
  const times = [user.lastGameHeartbeatAtUtc, user.lastSessionActivityAtUtc]
    .filter((value): value is string => !!value && Number.isFinite(Date.parse(value)));
  const last = times.sort((a, b) => Date.parse(b) - Date.parse(a))[0];
  return {
    connection: user.isConnectedToSession || user.hasRecentGameHeartbeat ? "Online" : "Offline",
    lastActivity: formatAdminDate(last),
  };
}
