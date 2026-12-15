import Link from "next/link";
import { MatchStatus, RoomStatus } from "@/components/admin/connection-evidence";
import { operationLabels } from "@/components/admin/report-filters";
import { RoomActivityPanel, roomReportPeriods } from "@/components/admin/room-activity-panel";
import { TableFilterPopover } from "@/components/admin/table-filter-popover";
import { EmptyState } from "@/components/ui/empty-state";
import { PageHeader, Panel } from "@/components/ui/panel";
import { Pagination } from "@/components/ui/pagination";
import { RecordCell, RecordTable } from "@/components/ui/record-table";
import { VietnamDateInput } from "@/components/ui/vietnam-date-input";
import { adminApi } from "@/lib/api/server-api";
import { BackendApiError } from "@/lib/errors";
import type { SearchParams } from "@/lib/types/common";
import { difficultyLabel, mapLabel, matchDifficultyLabel, matchMapLabel, matchModeLabel } from "@/lib/utils/game-labels";
import { formatAdminDate, formatNumber, param, queryString } from "@/lib/utils/format";
import { normalizeCalendarDate, validCalendarDate } from "@/lib/utils/vietnam-time";

const path = "/admin/matches";
const guid = /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i;
const statuses = [["Lobby", "Phòng chờ"], ["InMatch", "Đang diễn ra"], ["Ended", "Đã kết thúc"]];
const outcomes = [["WIN", "Thắng"], ["LOSE", "Thua"]];
const matchFilters = [
  { name: "statuses", label: "Trạng thái trận", options: statuses },
  { name: "maps", label: "Bản đồ", options: ["SciFi", "Scene_A", "Scene_B", "Salvage_SciFi"].map(map => [map, mapLabel(map)]) },
  { name: "difficulties", label: "Độ khó", options: ["EASY", "NORMAL", "HARD"].map(level => [level, difficultyLabel(level)]) },
  { name: "playerCounts", label: "Số người chơi", options: ["1", "2", "3", "4"].map(value => [value, value]) },
  { name: "outcomes", label: "Kết quả", options: outcomes },
];
const reportLabels: Record<string, string> = {
  operations: "Vận hành · Tất cả trận đã bắt đầu",
  officialStarts: "Thống kê chính thức · Theo ngày bắt đầu",
  officialResults: "Thống kê chính thức · Theo ngày ghi kết quả",
};
const dateFields = [
  ["startedFrom", "Bắt đầu từ ngày"], ["startedTo", "Bắt đầu đến ngày"],
  ["endedFrom", "Kết thúc từ ngày"], ["endedTo", "Kết thúc đến ngày"],
] as const;

