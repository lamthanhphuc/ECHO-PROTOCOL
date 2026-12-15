import { MatchComparison, MatchView } from "./match-comparison";
import { CountBars, MatchBar } from "./match-bars";
import { TableRegion } from "@/components/ui/table-region";
import { Panel } from "@/components/ui/panel";
import type { AdminDepartureBreakdown, AdminDepartureRate, AdminDepartureTiming, AdminMapDeparture,
  AdminMapReplay, AdminReplayAfterMatch, AdminSevenDayReturn } from "@/lib/types/admin";
import { matchDifficultyLabel, matchMapLabel, modeLabel } from "@/lib/utils/game-labels";
import { formatNumber } from "@/lib/utils/format";

const percent = new Intl.NumberFormat("vi-VN", { style: "percent", maximumFractionDigits: 1 });
const tableClass = "w-full !min-w-[23rem] table-fixed text-sm [&_tr]:h-14 [&_td]:!p-2 [&_th]:!p-2 [&_th]:!whitespace-normal";
const metricCardClass = "row-span-2 grid grid-rows-subgrid gap-y-1 rounded-md border border-[var(--line)] px-3 py-2 text-center";
const mapLabel = (id: string | null) => id ? matchMapLabel(id) : "Chưa rõ bản đồ";

function replayDelay(seconds: number) {
  const rounded = Math.round(seconds);
  const hours = Math.floor(rounded / 3600);
  const minutes = Math.floor(rounded / 60) % 60;
  if (hours > 0) return `${hours} giờ ${minutes} phút`;
  if (minutes > 0) {
    const remaining = rounded % 60;
    return remaining > 0 ? `${minutes} phút ${remaining} giây` : `${minutes} phút`;
  }
  return `${rounded} giây`;
}

function ReplayRate({ count, total, label }: { count: number; total: number; label?: string }) {
  return <>
    <span className={label ? "flex justify-between gap-2" : undefined}>
      {label && <span>{label}</span>}
      <span className="font-semibold">{total > 0 ? percent.format(count / total) : "—"}</span>
    </span>
    {total > 0 && <>
      <span className="my-1 block"><MatchBar value={count} total={total} color="var(--finance-secondary)" /></span>
      <span className="muted block text-xs">{formatNumber(count)} / {formatNumber(total)} lượt</span>
    </>}
  </>;
}

function DepartureBreakdown({ label, groupLabel, rows }: {
  label: string; groupLabel: string; rows: (AdminDepartureBreakdown & { name: string })[];
}) {
  const peak = Math.max(1, ...rows.flatMap(row => [row.voluntary, row.notReconnected, row.removed, row.unclear]));
  const tint = (count: number) => ({ backgroundColor: `color-mix(in srgb, var(--signal) ${30 * count / peak}%, transparent)` });
  const removedLabel = rows.some(row => row.pendingRemoval != null) ? "Đã mời ra" : "Yêu cầu mời ra";
  return <MatchView title={label} chart={
    <div className="divide-y divide-[var(--line)]">
      {rows.map(row => <figure key={row.key} className="py-2">
        <figcaption className="text-sm font-semibold">{row.name}</figcaption>
        <CountBars peak={peak} unit="lượt" rows={[
          ["Tự rời", row.voluntary], ["Mất kết nối", row.notReconnected],
          [removedLabel, row.removed], ["Chưa rõ", row.unclear],
        ]} />
        {!!row.afterFailedReconnect && <p className="muted mt-2 text-xs">{formatNumber(row.afterFailedReconnect)} sau lần kết nối lại thất bại</p>}
        {!!row.pendingRemoval && <p className="muted mt-1 text-xs">Thiếu xác nhận mời ra · {formatNumber(row.pendingRemoval)}</p>}
      </figure>)}
    </div>
  }>
    <TableRegion label={label} className="mt-3">
      <table aria-label={label} className={tableClass}>
        <thead><tr>
          <th scope="col" className="w-[42%]">{groupLabel}</th>
          <th scope="col" className="text-center text-balance">Tự rời</th>
          <th scope="col" className="text-center text-balance">Mất kết nối</th>
          <th scope="col" className="text-center text-balance">{removedLabel}</th>
          <th scope="col" className="text-center text-balance">Chưa rõ</th>
        </tr></thead>
        <tbody>{rows.map(row => <tr key={row.key ?? "unknown"}>
          <th scope="row" className="normal-case tracking-normal">{row.name}</th>
          <td className="text-center tabular-nums" style={tint(row.voluntary)}>{formatNumber(row.voluntary)}</td>
          <td className="text-center tabular-nums" style={tint(row.notReconnected)}>
            {formatNumber(row.notReconnected)}
            {!!row.afterFailedReconnect && <span className="muted block text-xs">
              {formatNumber(row.afterFailedReconnect)} sau lần kết nối lại thất bại
            </span>}
          </td>
          <td className="text-center tabular-nums" style={tint(row.removed)}>
            {formatNumber(row.removed)}
            {!!row.pendingRemoval && <span className="muted block text-xs">Thiếu xác nhận mời ra · {formatNumber(row.pendingRemoval)}</span>}
          </td>
          <td className="text-center tabular-nums" style={tint(row.unclear)}>{formatNumber(row.unclear)}</td>
        </tr>)}</tbody>
      </table>
    </TableRegion>
  </MatchView>;
}

