import { matchConnectionLabels } from "@/lib/utils/match-connection-events";
import Link from "next/link";
import type { ReactNode } from "react";
import { salvageBuiltinVersion } from "@/lib/utils/match-configuration";
import { CopyReference } from "@/components/admin/copy-reference";
import { PageHeader, Panel } from "@/components/ui/panel";
import { RoomCloseRefresh } from "./close-room-form";
import { MatchStatus, RoomStatus, roomAckWaitMs } from "@/components/admin/connection-evidence";
import { matchDifficultyLabel, matchMapLabel, matchModeLabel } from "@/lib/utils/game-labels";
import { adminApi } from "@/lib/api/server-api";
import { BackendApiError } from "@/lib/errors";
import { ModerationPanel } from "@/components/admin/moderation-panel";
import { KickPlayersPanel } from "@/components/admin/kick-players-panel";
import { AdaptiveMatchPanel } from "@/components/admin/adaptive-match-panel";
import { formatAdminDate, formatNumber, queryString } from "@/lib/utils/format";

const outcomes: Record<string, string> = { WIN: "Thắng", LOSE: "Thua" };
const profileStates: Record<string, string> = {
  PENDING: "Đang chờ", PROCESSING: "Đang xử lý", COMPLETED: "Đã xử lý", FAILED: "Cần kiểm tra",
};


function Field({ title, children }: { title: string; children: ReactNode }) {
  return <div className="min-w-0"><dt className="muted text-sm">{title}</dt><dd className="mt-1 break-words">{children}</dd></div>;
}