export default async function MatchesPage({ searchParams }: { searchParams: Promise<SearchParams> }) {
  const raw = await searchParams;
  const reportScope = param(raw.reportScope);
  const operationState = param(raw.operationState);
  const observedAtUtc = reportScope ? param(raw.observedAtUtc) : "";
  const legacyMatch = ["reportScope", "matchId", "roomInstanceId", "userId", "flaggedOnly", "missingResultOnly", "liveOnly", "status"]
    .some(name => !!param(raw[name])) || matchFilters.some(({ name }) => !!param(raw[name]))
    || dateFields.some(([name]) => !!param(raw[name])) || guid.test(param(raw.search))
    || (!param(raw.view) && (Number(param(raw.page)) > 1));
  const tab = param(raw.tab) === "matches" ? "matches" : param(raw.tab) === "rooms" || param(raw.view) === "rooms" || !legacyMatch
    ? "rooms" : "matches";
  const roomsTab = tab === "rooms";
  const search = (param(raw.search) || (!roomsTab && param(raw.matchId)) || param(raw.roomCode)).trim().slice(0, 128);
  const roomsOnly = param(raw.activeOnly) === "true" || param(raw.view) === "rooms";
  const requestedRoomDays = Number(param(raw.roomDays));
  const roomDays = roomReportPeriods.includes(requestedRoomDays) ? requestedRoomDays : 30;
  const roomPeriod = roomDays === 30 ? "" : String(roomDays);
  const liveOnly = param(raw.liveOnly) === "true";
  const flaggedOnly = param(raw.flaggedOnly) === "true";
  const missingResultOnly = param(raw.missingResultOnly) === "true";
  const userId = param(raw.userId).trim();
  const roomInstanceId = param(raw.roomInstanceId).trim();
  const matchId = roomsTab || !guid.test(search) ? "" : search;
  const roomCode = matchId ? param(raw.roomCode).trim() : search;
  const getSelected = (name: string, options: string[][]) => {
    const values = (Array.isArray(raw[name]) ? raw[name].join(",") : param(raw[name])).split(",");
    return options.filter(([value]) => values.includes(value)).map(([value]) => value);
  };
  const activeFilters = Object.fromEntries(matchFilters.map(({ name, options }) => [name, getSelected(name, options)]));
  const legacyStatus = param(raw.status);
  const combinedStatus = statuses.some(([value]) => value === legacyStatus) ? legacyStatus : "";
  const separateStatus = combinedStatus && activeFilters.statuses.length > 0 && !activeFilters.statuses.includes(combinedStatus);
  if (combinedStatus && !separateStatus) activeFilters.statuses = [combinedStatus];

  const dates = Object.fromEntries(dateFields.map(([name]) => [name, normalizeCalendarDate(param(raw[name]))]));
  const dateErrors = Object.fromEntries(Object.entries(dates).filter(([name, value]) => value &&
    (!validCalendarDate(value) || value === (name.endsWith("From") ? "0001-01-01" : "9999-12-31")))
    .map(([name]) => [name, "Chọn ngày hợp lệ."]));
  if (!dateErrors.startedFrom && !dateErrors.startedTo && dates.startedTo && dates.startedFrom > dates.startedTo) dateErrors.startedTo = "Chọn ngày đến sau hoặc bằng ngày từ.";
  if (!dateErrors.endedFrom && !dateErrors.endedTo && dates.endedTo && dates.endedFrom > dates.endedTo) dateErrors.endedTo = "Chọn ngày đến sau hoặc bằng ngày từ.";
  const invalidId = [userId, roomInstanceId, param(raw.matchId)].some(value => value && !guid.test(value));
  const invalid = !roomsTab && (invalidId || Object.keys(dateErrors).length > 0);
  const page = Math.min(100000, Math.max(1, parseInt(param(raw.page), 10) || 1));
  const filterParams = Object.fromEntries(Object.entries(activeFilters).map(([name, values]) => [name, values.join(",")]));
  if (!roomsTab && ((reportScope && !Object.hasOwn(reportLabels, reportScope)) ||
    (operationState && (reportScope !== "operations" || !Object.hasOwn(operationLabels, operationState))) ||
    (observedAtUtc && !Number.isFinite(Date.parse(observedAtUtc))))) {
    return <Panel><p role="alert">Phạm vi báo cáo không hợp lệ.</p></Panel>;
  }
  const scope: Record<string, string> = roomsTab ? { tab, search, activeOnly: roomsOnly ? "true" : "", roomDays: roomPeriod } : { tab, search, reportScope, observedAtUtc,
    userId, roomInstanceId, operationState, roomCode: matchId ? roomCode : "", flaggedOnly: flaggedOnly ? "true" : "",
    missingResultOnly: missingResultOnly ? "true" : "", liveOnly: liveOnly ? "true" : "",
    status: separateStatus ? combinedStatus : "", ...filterParams, ...dates };
  const explicitScope = { reportScope, operationState, observedAtUtc, roomInstanceId, liveOnly: scope.liveOnly, missingResultOnly: scope.missingResultOnly };
  const from = path + queryString({ ...scope, page: !roomsTab && page > 1 ? page : undefined });
  const [rooms, roomReport] = roomsTab ? await Promise.all([
    adminApi.rooms(queryString({ roomCode: search, activeOnly: scope.activeOnly })),
    adminApi.roomActivity(roomDays).catch(error => {
      if (error instanceof BackendApiError && error.status !== 403) return null;
      throw error;
    }),
  ]) : [[], null] as const;
  const result = !roomsTab && !invalid ? await adminApi.matches(queryString({
    page, pageSize: 20, reportScope, operationState, observedAtUtc, matchId, roomCode, roomInstanceId, userId,
    liveOnly: scope.liveOnly, flaggedOnly: scope.flaggedOnly, missingResultOnly: scope.missingResultOnly,
    status: scope.status, ...filterParams, ...dates,
  })) : null;
  const filterLabels = (roomsTab ? [roomsOnly && "Phòng đang mở"] : [
    reportScope && reportLabels[reportScope],
    operationState && operationLabels[operationState],
    observedAtUtc && "Đến " + formatAdminDate(observedAtUtc),
    liveOnly && "Đang hoạt động", flaggedOnly && "Cần kiểm tra", missingResultOnly && "Chưa có kết quả",
    userId && "Theo người chơi đã chọn",
    (roomInstanceId || (matchId && roomCode)) && "Theo phòng đã chọn",
    ...matchFilters.flatMap(({ name, options }) => options.filter(([value]) => activeFilters[name].includes(value)).map(([, label]) => label)),
    ...dateFields.filter(([name]) => dates[name]).map(([name, label]) => `${label} ${dates[name].split("-").reverse().join("/")}`),
  ]).filter((label): label is string => Boolean(label));
  const waiting = roomsTab ? null : await adminApi.profileJobs("?status=waiting&pageSize=1").catch(error => {
    if (error instanceof BackendApiError && error.status !== 403) return null;
    throw error;
  });
  const filtering = Boolean(search || filterLabels.length);
  const now = new Date().toISOString();

  return <>
    <PageHeader title="Phòng và trận đấu" />
    <nav className="operation-tabs" aria-label="Mục phòng và trận đấu">
      <Link href={path + "?tab=rooms"} className="portal-nav-link" aria-current={roomsTab ? "page" : undefined}>Phòng</Link>
      <Link href={path + "?tab=matches"} className="portal-nav-link" aria-current={!roomsTab ? "page" : undefined}>Trận đấu</Link>
    </nav>
    {roomsTab && <RoomActivityPanel report={roomReport} days={roomDays} scope={scope} />}
    <Panel className="operation-filters mb-4">
      <div className="flex flex-wrap items-center gap-2">
        <form action={path} className="flex min-w-0 flex-[1_1_18rem] flex-wrap gap-2">
          {Object.entries(scope).filter(([name, value]) => name !== "search" && value)
            .map(([name, value]) => <input key={name} name={name} value={value} type="hidden" />)}
          <input className="input min-w-0 flex-1" name="search" aria-label={roomsTab ? "Mã phòng" : "Mã trận hoặc mã phòng"}
            placeholder={roomsTab ? "Mã phòng" : "Mã trận hoặc mã phòng"} defaultValue={search} maxLength={128} />
          <button className="button" type="submit">Tìm kiếm</button>
        </form>
        <TableFilterPopover id="operations-filters" label={roomsTab ? "Phòng" : "Trận đấu"} triggerLabel="Bộ lọc"
          active={filterLabels.length > 0} error={invalid} wide={!roomsTab}>
          <form className={roomsTab ? "grid gap-3" : "match-filter-form grid gap-3"} action={path}>
            <input type="hidden" name="tab" value={tab} />
            {roomsTab && roomPeriod && <input type="hidden" name="roomDays" value={roomPeriod} />}
            {(roomsTab || matchId) && search && <input type="hidden" name="search" value={search} />}
            {roomsTab ? <label className="flex items-center gap-2 text-sm">
              <input type="checkbox" name="activeOnly" value="true" defaultChecked={roomsOnly} /> Chỉ phòng đang mở
            </label> : <div className="match-filter-fields grid gap-3">
              {Object.entries({ ...explicitScope, flaggedOnly: flaggedOnly ? "true" : "" }).filter(([, value]) => value)
                .map(([name, value]) => <input key={name} type="hidden" name={name} value={value} />)}
              <div className="grid gap-3 lg:grid-cols-3">
                {matchFilters.map(({ name, label, options }) => <fieldset key={name} className="grid min-w-0 content-start gap-1">
                  <legend className="font-semibold">{label}</legend>
                  {options.map(([value, text]) => <label key={value} className="flex items-start gap-2 text-sm">
                    <input className="mt-1 shrink-0" type="checkbox" name={name} value={value} defaultChecked={activeFilters[name].includes(value)} />
                    {text}
                  </label>)}
                </fieldset>)}
              </div>
              <details open={Boolean(userId || (matchId && roomCode) || Object.values(dates).some(Boolean))}>
                <summary className="admin-link cursor-pointer text-sm">Lọc theo mã và ngày</summary>
                <div className="mt-2 grid gap-3 lg:grid-cols-2">
                  <label className="admin-field">Mã phòng
                    <input className="input" name={matchId ? "roomCode" : "search"} defaultValue={roomCode} maxLength={128} />
                  </label>
                  <label className="admin-field">Mã người chơi
                    <input className="input" name="userId" defaultValue={userId} maxLength={36} />
                  </label>
                  {dateFields.map(([name, label]) => <VietnamDateInput key={name} name={name} label={label}
                    value={dates[name]} error={dateErrors[name]} />)}
                </div>
              </details>
            </div>}
            <div className={roomsTab ? undefined : "match-filter-actions"}>
              <button className="button">Áp dụng bộ lọc</button>
            </div>
          </form>
        </TableFilterPopover>
        {!roomsTab && <Link className="admin-link text-sm" aria-current={flaggedOnly ? "true" : undefined} href={path + queryString({
          ...scope, flaggedOnly: flaggedOnly ? "" : "true",
        })}>Trận cần kiểm tra</Link>}
        {!roomsTab && <Link className="admin-link text-sm" href={path + "/profile-jobs"}>Hồ sơ AI cần kiểm tra</Link>}
        {waiting && waiting.totalItems > 0 && <Link className="admin-link text-sm" href={path + "/profile-jobs?status=waiting"}>
          {formatNumber(waiting.totalItems)} trận chờ dữ liệu từ 5 phút
        </Link>}
        {filtering && <Link href={path + queryString({ tab, roomDays: roomsTab ? roomPeriod : undefined })} className="admin-link text-sm">Xóa bộ lọc</Link>}
      </div>
      {filterLabels.length > 0 && <ul aria-label="Bộ lọc đang dùng" className="mt-3 flex flex-wrap gap-2">
        {filterLabels.map(label => <li key={label} className="operation-filter-label">{label}</li>)}
      </ul>}
    </Panel>
    {invalid ? <EmptyState title={invalidId ? "Mã tra cứu không hợp lệ" : "Kiểm tra khoảng ngày"} /> : roomsTab ? <>
      <div className="operation-list-heading">
        <h2 className="admin-section-title">Danh sách phòng</h2>
        <p className="muted text-sm">{rooms.length === 100 ? "100 phòng gần nhất" : `${formatNumber(rooms.length)} phòng phù hợp`}</p>
      </div>
      {!rooms.length ? <EmptyState title="Không có phòng phù hợp" /> :
        <RecordTable label="Phòng" headings={["Mã phòng", "Trạng thái phòng", "Chủ phòng", "Ngày tạo"]}>
          {rooms.map(room => <tr role="row" key={room.roomInstanceId}>
            <RecordCell label="Mã phòng"><Link className="admin-link break-words font-semibold" href={`/admin/rooms/${room.roomInstanceId}${queryString({ from })}`}>{room.fusionSessionName}</Link></RecordCell>
            <RecordCell label="Trạng thái phòng"><RoomStatus room={room} observedAtUtc={now} /></RecordCell>
            <RecordCell label="Chủ phòng">{room.hostUsername || "—"}</RecordCell>
            <RecordCell label="Ngày tạo">{formatAdminDate(room.createdAtUtc)}</RecordCell>
          </tr>)}
        </RecordTable>}
    </> : result && <>
      <div className="operation-list-heading">
        <h2 className="admin-section-title">Danh sách trận đấu</h2>
        {typeof result.totalItems === "number" && <p className="muted text-sm">{formatNumber(result.totalItems)} trận phù hợp</p>}
      </div>
      {result.items.length === 0 ? <EmptyState title="Không có trận phù hợp" /> :
        <RecordTable label="Trận đấu" headings={["Phòng / trận", "Bản đồ và chế độ", "Người chơi", "Trạng thái trận", "Kết quả", "Bắt đầu"]}>
          {result.items.map(match => <tr role="row" key={match.matchId}>
            <RecordCell label="Phòng / trận"><Link className="admin-link break-words font-semibold" href={`/admin/matches/${match.matchId}${queryString({ from })}`}>{match.fusionSessionName || "Mở trận"}</Link>
              {match.hostUsername && <p className="muted text-xs">{match.hostUsername}</p>}</RecordCell>
            <RecordCell label="Bản đồ và chế độ">{match.mapId ? matchMapLabel(match.mapId === "Salvage_SciFi" ? "SciFi" : match.mapId) : "—"}
              {match.mapId && <p className="muted text-xs">{[matchModeLabel(match.mapId), match.mapId !== "Salvage_SciFi" && match.difficulty && matchDifficultyLabel(match.difficulty)].filter(Boolean).join(" · ")}</p>}</RecordCell>
            <RecordCell label="Người chơi">{formatNumber(match.playerCount)}</RecordCell>
            <RecordCell label="Trạng thái trận"><MatchStatus match={match} />
              {match.isFlagged && <p className="operation-warning mt-1 text-xs">Cần kiểm tra</p>}</RecordCell>
            <RecordCell label="Kết quả">{match.outcome === "WIN" ? <span className="operation-positive">Thắng</span>
              : match.outcome === "LOSE" ? "Thua" : match.status === "Ended"
                ? <span className="operation-warning">Chưa có kết quả</span> : "—"}</RecordCell>
            <RecordCell label="Bắt đầu">{formatAdminDate(match.startedAtUtc)}</RecordCell>
          </tr>)}
        </RecordTable>}
      <Pagination page={result.page} totalPages={result.totalPages} pathname={path} params={scope} />
    </>}
  </>;
}
