import { CountBars, MatchBar } from "@/components/admin/match-bars";
import { MatchComparison } from "@/components/admin/match-comparison";
import { TableRegion } from "@/components/ui/table-region";
import { Suspense } from "react";
import Link from "next/link";
import { GameActivityTabs } from "@/components/admin/game-activity-tabs";
import { MapJourneyPanels } from "@/components/admin/map-journey-panels";
import { MatchStartTimeline } from "@/components/admin/match-start-timeline";
import { PageHeader, Panel } from "@/components/ui/panel";
import { BackendApiError } from "@/lib/errors";
import { adminApi } from "@/lib/api/server-api";
import type { AdminReconnectBreakdown } from "@/lib/types/admin";
import type { SearchParams } from "@/lib/types/common";
import { formatNumber, queryString } from "@/lib/utils/format";
import { matchDifficultyLabel, matchMapLabel, matchModeLabel, modeLabel } from "@/lib/utils/game-labels";
import { matchConnectionLabels } from "@/lib/utils/match-connection-events";

import { maps, difficulties, matchFilters } from "@/components/admin/report-filters";
const periods = [1, 7, 30, 90];
const decimal = new Intl.NumberFormat("vi-VN", { maximumFractionDigits: 1 });
const percent = new Intl.NumberFormat("vi-VN", { style: "percent", maximumFractionDigits: 1 });

function ratio(count: number, total: number) {
  return total > 0 ? count / total : null;
}

function connectionSeries(rows: Pick<AdminReconnectBreakdown, "succeeded" | "failed" | "cancelled" | "pending">[]) {
  return [
    { label: "Tỷ lệ thành công", ratios: true,
      values: rows.map(row => ratio(row.succeeded, row.succeeded + row.failed)),
      detail: rows.map(row => formatNumber(row.succeeded) + " thành công · " + formatNumber(row.failed) + " thất bại") },
    { label: "Thành công", values: rows.map(row => row.succeeded) },
    { label: "Thất bại", values: rows.map(row => row.failed) },
    { label: "Đã hủy", values: rows.map(row => row.cancelled) },
    { label: "Chưa có kết quả", values: rows.map(row => row.pending) },
  ];
}

function duration(seconds: number) {
  const round = Math.round(seconds);
  return `${Math.floor(round / 60)} phút ${round % 60} giây`;
}

export default async function MatchAnalyticsPage({ searchParams }: { searchParams: Promise<SearchParams> }) {
  const params = await searchParams;
  const days = periods.includes(Number(params.days)) ? Number(params.days) : 30;
  const { map, difficulty } = matchFilters(params);
  const query = queryString({ days, map: map || undefined, difficulty: difficulty || undefined });
  return <>
    <PageHeader title="Bản đồ và trận đấu"
      description="Trận đấu chính thức" />
    <GameActivityTabs active="matches" days={days} />
    <Panel className="mb-4">
      <form key={query} className="operation-filters grid items-end gap-3 sm:grid-cols-2 lg:grid-cols-[1fr_2fr_1fr_auto]">
        <label className="grid gap-1 text-sm">Khoảng thời gian
          <select name="days" aria-label="Khoảng thời gian" className="input" defaultValue={days}>
            {periods.map(period => <option key={period} value={period}>{period} ngày gần nhất</option>)}
          </select>
        </label>
        <label className="grid gap-1 text-sm">Bản đồ
          <select name="map" aria-label="Bản đồ" className="input" defaultValue={map}>
            <option value="">Tất cả bản đồ</option>
            {maps.map(item => <option key={item} value={item}>{matchMapLabel(item)}</option>)}
          </select>
        </label>
        <label className="grid gap-1 text-sm">Độ khó
          <select name="difficulty" aria-label="Độ khó" className="input" defaultValue={difficulty}>
            <option value="">Tất cả độ khó</option>
            {difficulties.map(item => <option key={item} value={item}>{matchDifficultyLabel(item)}</option>)}
          </select>
        </label>
        <button type="submit" className="button">Áp dụng</button>
      </form>
    </Panel>
    <Suspense key={query} fallback={<Panel><p role="status">Đang tải số liệu trận đấu…</p></Panel>}>
      <MatchReport query={query} map={map} difficulty={difficulty} />
    </Suspense>
  </>;
}