export async function MatchDetailContent({ matchId, backHref, fromJobs = false }: {
  matchId: string; backHref: string; fromJobs?: boolean;
}) {
  const [{ match, players, connectionEvents = [], moreConnectionEvents }, history, adaptive] = await Promise.all([
    adminApi.match(matchId), adminApi.moderationHistory(matchId), adminApi.matchAdaptive(matchId),
  ]);
  const [room, adminNames] = await Promise.all([
    match.roomSessionId ? adminApi.room(match.roomSessionId).catch(error => {
      if (error instanceof BackendApiError && error.status === 404) return null;
      throw error;
    }) : null,
    adminApi.moderationAdminNames(history),
  ]);
  const flagged = history.find(item => item.action === "FLAG_MATCH" || item.action === "CLEAR_MATCH")?.action === "FLAG_MATCH";
  const actions = [
    flagged ? "CLEAR_MATCH" : "FLAG_MATCH",
    ...(match.isLive ? ["STOP_MATCH"] : []),
  ] as Array<"FLAG_MATCH" | "CLEAR_MATCH" | "STOP_MATCH">;
  const salvage = match.mapId === "Salvage_SciFi";
  const source = adaptive.baseline?.source ?? match.balanceSource;
  const version = adaptive.baseline?.version ?? match.balanceVersion;
  const salvageRules = match.salvageRulesVersion;
  const configuration = salvage
    ? salvageRules && salvageRules !== salvageBuiltinVersion ? "Cấu hình từ Web" : "Mặc định trong game"
    : source === "REMOTE_FIXED" ? "Cấu hình từ Web"
      : source === "LOCAL" ? "Mặc định trong game" : null;
  const resolvedConfig = match.startedAtUtc ? configuration ?? "Chưa ghi nhận" : "Chưa chốt cấu hình";
  const reward = match.rewardStatus?.toLowerCase();
  const duration = match.durationSeconds;
  const durationText = duration == null ? "—" : duration < 60 ? `${duration} giây`
    : `${Math.floor(duration / 60)} phút${duration % 60 ? ` ${duration % 60} giây` : ""}`;
  const scope = match.mapId
    ? [matchMapLabel(salvage ? "SciFi" : match.mapId), matchModeLabel(match.mapId), !salvage && match.difficulty && matchDifficultyLabel(match.difficulty)].filter(Boolean).join(" · ")
    : undefined;
  const now = new Date().toISOString();
  const playerNames = new Map(players.map(player => [player.userId, player.displayName || player.username]));

  return <>
    <Link className="admin-link mb-4 inline-block" href={backHref}>← {fromJobs ? "Hồ sơ AI cần kiểm tra" : "Phòng và trận đấu"}</Link>
    <PageHeader title="Chi tiết trận đấu" description={scope} />
    <Panel>
      <dl className="grid grid-cols-2 gap-4 xl:grid-cols-3">
        <Field title="Trạng thái trận"><MatchStatus match={match} /></Field>
        <Field title="Kết quả">{match.outcome ? outcomes[match.outcome] ?? "Chưa rõ" : match.status === "Ended" ? "Chưa có kết quả" : "Chưa kết thúc"}</Field>
        <Field title="Phần thưởng">{reward === "completed" ? "Đã xử lý" : reward === "pending" ? "Chờ xử lý" : "—"}</Field>
        <Field title="Thời lượng">{durationText}</Field>
        <Field title="Người chơi">{formatNumber(match.playerCount)}</Field>
        <Field title="Chủ phòng"><Link className="admin-link" href={`/admin/users/${match.hostUserId}`}>{match.hostUsername || "Xem chủ phòng"}</Link></Field>
      </dl>
      <details className="mt-4 border-t border-[var(--line)] pt-3">
        <summary className="admin-link cursor-pointer text-sm">Thời gian và cấu hình trận</summary>
        <dl className="mt-3 grid grid-cols-2 gap-3 xl:grid-cols-4">
          <Field title="Bắt đầu">{formatAdminDate(match.startedAtUtc)}</Field>
          {match.endedAtUtc && <Field title="Kết thúc">{formatAdminDate(match.endedAtUtc)}</Field>}
          <Field title="Cấu hình trận">{resolvedConfig}</Field>
          {adaptive.profile && <Field title="Cập nhật hồ sơ AI">{profileStates[adaptive.profile.status] ?? "Chưa rõ"}</Field>}
        </dl>
      </details>
      {match.wasStopped && room?.adminCloseRequested && room.closedAtUtc && <div className="mt-4 flex flex-wrap items-center gap-3 text-sm">
        <RoomStatus room={room} observedAtUtc={now} />
        {room.hostExecutedAtUtc
          ? <span>Chủ phòng đã xác nhận lúc {formatAdminDate(room.hostExecutedAtUtc)}</span>
          : <RoomCloseRefresh remainingMs={roomAckWaitMs(room.closedAtUtc, now)} />}
      </div>}
      {room && <Link className="admin-link mt-4 inline-block text-sm"
        href={`/admin/rooms/${room.roomInstanceId}${queryString({ from: "/admin/matches?tab=rooms" })}`}>Xem phòng · {room.fusionSessionName}</Link>}
    </Panel>
    <KickPlayersPanel matchId={matchId} status={match.status} hostUserId={match.hostUserId}
      closed={!match.isLive} players={players} history={history} title="Người chơi trong trận" />
    {match.startedAtUtc && <Panel className="mt-4">
      <h2 className="admin-section-title">Rời trận và kết nối lại</h2>
      {connectionEvents.length === 0 ? <p className="muted mt-2 text-sm">Chưa ghi nhận bằng chứng rời trận, kết nối lại hoặc bàn giao chủ phòng.</p>
        : <ul className="mt-2 divide-y divide-[var(--line)]">
          {connectionEvents.map(event => {
            const entry = Object.hasOwn(matchConnectionLabels, event.kind) ? matchConnectionLabels[event.kind] : undefined;
            return <li key={event.userId + event.eventId} className="flex flex-wrap items-start justify-between gap-x-4 gap-y-1 py-3">
              <div className="min-w-0">
                <p className={entry?.warning ? "operation-warning font-semibold" : "font-semibold"}>{entry?.text ?? "Thay đổi kết nối"}</p>
                <p className="muted mt-1 break-words text-sm">{playerNames.get(event.userId) || "Người chơi"} · {entry?.reported ? "Máy người chơi báo" : "Hệ thống ghi nhận"}</p>
              </div>
              <time className="muted text-sm tabular-nums" dateTime={event.recordedAtUtc}>{formatAdminDate(event.recordedAtUtc)}</time>
            </li>;
          })}
        </ul>}
      {moreConnectionEvents && <p className="muted mt-2 text-sm">Hiển thị 100 sự kiện gần nhất.</p>}
    </Panel>}
    <ModerationPanel key={matchId} targetId={matchId} targetLabel={match.fusionSessionName || "Trận đang xem"}
      actions={actions} matchLive={match.isLive} hasRoom={!!match.roomSessionId} history={history} usernames={Object.fromEntries(players.map(player => [player.userId, player.username]))}
      adminNames={adminNames} />
    {(adaptive.profile || adaptive.baseline || adaptive.preMatch.length > 0 || adaptive.decisions.length > 0 ||
      adaptive.teamProfile || adaptive.evidence || adaptive.sourceStatus) &&
      <AdaptiveMatchPanel audit={adaptive} matchId={matchId} />}
    <details className="panel mt-4 rounded-lg p-4">
      <summary className="cursor-pointer font-semibold">Chi tiết kỹ thuật</summary>
      <CopyReference label="Mã trận" value={match.matchId} alwaysVisible />
      <p className="muted mt-2 text-sm">Thời hạn điều phối · {formatAdminDate(match.leaseExpiresAtUtc)}</p>
      {match.mapId && <p className="muted break-words text-sm">Mã bản đồ · {match.mapId}</p>}
      {match.difficulty && <p className="muted break-words text-sm">Mã độ khó · {match.difficulty}</p>}
      {(salvage ? salvageRules : version) && <p className="muted break-words text-sm">Mã cấu hình · {salvage ? salvageRules : version}</p>}
    </details>
  </>;
}
