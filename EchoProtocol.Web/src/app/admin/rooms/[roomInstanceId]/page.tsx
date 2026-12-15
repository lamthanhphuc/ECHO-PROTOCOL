import Link from "next/link";
import { notFound, redirect } from "next/navigation";
import { CloseRoomForm, RoomCloseRefresh } from "@/components/admin/close-room-form";
import { RoomStatus, roomAckWaitMs, roomExpired } from "@/components/admin/connection-evidence";
import { KickPlayersPanel } from "@/components/admin/kick-players-panel";
import { CopyReference } from "@/components/admin/copy-reference";
import { PageHeader, Panel } from "@/components/ui/panel";
import { adminApi } from "@/lib/api/server-api";
import { formatAdminDate, listReturnHref, param, queryString } from "@/lib/utils/format";

export default async function RoomPage({ params, searchParams }: {
  params: Promise<{ roomInstanceId: string }>;
  searchParams: Promise<{ matchId?: string | string[]; from?: string | string[] }>;
}) {
  const { roomInstanceId } = await params;
  const query = await searchParams;
  const backHref = listReturnHref("/admin/matches", query.from);
  const requestedMatch = param(query.matchId);
  if (requestedMatch) {
    const { match } = await adminApi.match(requestedMatch);
    if (match.roomSessionId !== roomInstanceId) notFound();
    redirect(`/admin/matches/${encodeURIComponent(requestedMatch)}${queryString({ from: backHref })}`);
  }

  const room = await adminApi.room(roomInstanceId);
  const now = new Date().toISOString();
  const expired = roomExpired(room.leaseExpiresAtUtc, now);
  const currentMatchId = room.matchPublished ? room.currentMatchId : null;
  const currentMatchHref = currentMatchId ? `/admin/matches/${currentMatchId}${queryString({ from: backHref })}` : null;
  const current = currentMatchId ? await Promise.all([
    adminApi.match(currentMatchId), adminApi.moderationHistory(currentMatchId),
  ]) : null;
  return <>
    <Link className="admin-link mb-4 inline-block" href={backHref}>← Phòng và trận đấu</Link>
    <PageHeader title={room.fusionSessionName} eyebrow="Phòng" />
    <Panel>
      <dl className="grid grid-cols-2 gap-4 lg:grid-cols-4">
        <div><dt className="muted text-sm">Trạng thái phòng</dt>
          <dd className="mt-1"><RoomStatus room={room} observedAtUtc={now} /></dd></div>
        <div><dt className="muted text-sm">Chủ phòng</dt>
          <dd className="mt-1"><Link className="admin-link break-words" href={`/admin/users/${room.hostUserId}`}>{room.hostUsername || "Xem chủ phòng"}</Link></dd></div>
        <div><dt className="muted text-sm">Ngày tạo</dt><dd className="mt-1">{formatAdminDate(room.createdAtUtc)}</dd></div>
        {room.closedAtUtc && <div><dt className="muted text-sm">Đã đóng lúc</dt><dd className="mt-1">{formatAdminDate(room.closedAtUtc)}</dd></div>}
      </dl>
      {room.closedAtUtc && <div className="mt-3 space-y-1 text-sm">
        {room.hostExecutedAtUtc && <p>Chủ phòng đã xác nhận lúc {formatAdminDate(room.hostExecutedAtUtc)}</p>}
        {room.adminCloseRequested && !room.hostExecutedAtUtc && <RoomCloseRefresh remainingMs={roomAckWaitMs(room.closedAtUtc, now)} />}
        <p>{room.adminCloseRequested ? "Đã đóng theo yêu cầu quản trị."
          : room.closeReason === "HOST_LEFT" ? "Chủ phòng đã rời phòng."
          : room.closeReason === "ROOM_LEASE_EXPIRED" ? "Phòng hết thời gian chờ kết nối."
          : "Phòng đã đóng."}</p>
      </div>}
      <div className="mt-4 flex flex-wrap items-center gap-3 text-sm">
        {currentMatchHref && <Link className="admin-link" href={currentMatchHref}>{current?.[0].match.isLive ? "Xem trận hiện tại" : "Xem trận gần nhất"}</Link>}
        <Link className="admin-link" href={"/admin/matches" + queryString({ tab: "matches", roomInstanceId })}>Lịch sử trận của phòng</Link>
        {!room.closedAtUtc && !expired && <CloseRoomForm roomInstanceId={roomInstanceId} roomName={room.fusionSessionName} />}
      </div>
    </Panel>
    {currentMatchHref && current && current[0].match.roomSessionId === roomInstanceId ? <KickPlayersPanel matchId={current[0].match.matchId}
      status={current[0].match.status} hostUserId={room.hostUserId} closed={!current[0].match.isLive || expired}
      players={current[0].players} history={current[1]} historyHref={currentMatchHref + "#moderation-history"} /> :
      <Panel className="mt-4"><h2 className="admin-section-title">Thành viên trong phòng</h2>
        <p className="muted mt-1 text-sm">Chưa có danh sách thành viên.</p>
      </Panel>}
    <details className="panel mt-4 rounded-lg p-4">
      <summary className="cursor-pointer font-semibold">Chi tiết kỹ thuật</summary>
      <CopyReference label="Mã định danh phòng" value={roomInstanceId} alwaysVisible />
      <dl className="mt-3 grid gap-3 text-sm sm:grid-cols-2">
        <div><dt className="muted">Kết nối Photon</dt><dd>Chưa xác minh</dd></div>
        <div><dt className="muted">Khu vực</dt><dd>{room.actualRegion || (room.region === "auto" ? "Tự động" : room.region)}</dd></div>
        <div><dt className="muted">Thời hạn giữ phòng</dt><dd>{formatAdminDate(room.leaseExpiresAtUtc)}</dd></div>
        {room.closeReason && <div><dt className="muted">Lý do đóng</dt><dd className="break-words">{room.closeReason}</dd></div>}
      </dl>
    </details>
  </>;
}