export function MapJourneyPanels({
  replay, departures, replayAfterMatch, departureTiming, departuresByMode, departuresByDifficulty, afterLeaving, departureRate,
}: {
  replay?: AdminMapReplay[]; departures?: AdminMapDeparture[];
  replayAfterMatch?: AdminReplayAfterMatch[]; departureTiming?: AdminDepartureTiming;
  departuresByMode?: AdminDepartureBreakdown[]; departuresByDifficulty?: AdminDepartureBreakdown[];
  afterLeaving?: AdminSevenDayReturn;
  departureRate?: AdminDepartureRate;
}) {
  if (!replay && !departures) return null;

  const byMap = (a: { mapId: string | null }, b: { mapId: string | null }) =>
    mapLabel(a.mapId).localeCompare(mapLabel(b.mapId), "vi");
  const replayRows = [...(replay ?? [])].sort(byMap);
  const departuresRows = [...(departures ?? [])].sort(byMap);

  return <div className="grid items-start gap-4 xl:grid-cols-2">
    <Panel className="min-w-0">
      <h2 className="admin-section-title">Chơi lại theo bản đồ</h2>
      <p className="muted mt-2 text-sm xl:min-h-10">Theo dõi 24 giờ sau trận. Tỷ lệ cùng bản đồ chỉ tính khi biết bản đồ kế tiếp.</p>
      {replayRows.length > 0 ? <MatchView title="Chơi lại theo bản đồ" chart={
        <div className="divide-y divide-[var(--line)]">
          {replayRows.map(row => <figure key={row.mapId} className="py-2">
            <figcaption className="text-sm font-semibold">{mapLabel(row.mapId)}</figcaption>
            <div className="mt-2 grid gap-3 text-right text-sm tabular-nums">
              <div><ReplayRate label="Chơi tiếp" count={row.playedAgain} total={row.observed} /></div>
              <div><ReplayRate label="Cùng bản đồ" count={row.sameMap} total={row.knownNextMap} /></div>
            </div>
          </figure>)}
        </div>
      }>
        <TableRegion label="Chơi lại theo bản đồ" className="mt-3">
          <table aria-label="Chơi lại theo bản đồ" className={tableClass}>
            <thead><tr>
              <th scope="col" className="w-[42%]">Bản đồ vừa chơi</th>
              <th scope="col" className="text-right">Chơi tiếp</th>
              <th scope="col" className="text-right">Cùng bản đồ</th>
            </tr></thead>
            <tbody>{replayRows.map(row => <tr key={row.mapId}>
              <th scope="row" className="normal-case tracking-normal">{mapLabel(row.mapId)}</th>
              <td className="text-right tabular-nums"><ReplayRate count={row.playedAgain} total={row.observed} /></td>
              <td className="text-right tabular-nums"><ReplayRate count={row.sameMap} total={row.knownNextMap} /></td>
            </tr>)}</tbody>
          </table>
        </TableRegion>
      </MatchView> : <p className="muted mt-3 text-sm">Chưa có lượt chơi đủ 24 giờ theo dõi trong khoảng đã chọn.</p>}
      {replayAfterMatch && <details className="mt-3 border-t border-[var(--line)] pt-3">
        <summary className="cursor-pointer text-sm font-semibold">Chơi tiếp sau khi kết thúc hoặc rời trận</summary>
        {replayAfterMatch.length > 0 ? <>
          <dl className="mt-3 grid gap-2 sm:grid-cols-2">
            {([["WIN", "Sau khi thắng"], ["LOSE", "Sau khi thua"], ["LEFT", "Sau khi tự rời"],
              ["DISCONNECTED", "Sau khi mất kết nối"]] as const)
              .map(([outcome, label]) => {
                const row = replayAfterMatch.find(item => item.outcome === outcome);
                return <div key={outcome} className={metricCardClass}>
                  <dt className="muted text-sm">{label}</dt>
                  <dd className="tabular-nums">
                    <ReplayRate count={row?.playedAgain ?? 0} total={row?.observed ?? 0} />
                    {row?.observedPlayers != null && row.returningPlayers != null && <span className="muted mt-1 block text-xs">
                      {formatNumber(row.returningPlayers)} / {formatNumber(row.observedPlayers)} người quay lại
                    </span>}
                  </dd>
                </div>;
              })}
          </dl>
          <p className="muted mt-2 text-xs">Theo dõi 24 giờ từ lúc kết thúc hoặc rời trận. Mỗi người được đếm một lần trong từng nhóm. Nhóm mất kết nối chỉ gồm người còn vắng mặt khi trận kết thúc.</p>
        </> : <p className="muted mt-2 text-sm">Chưa có lượt đủ 24 giờ theo dõi.</p>}
      </details>}
      {replayRows.some(row => row.knownNextMode !== undefined) && <details className="mt-3">
        <summary className="muted cursor-pointer text-sm">Chế độ và thời gian chơi tiếp</summary>
        <MatchComparison title="Chế độ và thời gian chơi tiếp" labels={replayRows.map(row => mapLabel(row.mapId))}
          series={[
            { label: "Cùng chế độ", ratios: true,
              values: replayRows.map(row => row.knownNextMode ? (row.sameMode ?? 0) / row.knownNextMode : null) },
            { label: "Thời gian trung vị", values: replayRows.map(row => row.medianSecondsToNext ?? null),
              formatted: replayRows.map(row => row.medianSecondsToNext == null ? "—" : replayDelay(row.medianSecondsToNext)) },
            { label: "Thời gian trung bình", values: replayRows.map(row => row.averageSecondsToNext ?? null),
              formatted: replayRows.map(row => row.averageSecondsToNext == null ? "—" : replayDelay(row.averageSecondsToNext)) },
          ]}>
          <TableRegion label="Chế độ và thời gian chơi tiếp" className="mt-2">
            <table aria-label="Chế độ và thời gian chơi tiếp" className={tableClass}>
              <thead><tr>
                <th scope="col" className="w-[32%]">Bản đồ vừa chơi</th>
                <th scope="col" className="text-right">Cùng chế độ</th>
                <th scope="col" className="text-right">Thời gian trung vị</th>
                <th scope="col" className="text-right">Thời gian trung bình</th>
              </tr></thead>
              <tbody>{replayRows.map(row => <tr key={row.mapId}>
                <th scope="row" className="normal-case tracking-normal">{mapLabel(row.mapId)}</th>
                <td className="text-right tabular-nums"><ReplayRate count={row.sameMode ?? 0} total={row.knownNextMode ?? 0} /></td>
                <td className="text-right tabular-nums">{row.medianSecondsToNext == null ? "—" : replayDelay(row.medianSecondsToNext)}</td>
                <td className="text-right tabular-nums">{row.averageSecondsToNext == null ? "—" : replayDelay(row.averageSecondsToNext)}</td>
              </tr>)}</tbody>
            </table>
          </TableRegion>
        </MatchComparison>
        <p className="muted mt-2 text-xs">Thời gian từ lúc kết thúc trận đến lúc bắt đầu trận kế tiếp, trong 24 giờ.</p>
      </details>}
    </Panel>
    <Panel className="min-w-0">
      <h2 id="departures" className="admin-section-title scroll-mt-24">Lý do rời trận theo bản đồ</h2>
      <p className="muted mt-2 text-sm xl:min-h-10">Mỗi người tính một lần mỗi trận. Mất kết nối chỉ tính lượt chưa quay lại trước khi trận kết thúc.</p>
      {departureRate && <div className="mt-3 rounded-md border border-[var(--line)] px-3 py-2">
        <div className="flex flex-wrap items-baseline justify-between gap-x-3 gap-y-1">
          <h3 className="text-sm font-semibold">Tỷ lệ rời trận có bằng chứng</h3>
          <strong className="text-xl tabular-nums">{departureRate.classifiedParticipations > 0
            ? percent.format(departureRate.confirmedDepartures / departureRate.classifiedParticipations) : "—"}</strong>
        </div>
        {departureRate.classifiedParticipations > 0
          ? <p className="muted text-sm">
            {formatNumber(departureRate.confirmedDepartures)} / {formatNumber(departureRate.classifiedParticipations)} lượt có kết quả
            <span className="mx-2">·</span>{formatNumber(departureRate.confirmedPlayers)} người đã rời
          </p>
          : <p className="muted text-sm">Chưa có lượt có kết quả và đủ thông tin để tính.</p>}
        <div className="mt-2">
          <MatchBar value={departureRate.confirmedDepartures} total={departureRate.classifiedParticipations} color="var(--signal)" />
        </div>
        <details className="muted mt-2 text-xs">
          <summary className="cursor-pointer">Cách tính tỷ lệ rời trận</summary>
          <p className="mt-1">Tính lượt tự rời hoặc mất kết nối có bằng chứng và vẫn vắng mặt khi trận kết thúc. Lượt đã xác nhận mời ra chỉ tính vào tổng số lượt.</p>
          {departureRate.unclearWithResult > 0 && <p className="mt-1">
            Bỏ {formatNumber(departureRate.unclearWithResult)} lượt vắng mặt chưa rõ lý do khỏi mẫu.
          </p>}
        </details>
      </div>}
      {departuresRows.length > 0
        ? <DepartureBreakdown label="Lý do rời trận theo bản đồ" groupLabel="Bản đồ"
          rows={departuresRows.map(row => ({ ...row, key: row.mapId, name: mapLabel(row.mapId) }))} />
        : <p className="muted mt-3 text-sm">Chưa có lượt rời được ghi nhận trong khoảng đã chọn.</p>}
      {departuresRows.some(row => (row.pendingRemoval ?? 0) > 0) && <p className="muted mt-2 text-xs">
        Yêu cầu mời ra chưa được chủ phòng xác nhận có thể trùng với lý do rời đã ghi nhận.
      </p>}
      {((departuresByMode?.length ?? 0) > 0 || (departuresByDifficulty?.length ?? 0) > 0) &&
        <details className="mt-3 border-t border-[var(--line)] pt-3">
          <summary className="cursor-pointer text-sm font-semibold">So sánh theo chế độ và độ khó</summary>
          {!!departuresByMode?.length && <DepartureBreakdown label="Lý do rời trận theo chế độ" groupLabel="Chế độ"
            rows={departuresByMode.map(row => ({ ...row, name: row.key ? modeLabel(row.key) : "Chưa rõ chế độ" }))} />}
          {!!departuresByDifficulty?.length && <DepartureBreakdown label="Lý do rời trận theo độ khó" groupLabel="Độ khó"
            rows={departuresByDifficulty.map(row => ({ ...row, name: matchDifficultyLabel(row.key ?? "") }))} />}
        </details>}
      {departureTiming && <details className="mt-3 border-t border-[var(--line)] pt-3">
        <summary className="cursor-pointer text-sm font-semibold">Thời điểm tự rời trận</summary>
        {departureTiming.voluntary > 0 ? <>
          <CountBars peak={departureTiming.voluntary} unit="lượt" rows={[
            ["Trong 5 phút đầu", departureTiming.firstFiveMinutes],
            ["Rời sau đồng đội", departureTiming.afterTeammate],
          ]} />
          <p className="mt-2 text-sm">Rời lúc (trung vị) · {departureTiming.medianSeconds == null ? "—"
            : replayDelay(departureTiming.medianSeconds)}</p>
          <p className="muted mt-2 text-xs">
            Tính {formatNumber(departureTiming.voluntary)} lượt tự rời. Rời sau đồng đội nghĩa là rời trong vòng 5 phút sau khi đồng đội tự rời cùng trận.
          </p>
        </> : <p className="muted mt-2 text-sm">Chưa ghi nhận lượt tự rời trong khoảng đã chọn.</p>}
      </details>}
      {afterLeaving && <details className="mt-3 border-t border-[var(--line)] pt-3">
        <summary className="cursor-pointer text-sm font-semibold">Không chơi lại trong 7 ngày sau khi tự rời</summary>
        {afterLeaving.observedPlayers > 0 ? <>
          <p className="mt-2 font-semibold tabular-nums">
            {formatNumber(afterLeaving.playersWithoutReturn)} / {formatNumber(afterLeaving.observedPlayers)} người
          </p>
          <MatchBar value={afterLeaving.playersWithoutReturn} total={afterLeaving.observedPlayers} color="var(--signal)" />
          <p className="muted mt-1 text-xs">Mỗi người tính một lần theo lần tự rời gần nhất đã đủ 7 ngày theo dõi. Tính lần chơi lại ở mọi bản đồ.</p>
        </> : <p className="muted mt-2 text-sm">Chưa có người tự rời đủ 7 ngày theo dõi trong kỳ.</p>}
      </details>}
    </Panel>
  </div>;
}