async function MatchReport({ query, map, difficulty }: { query: string; map: string; difficulty: string }) {
  const report = await adminApi.gameMatchAnalytics(query).catch(error => {
    if (error instanceof BackendApiError && error.status !== 403) return null;
    throw error;
  });
  const outcomes = report ? [...report.results].sort((a, b) => b.results - a.results
    || matchMapLabel(a.mapId ?? "").localeCompare(matchMapLabel(b.mapId ?? ""), "vi")) : [];

  const total = outcomes.reduce((sum, row) => sum + row.results, 0);
  const wins = outcomes.reduce((sum, row) => sum + row.wins, 0);
  const showOutcomeDurations = outcomes.some(row => row.averageWinSeconds !== undefined || row.averageLossSeconds !== undefined);
  const activity = report?.activity;
  const mapActivity = [...(activity?.maps ?? [])].sort((a, b) => b.started - a.started
    || matchMapLabel(a.mapId ?? "").localeCompare(matchMapLabel(b.mapId ?? ""), "vi"));
  const started = mapActivity.reduce((sum, row) => sum + row.started, 0);
  const startsByMode = activity?.startsByModeAndDifficulty ?? [];
  const modeRows = [...new Set(startsByMode.map(row => row.mode))];
  const shares = [...(activity?.startsByMapAndDifficulty ?? [])].sort((a, b) =>
    difficulties.indexOf(a.difficulty) - difficulties.indexOf(b.difficulty) || b.started - a.started
    || matchMapLabel(a.mapId).localeCompare(matchMapLabel(b.mapId), "vi"));
  const volumeDifficulties: (string | null)[] = difficulty ? [difficulty] : [...difficulties];
  if (startsByMode.some(row => row.difficulty == null)) volumeDifficulties.push(null);
  const peakStarts = Math.max(1, ...startsByMode.map(row => row.started));
  const gameplay = [...(report?.gameplay ?? [])].sort((a, b) => b.participations - a.participations);
  const timings = [...(report?.timings ?? [])].sort((a, b) => a.kind.localeCompare(b.kind));
  const reconnect = [...(report?.reconnectByMapAndDifficulty ?? [])].sort((a, b) =>
    matchMapLabel(a.mapId ?? "").localeCompare(matchMapLabel(b.mapId ?? ""), "vi")
    || difficulties.indexOf(a.difficulty ?? "") - difficulties.indexOf(b.difficulty ?? ""));
  const peakEvents = Math.max(1, ...(report?.connections.map(row => row.events) ?? []));
  const observedConnections = report?.disconnections?.observedParticipations;
  const disconnectedParticipations = report?.disconnections?.disconnectedParticipations ?? 0;
  const participation = report?.participation;
  const matchesWithPlayers = participation?.teamSizes.reduce((sum, row) => sum + row.matches, 0) ?? 0;
  return <>
    {!report ? <Panel><div className="flex flex-wrap items-center justify-between gap-3">
      <p role="status">Chưa tải được báo cáo trận đấu.</p>
      <a className="button button-secondary" href={`/admin/activity/matches${query}`}>Thử lại</a>
    </div></Panel> :
      <div className="space-y-4">
        {activity && <Panel>
          <div className="flex flex-wrap items-baseline justify-between gap-x-4 gap-y-1">
            <h2 className="admin-section-title">Lượt chơi và kết quả theo bản đồ</h2>
            <p className="muted text-sm">
              <Link className="admin-link" href={"/admin/matches" + queryString({
                tab: "matches", reportScope: "officialStarts", observedAtUtc: report.observedAtUtc,
                startedFrom: report.from, startedTo: report.through, maps: map, difficulties: difficulty,
              })}><strong>{formatNumber(started)}</strong> trận bắt đầu</Link>
              <span className="mx-2">·</span>
              <strong className="text-[var(--text)]">{formatNumber(activity.players)}</strong> người chơi
            </p>
          </div>
          {mapActivity.length === 0 ? <p className="muted mt-3 text-sm">Chưa ghi nhận trận bắt đầu trong phạm vi đã chọn.</p>
            : <>
              <div className="muted mt-2 flex flex-wrap gap-x-5 gap-y-1 text-sm">
                {activity.singleStartPlayers != null && <p>{formatNumber(activity.singleStartPlayers)} người bắt đầu đúng một trận trong kỳ</p>}
                {activity.secondMatchPlayers != null && <p><strong className="text-[var(--text)]">{formatNumber(activity.secondMatchPlayers)}</strong> người bắt đầu trận thứ hai</p>}
              </div>
              <MatchComparison title="Lượt chơi và kết quả theo bản đồ"
                labels={mapActivity.map(row => matchMapLabel(row.mapId ?? ""))}
                series={[
                  { label: "Trận bắt đầu", values: mapActivity.map(row => row.started),
                    detail: mapActivity.map(row => formatNumber(row.players) + " người chơi") },
                  { label: "Người chơi", values: mapActivity.map(row => row.players) },
                  { label: "Tỷ trọng chọn", ratios: true, values: mapActivity.map(row => ratio(row.started, activity.allMapStarts)),
                    detail: mapActivity.map(row => formatNumber(row.started) + " / " + formatNumber(activity.allMapStarts) + " trận") },
                  { label: "Tỷ lệ có kết quả", ratios: true,
                    values: mapActivity.map(row => ratio(row.withResult, row.ended)),
                    detail: mapActivity.map(row => row.ended > 0 ? formatNumber(row.withResult) + " / " + formatNumber(row.ended) + " trận" : "Chưa có trận kết thúc") },
                ]}>
                <TableRegion label="Lượt chơi và kết quả theo bản đồ" className="mt-3">
                  <table aria-label="Lượt chơi và kết quả theo bản đồ" className="text-sm [&_th]:!whitespace-normal">
                    <thead><tr>
                      <th scope="col">Bản đồ</th>
                      <th scope="col" className="!text-right">Trận bắt đầu</th>
                      <th scope="col" className="!text-right">Người chơi</th>
                      <th scope="col" className="!text-right">Tỷ trọng chọn</th>
                      <th scope="col" className="!text-right">Tỷ lệ có kết quả</th>
                    </tr></thead>
                    <tbody>{mapActivity.map(row => <tr key={row.mapId} className="tabular-nums">
                      <th scope="row" className="normal-case tracking-normal">{matchMapLabel(row.mapId ?? "")}</th>
                      <td className="text-right">{formatNumber(row.started)}</td>
                      <td className="text-right">{formatNumber(row.players)}</td>
                      <td className="text-right">{activity.allMapStarts > 0 ? percent.format(row.started / activity.allMapStarts) : "—"}</td>
                      <td className="text-right">
                        {row.ended > 0 ? <>
                          <span className="font-semibold">{percent.format(row.withResult / row.ended)}</span>
                          <span className="muted ml-2 whitespace-nowrap text-xs">{formatNumber(row.withResult)} / {formatNumber(row.ended)} trận</span>
                        </> : "Chưa có trận kết thúc"}
                      </td>
                    </tr>)}</tbody>
                  </table>
                </TableRegion>
              </MatchComparison>
              <details className="muted mt-3 text-sm">
                <summary className="cursor-pointer">Cách tính</summary>
                <p className="mt-2">Loại trừ trận luyện tập, thử nghiệm và kết quả demo. Lượt chơi tính theo ngày bắt đầu, kết quả theo ngày kết thúc. Mỗi người được tính một lần trên từng bản đồ. Tổng số người chỉ đếm mỗi người một lần.</p>
                <p className="mt-1">Tỷ trọng so với tất cả bản đồ trong cùng kỳ và độ khó. Tỷ lệ có kết quả chỉ tính trên các trận đã kết thúc trong nhóm trên.</p>
                {activity.secondMatchPlayers != null && <p className="mt-1">Trận thứ hai được xác định từ toàn bộ lịch sử đã ghi nhận. Bộ lọc áp dụng cho trận thứ hai.</p>}
              </details>
            </>}
          {activity.startsByDay && <MatchStartTimeline from={report.from} through={report.through} daily={activity.startsByDay} />}
          {activity.startsByMapAndDifficulty && <details className="mt-4 border-t border-[var(--line)] pt-3">
            <summary className="cursor-pointer font-semibold">Tỷ trọng chọn bản đồ theo độ khó</summary>
            {shares.length === 0 ? <p className="muted mt-2 text-sm">Chưa ghi nhận trận có độ khó xác định trong phạm vi đã chọn.</p>
              : <>
                <p className="muted mt-2 text-sm">So với tổng số trận ở cùng độ khó trên tất cả bản đồ trong kỳ.</p>
                <TableRegion label="Tỷ trọng chọn bản đồ theo độ khó" className="mt-2">
                  <table aria-label="Tỷ trọng chọn bản đồ theo độ khó" className="text-sm [&_th]:!whitespace-normal">
                    <thead><tr>
                      <th scope="col">Độ khó</th><th scope="col">Bản đồ</th>
                      <th scope="col" className="!text-right">Trận bắt đầu</th>
                      <th scope="col" className="!text-right">Tỷ trọng chọn</th>
                    </tr></thead>
                    <tbody>{shares.map(row => <tr key={row.difficulty + "/" + row.mapId} className="tabular-nums">
                      <td>{matchDifficultyLabel(row.difficulty)}</td>
                      <th scope="row" className="normal-case tracking-normal">{matchMapLabel(row.mapId)}</th>
                      <td className="text-right">{formatNumber(row.started)} / {formatNumber(row.difficultyTotal)}</td>
                      <td className="text-right font-semibold">
                        {row.difficultyTotal > 0 ? <>
                          {percent.format(row.started / row.difficultyTotal)}
                          <span aria-hidden="true" className="mt-1 block h-1.5 rounded-full bg-[var(--line)]">
                            <span className="block h-full rounded-full bg-[var(--series)]" style={{ width: (100 * row.started / row.difficultyTotal) + "%" }} />
                          </span>
                        </> : "—"}
                      </td>
                    </tr>)}</tbody>
                  </table>
                </TableRegion>
              </>}
          </details>}
          {modeRows.length > 0 && <section className="mt-4 border-t border-[var(--line)] pt-4">
            <h3 className="font-semibold">Trận bắt đầu theo chế độ và độ khó</h3>
            <TableRegion label="Trận bắt đầu theo chế độ và độ khó" className="mt-2">
              <table aria-label="Trận bắt đầu theo chế độ và độ khó"
                className="portal-fit-table text-sm max-sm:[&_th]:!px-1 max-sm:[&_td]:!px-1 max-sm:[&_th:first-child]:!w-22">
                <thead><tr>
                  <th scope="col">Chế độ</th>
                  {volumeDifficulties.map(key => <th key={key ?? "unknown"} scope="col" className="!text-right">
                    {key ? matchDifficultyLabel(key) : "Chưa rõ độ khó"}
                  </th>)}
                  {volumeDifficulties.length > 1 && <th scope="col" className="!text-right">Tổng</th>}
                </tr></thead>
                <tbody>{modeRows.map(mode => {
                  const rows = startsByMode.filter(row => row.mode === mode);
                  return <tr key={mode ?? "unknown"} className="tabular-nums">
                    <th scope="row" className="normal-case tracking-normal">{mode ? modeLabel(mode) : "Chưa rõ chế độ"}</th>
                    {volumeDifficulties.map(key => {
                      const count = rows.find(row => row.difficulty === key)?.started ?? 0;
                      return <td key={key ?? "unknown"} className="text-right"
                        style={{ backgroundColor: `color-mix(in srgb, var(--series) ${30 * count / peakStarts}%, transparent)` }}>
                        {formatNumber(count)}
                      </td>;
                    })}
                    {volumeDifficulties.length > 1 && <td className="text-right font-semibold">
                      {formatNumber(rows.reduce((sum, row) => sum + row.started, 0))}
                    </td>}
                  </tr>;
                })}</tbody>
              </table>
            </TableRegion>
          </section>}
        </Panel>}
        <MapJourneyPanels replay={report.replayByMap} departures={report.departuresByMap}
          replayAfterMatch={report.replayAfterMatch} departureTiming={report.departureTiming}
          departuresByMode={report.departuresByMode} departuresByDifficulty={report.departuresByDifficulty}
          afterLeaving={report.afterLeaving} departureRate={report.departureRate} />
        <Panel>
          <div className="mb-3 flex flex-wrap items-baseline justify-between gap-2">
            <h2 className="admin-section-title">Kết quả theo bản đồ</h2>
            <Link className="admin-link text-sm" href={"/admin/matches" + queryString({
              tab: "matches", reportScope: "officialResults", observedAtUtc: report.observedAtUtc, maps: map || undefined, difficulties: difficulty || undefined,
              endedFrom: report.from, endedTo: report.through,
            })}>Xem trận trong kỳ</Link>
          </div>
          <div className="mb-5 border-b border-[var(--line)] pb-4 text-sm tabular-nums">
            <div className="flex flex-wrap items-baseline justify-between gap-2">
              <span>Trận có kết quả · <strong>{formatNumber(total)}</strong></span>
              <span>Tỷ lệ thắng · <strong className="text-xl">{total > 0 ? percent.format(wins / total) : "—"}</strong></span>
            </div>
            {total > 0 && <div className="my-2 flex h-4 overflow-hidden rounded-sm" aria-hidden="true">
              <span className="bg-[var(--finance-secondary)]" style={{ width: (100 * wins / total) + "%" }} />
              <span className="flex-1 bg-[var(--signal)]" />
            </div>}
            <div className="mt-2 flex flex-wrap justify-between gap-2">
              <span className="text-[var(--finance-secondary)]">Trận thắng · {formatNumber(wins)}</span>
              <span className="text-[var(--signal)]">Trận thua · {formatNumber(total - wins)}</span>
            </div>
          </div>
          {outcomes.length === 0 ? <p className="muted text-sm">Chưa có trận đủ điều kiện trong khoảng đã chọn.</p> :
            <MatchComparison title="Kết quả theo bản đồ"
              labels={outcomes.map(row => matchMapLabel(row.mapId ?? "") + " · " + matchDifficultyLabel(row.difficulty ?? ""))}
              series={[
                { label: "Tỷ lệ thắng", ratios: true, values: outcomes.map(row => ratio(row.wins, row.results)),
                  detail: outcomes.map(row => formatNumber(row.wins) + " thắng · " + formatNumber(row.results - row.wins) + " thua") },
                { label: "Số trận", values: outcomes.map(row => row.results) },
                { label: "Thời lượng TB", values: outcomes.map(row => row.averageSeconds),
                  formatted: outcomes.map(row => duration(row.averageSeconds)) },
                ...(showOutcomeDurations ? [
                  { label: "Thời lượng thắng TB", values: outcomes.map(row => row.averageWinSeconds ?? null),
                    formatted: outcomes.map(row => row.averageWinSeconds == null ? "—" : duration(row.averageWinSeconds)) },
                  { label: "Thời lượng thua TB", values: outcomes.map(row => row.averageLossSeconds ?? null),
                    formatted: outcomes.map(row => row.averageLossSeconds == null ? "—" : duration(row.averageLossSeconds)) },
                ] : []),
                { label: "Sống sót", ratios: true, values: outcomes.map(row => ratio(row.survivors, row.endedParticipants)) },
                { label: "Tiến độ mục tiêu TB", ratios: true, values: outcomes.map(row => row.objectiveCompletion) },
              ]}>
              <TableRegion label="Kết quả theo bản đồ">
                <table aria-label="Kết quả theo bản đồ" className="text-sm [&_th]:!whitespace-normal">
                  <thead><tr>
                    <th scope="col">Bản đồ và độ khó</th>
                    <th scope="col" className="text-right">Số trận</th>
                    <th scope="col" className="text-right">Tỷ lệ thắng</th>
                    <th scope="col" className="text-right">Thời lượng TB</th>
                      {showOutcomeDurations && <>
                        <th scope="col" className="text-right">Thời lượng thắng TB</th>
                        <th scope="col" className="text-right">Thời lượng thua TB</th>
                      </>}
                    <th scope="col" className="text-right">Sống sót</th>
                    <th scope="col" className="text-right">Tiến độ mục tiêu TB</th>
                  </tr></thead>
                  <tbody>{outcomes.map(row => <tr key={`${row.mapId}:${row.difficulty}`}>
                    <th scope="row" className="normal-case tracking-normal">
                      <span className="block text-base">{matchMapLabel(row.mapId ?? "")}</span>
                      <span className="muted">{matchModeLabel(row.mapId)} · {matchDifficultyLabel(row.difficulty ?? "")}</span>
                    </th>
                    <td className="text-right tabular-nums">{formatNumber(row.results)}</td>
                    <td className="text-right tabular-nums">{row.results > 0 ? percent.format(row.wins / row.results) : "—"}</td>
                    <td className="text-right tabular-nums">{duration(row.averageSeconds)}</td>
                    {showOutcomeDurations && <>
                      <td className="text-right tabular-nums">{row.averageWinSeconds == null ? "—" : duration(row.averageWinSeconds)}</td>
                      <td className="text-right tabular-nums">{row.averageLossSeconds == null ? "—" : duration(row.averageLossSeconds)}</td>
                    </>}
                    <td className="text-right tabular-nums">{row.endedParticipants > 0 ? percent.format(row.survivors / row.endedParticipants) : "—"}</td>
                    <td className="text-right tabular-nums">{row.objectiveCompletion === null ? "—" : percent.format(row.objectiveCompletion)}</td>
                  </tr>)}</tbody>
                </table>
              </TableRegion>
            </MatchComparison>}
        </Panel>
        {participation && participation.players > 0 && <Panel>
          <h2 className="admin-section-title">Người tham gia các trận có kết quả</h2>
          <dl className="mt-3 grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
            {[
              { label: "Người chơi", value: formatNumber(participation.players) },
              { label: "Trận trung bình mỗi người", value: decimal.format(participation.participations / participation.players) },
              { label: "Chỉ có một trận ghi kết quả", value: formatNumber(participation.singleMatchPlayers) },
              { label: "Số người trung bình mỗi trận", value: matchesWithPlayers > 0
                ? decimal.format(participation.participations / matchesWithPlayers) : "—" },
            ].map(metric => <div key={metric.label}>
              <dt className="muted text-sm">{metric.label}</dt>
              <dd className="mt-1 text-xl font-semibold tabular-nums">{metric.value}</dd>
            </div>)}
          </dl>
          {participation.teamSizes.length > 0 && <section className="mt-4 border-t border-[var(--line)] pt-3">
            <h3 className="font-semibold">Số trận theo quy mô đội</h3>
            <CountBars unit="trận" rows={participation.teamSizes.map(row => [formatNumber(row.players) + " người", row.matches])} />
          </section>}
        </Panel>}
        <Panel>
          <h2 className="admin-section-title">Hoạt động trong trận</h2>
          {report.gameplay.length === 0 ? <p className="muted mt-2 text-sm">Chưa có lượt chơi đủ dữ liệu trong kỳ.</p> : <>
            <p className="muted mt-2 text-sm">Một người có thể có nhiều lượt chơi. Chỉ tính các lượt có đủ dữ liệu trận.</p>
            <MatchComparison title="Hoạt động trong trận"
              labels={gameplay.map(row => matchMapLabel(row.mapId ?? "") + " · " + matchDifficultyLabel(row.difficulty ?? ""))}
              series={[
                { label: "Lượt chơi", values: gameplay.map(row => row.participations) },
                { label: "Bị phát hiện", values: gameplay.map(row => row.detections) },
                { label: "Gục", values: gameplay.map(row => row.downed) },
                { label: "Hồi sinh", values: gameplay.map(row => row.revived) },
                { label: "Thao tác mục tiêu", values: gameplay.map(row => row.objectiveActions) },
                { label: "Cứu đồng đội", values: gameplay.map(row => row.rescueActions) },
              ]}>
              <TableRegion label="Hoạt động trong trận" className="mt-3">
                <table aria-label="Hoạt động trong trận" className="text-sm">
                  <thead><tr>
                    <th scope="col">Bản đồ và độ khó</th>
                    <th scope="col" className="text-right">Lượt chơi</th>
                    <th scope="col" className="text-right">Bị phát hiện</th>
                    <th scope="col" className="text-right">Gục</th>
                    <th scope="col" className="text-right">Hồi sinh</th>
                    <th scope="col" className="text-right">Thao tác mục tiêu</th>
                    <th scope="col" className="text-right">Cứu đồng đội</th>
                  </tr></thead>
                  <tbody>{gameplay.map(row => <tr key={`${row.mapId}:${row.difficulty}`}>
                    <th scope="row" className="normal-case tracking-normal">
                      {matchMapLabel(row.mapId ?? "")} · {matchDifficultyLabel(row.difficulty ?? "")}
                    </th>
                    {[row.participations, row.detections, row.downed, row.revived, row.objectiveActions, row.rescueActions].map((value, index) =>
                      <td key={index} className="text-right tabular-nums">{value === null ? "—" : formatNumber(value)}</td>)}
                  </tr>)}</tbody>
                </table>
              </TableRegion>
            </MatchComparison>
          </>}
        </Panel>
        <Panel>
          <h2 className="admin-section-title">Tải bản đồ và kết nối lại</h2>
          {!report.timings?.length ? <p className="muted mt-2 text-sm">Chưa có lần đo trong phạm vi đã chọn.</p> :
            <MatchComparison title="Tải bản đồ và kết nối lại"
              labels={timings.map(row => row.kind === "Loading" ? "Tải bản đồ" : "Kết nối lại")}
              series={[
                ...connectionSeries(timings),
                { label: "Thời lượng TB", values: timings.map(row => row.successfulAverageMilliseconds),
                  formatted: timings.map(row => row.successfulAverageMilliseconds == null ? "—" : duration(row.successfulAverageMilliseconds / 1000)) },
                { label: "Số lần", values: timings.map(row => row.attempts) },
              ]}>
              <TableRegion label="Tải bản đồ và kết nối lại" className="mt-3">
                <table aria-label="Tải bản đồ và kết nối lại" className="text-sm">
                  <thead><tr>
                    <th scope="col">Thao tác</th>
                    <th scope="col" className="text-right">Số lần</th>
                    <th scope="col" className="text-right">Thành công</th>
                    <th scope="col" className="text-right">Thất bại</th>
                    <th scope="col" className="text-right">Đã hủy</th>
                    <th scope="col" className="text-right">Chưa có kết quả</th>
                    <th scope="col" className="text-right">Tỷ lệ thành công</th>
                    <th scope="col" className="text-right">Thời lượng TB</th>
                  </tr></thead>
                  <tbody>{timings.map(row => <tr key={row.kind}>
                    <th scope="row" className="normal-case tracking-normal">
                      {row.kind === "Loading" ? "Tải bản đồ" : "Kết nối lại"}
                      <span className="muted mt-1 block">{formatNumber(row.successfulPlayers)} người thành công</span>
                    </th>
                    {[row.attempts, row.succeeded, row.failed, row.cancelled, row.pending].map((value, index) =>
                      <td key={index} className="text-right tabular-nums">{formatNumber(value)}</td>)}
                    <td className="text-right tabular-nums">{row.succeeded + row.failed > 0
                      ? percent.format(row.succeeded / (row.succeeded + row.failed)) : "—"}</td>
                    <td className="text-right tabular-nums">{row.successfulAverageMilliseconds === null ? "—"
                      : duration(row.successfulAverageMilliseconds / 1000)}</td>
                  </tr>)}</tbody>
                </table>
                <p className="muted mt-2 text-sm">Thời lượng tính trên lần thành công. Tỷ lệ tính trên lần có kết quả thành công hoặc thất bại.</p>
              </TableRegion>
            </MatchComparison>}
          {reconnect.length > 0 && <details className="mt-4 border-t border-[var(--line)] pt-3">
            <summary className="cursor-pointer text-sm font-semibold">Kết nối lại theo bản đồ và độ khó</summary>
            <MatchComparison title="Kết nối lại theo bản đồ và độ khó"
              labels={reconnect.map(row => matchMapLabel(row.mapId ?? "") + " · " + matchDifficultyLabel(row.difficulty ?? ""))}
              series={[
                ...connectionSeries(reconnect),
                ...(["p50Milliseconds", "p95Milliseconds"] as const).map(key => ({
                  label: key === "p50Milliseconds" ? "P50" : "P95",
                  values: reconnect.map(row => row[key]),
                  formatted: reconnect.map(row => row[key] == null ? "—" : decimal.format(row[key] / 1000) + " giây"),
                  detail: reconnect.map(row => formatNumber(row.durationSamples) + " mẫu thời gian"),
                })),
              ]}>
              <TableRegion label="Kết nối lại theo bản đồ và độ khó" className="mt-3">
                <table aria-label="Kết nối lại theo bản đồ và độ khó" className="text-sm [&_th]:!whitespace-normal">
                  <thead><tr>
                    <th scope="col">Bản đồ và độ khó</th>
                    <th scope="col" className="!text-right">Thành công</th>
                    <th scope="col" className="!text-right">Thất bại</th>
                    <th scope="col" className="!text-right">Tỷ lệ thành công</th>
                    <th scope="col" className="!text-right">Đã hủy</th>
                    <th scope="col" className="!text-right">Chưa có kết quả</th>
                    <th scope="col" className="!text-right">Mẫu thời gian</th>
                    <th scope="col" className="!text-right">P50</th>
                    <th scope="col" className="!text-right">P95</th>
                  </tr></thead>
                  <tbody>{reconnect.map(row => <tr key={JSON.stringify([row.mapId, row.difficulty])} className="tabular-nums">
                      <th scope="row" className="normal-case tracking-normal">{matchMapLabel(row.mapId ?? "")}
                        <span className="muted block font-normal">{matchDifficultyLabel(row.difficulty ?? "")}</span>
                      </th>
                      <td className="text-right">{formatNumber(row.succeeded)}</td>
                      <td className="text-right">{formatNumber(row.failed)}</td>
                      <td className="text-right">{row.succeeded + row.failed > 0
                        ? percent.format(row.succeeded / (row.succeeded + row.failed)) : "—"}</td>
                      {[row.cancelled, row.pending, row.durationSamples].map((count, index) =>
                        <td key={index} className="text-right">{formatNumber(count)}</td>)}
                      {[row.p50Milliseconds, row.p95Milliseconds].map((value, index) =>
                        <td key={index} className="text-right whitespace-nowrap">{value == null ? "—" : decimal.format(value / 1000) + " giây"}</td>)}
                    </tr>)}</tbody>
                </table>
              </TableRegion>
            </MatchComparison>
            <p className="muted mt-2 text-xs">P50 và P95 là mốc thời gian mà 50% và 95% lần kết nối lại thành công hoàn tất trong vòng đó.</p>
          </details>}
          {report.hostHandoff && <section className="mt-4 border-t border-[var(--line)] pt-4">
            <h3 className="font-semibold">Bàn giao chủ phòng</h3>
            {report.hostHandoff.confirmedOnly + report.hostHandoff.reportedErrorOnly + report.hostHandoff.confirmedAndReportedError > 0
              ? <>
                <CountBars unit="trận" rows={[
                  ["Chỉ có xác nhận chủ phòng mới", report.hostHandoff.confirmedOnly],
                  ["Chỉ có báo lỗi", report.hostHandoff.reportedErrorOnly],
                  ["Có cả xác nhận và báo lỗi", report.hostHandoff.confirmedAndReportedError],
                ]} />
                <p className="muted mt-2 text-sm">Đếm mỗi trận một lần trong kỳ. Xác nhận chủ phòng mới có thể đến trước khi trận khôi phục xong.</p>
              </>
              : <p className="muted mt-2 text-sm">Chưa ghi nhận bàn giao trong phạm vi đã chọn.</p>}
          </section>}
        </Panel>
        <Panel>
          {observedConnections != null && <section className="mb-4">
            <h2 className="admin-section-title">Tỷ lệ mất kết nối trong trận</h2>
            <p className="mt-2 text-xl font-semibold tabular-nums">
              {observedConnections > 0 ? percent.format(disconnectedParticipations / observedConnections) : "—"}
            </p>
            <MatchBar value={disconnectedParticipations} total={observedConnections} color="var(--signal)" />
            <p className="muted mt-1 text-sm">{observedConnections > 0
              ? formatNumber(disconnectedParticipations) + " / " + formatNumber(observedConnections) + " lượt người chơi"
              : "Chưa có lượt đủ dữ liệu để tính."}</p>
            <details className="muted mt-2 text-sm">
              <summary className="cursor-pointer">Cách tính</summary>
              <p className="mt-1">Tính trên lượt có kết quả và đủ dữ liệu trong các trận bắt đầu từ khi có nhật ký kết nối.
                Mỗi người tính một lần mỗi trận, kể cả đã quay lại. Lượt tự rời được ghi riêng.</p>
            </details>
          </section>}
          <details>
            <summary className="cursor-pointer font-semibold">Nhật ký kết nối</summary>
            <p className="muted mt-2 text-sm">Đếm từng lần ngắt hoặc kết nối lại, kể cả người đã quay lại trong trận.</p>
            {report.disconnections && (report.disconnections.events > 0 || report.disconnections.participantsWithDuration > 0) &&
              <dl className="mt-3 grid gap-3 sm:grid-cols-3">
                <div><dt className="muted text-sm">Người bị ngắt kết nối</dt><dd className="mt-1 text-xl font-semibold">{formatNumber(report.disconnections.players)}</dd></div>
                <div><dt className="muted text-sm">Số lần ngắt trên một người bị ngắt</dt><dd className="mt-1 text-xl font-semibold">
                  {report.disconnections.players === 0 ? "—" : decimal.format(report.disconnections.events / report.disconnections.players)}
                </dd></div>
                <div><dt className="muted text-sm">Thời gian ngắt đã ghi trong các trận bắt đầu trong kỳ</dt>
                  <dd className="mt-1 text-xl font-semibold">{report.disconnections.participantsWithDuration > 0
                    ? duration(report.disconnections.observedMilliseconds / 1000) : "—"}</dd></div>
              </dl>}
            {report.connections.length === 0 ? <p className="muted mt-2 text-sm">Chưa ghi nhận sự kiện trong khoảng đã chọn.</p> :
              <dl className="mt-3 divide-y divide-[var(--line)]">
                {Object.entries(matchConnectionLabels).map(([kind, label]) => {
                  const row = report.connections.find(item => item.kind === kind);
                  if (!row) return null;
                  return <div key={kind} className="flex flex-wrap items-center justify-between gap-2 py-3">
                    <dt>{label.text}<span className="muted ml-2 text-xs">{label.reported ? "Máy người chơi báo" : "Hệ thống ghi nhận"}</span></dt>
                    <dd className="text-right tabular-nums">
                      {formatNumber(row.events)} lượt · {formatNumber(row.matches)} trận
                    </dd>
                    <dd className="w-full"><MatchBar value={row.events} total={peakEvents} /></dd>
                  </div>;
                })}
              </dl>}
            {report.connectionCoverageFrom && <p className="muted mt-2 text-xs">
              Có nhật ký từ {report.connectionCoverageFrom.split("-").reverse().join("/")}.
            </p>}
          </details>
        </Panel>
      </div>}
  </>;
}
