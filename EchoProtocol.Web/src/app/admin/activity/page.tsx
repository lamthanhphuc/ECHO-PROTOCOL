import { MatchComparison } from "@/components/admin/match-comparison";
import { CountReport } from "@/components/admin/match-bars";
import Link from "next/link";
import { PlayerTrend } from "@/components/admin/player-trend";
import { GameActivityTabs } from "@/components/admin/game-activity-tabs";
import { PageHeader, Panel } from "@/components/ui/panel";
import { adminApi } from "@/lib/api/server-api";
import { BackendApiError } from "@/lib/errors";
import type { SearchParams } from "@/lib/types/common";
import { formatAdminDate, formatNumber } from "@/lib/utils/format";

const periods = [1, 7, 30, 90];
const percent = new Intl.NumberFormat("vi-VN", { style: "percent", maximumFractionDigits: 1 });
const formatDay = (day: string) => day.split("-").reverse().join("/");
const count = (value: number | null) => value === null ? "—" : formatNumber(value);

function retentionSample(returned: number, eligible: number) {
  return eligible > 0 ? formatNumber(returned) + " / " + formatNumber(eligible) + " người" : "Chưa đủ ngày theo dõi";
}

export default async function GameActivityPage({ searchParams }: { searchParams: Promise<SearchParams> }) {
  const requested = Number((await searchParams).days);
  const days = periods.includes(requested) ? requested : 30;
  const report = await adminApi.gameActivity(days).catch(error => {
    if (error instanceof BackendApiError && error.status !== 403) return null;
    throw error;
  });
  const sessionDuration = report?.gameSessions?.averageObservedMilliseconds;
  return <>
    <Link href={`/admin?days=${days}`} className="admin-link mb-3 inline-block text-sm">← Tổng quan</Link>
    <div className="flex flex-wrap items-start justify-between gap-2">
      <PageHeader title="Hoạt động người chơi" />
      <nav aria-label="Khoảng thời gian báo cáo" className="activity-periods mb-3 grid w-full grid-cols-4 gap-1 sm:w-auto">
        {periods.map(period => <Link key={period} className={period === days ? "button" : "button button-secondary"}
          aria-current={period === days ? "page" : undefined} href={`/admin/activity?days=${period}`}>
          {period} ngày
        </Link>)}
      </nav>
    </div>
    <GameActivityTabs active="players" days={days} />
    {!report ? <Panel><p role="status">Chưa tải được hoạt động người chơi.</p></Panel> :
      <div className="space-y-4">
        <section aria-labelledby="player-opening-summary">
          <h2 id="player-opening-summary" className="muted mb-2 text-sm">Người mở game</h2>
          {report.coverageFrom && (report.sevenDayPlayers == null || report.thirtyDayPlayers == null) &&
            <p className="muted mb-3 text-sm">Bắt đầu ghi nhận từ {formatDay(report.coverageFrom)}. Chỉ hiển thị khi đủ số ngày của từng kỳ.</p>}
          <div className="grid gap-3 sm:grid-cols-3">
            {[
              { label: "Hôm nay", value: report.todayPlayers },
              { label: "7 ngày gần nhất", value: report.sevenDayPlayers },
              { label: "30 ngày gần nhất", value: report.thirtyDayPlayers },
            ].map(metric => <div key={metric.label} className="panel operation-metric">
              <p>{metric.label}</p>
              {metric.value === null ? <span className="muted text-sm">Chưa đủ ngày theo dõi</span>
                : <strong>{count(metric.value)}</strong>}
            </div>)}
          </div>
        </section>
        <Panel>
          <h2 className="admin-section-title">Người mở game theo ngày</h2>
          <p className="muted mt-1 text-sm">Mỗi tài khoản đăng nhập có tín hiệu từ game được tính một lần mỗi ngày (UTC+7).</p>
          <PlayerTrend report={report} />
        </Panel>
        <div className="grid items-start gap-4 xl:grid-cols-2">
          {report.players && <Panel>
            <h2 className="admin-section-title">Tài khoản người chơi</h2>
            <dl className="mt-3 grid gap-3 sm:grid-cols-2">
              <div><dt className="muted text-sm">Đăng ký trong kỳ</dt>
                <dd className="mt-1 text-xl font-semibold">{count(report.players.registrations)}</dd></div>
              <div><dt className="muted text-sm">Người chơi cũ quay lại trong kỳ</dt>
                <dd className="mt-1">{report.players.returningPlayers === null
                  ? <span className="muted text-sm">Chưa đủ ngày theo dõi</span>
                  : <strong className="text-xl">{count(report.players.returningPlayers)}</strong>}</dd></div>
            </dl>
            {report.players.levels.length > 0 && <details className="mt-4 border-t border-[var(--line)] pt-3">
              <summary className="cursor-pointer text-sm">Số người theo cấp hiện tại</summary>
              <CountReport title="Số người theo cấp hiện tại" category="Cấp" unit="người"
                rows={report.players.levels.map(row => ["Cấp " + row.level, row.players])} />
            </details>}
          </Panel>}
          <Panel>
            <h2 className="admin-section-title">Phiên chơi</h2>
            {report.gameSessions ? <>
              <dl className="mt-3 grid gap-3 sm:grid-cols-3">
                <div><dt className="muted text-sm">Phiên mở trong kỳ</dt><dd className="mt-1 text-xl font-semibold">{count(report.gameSessions.sessions)}</dd></div>
                <div><dt className="muted text-sm">Người chơi</dt><dd className="mt-1 text-xl font-semibold">{count(report.gameSessions.players)}</dd></div>
                <div><dt className="muted text-sm">Thời lượng ghi nhận trung bình</dt><dd className="mt-1 text-xl font-semibold">
                  {sessionDuration == null ? "—" : sessionDuration < 60000 ? `${formatNumber(Math.round(sessionDuration / 1000))} giây`
                    : `${new Intl.NumberFormat("vi-VN", { maximumFractionDigits: 1 }).format(sessionDuration / 60000)} phút`}
                </dd></div>
              </dl>
              <p className="muted mt-3 text-sm">
                {count(report.gameSessions.sessionsWithDuration)} phiên có thời lượng · Từ {formatAdminDate(report.gameSessions.coverageFromUtc)}
              </p>
            </> : <p className="muted mt-2 text-sm">Chưa có dữ liệu phiên chơi.</p>}
          </Panel>
        </div>
        {report.funnel && <Panel>
          <div className="mb-3 flex flex-wrap items-baseline justify-between gap-2">
            <h2 className="admin-section-title">Hành trình người chơi mới</h2>
            <span className="muted text-sm">Trận chính thức · Tính từ {formatDay(report.funnel.from)}</span>
          </div>
          <CountReport title="Hành trình người chơi mới" category="Mốc hoạt động" unit="người" rows={[
              ["Đăng ký từ mốc này", report.funnel.registered],
              ["Đã mở game", report.funnel.openedGame],
              ["Đã vào trận", report.funnel.enteredMatch],
              ["Có trận ghi kết quả", report.funnel.hasMatchResult],
              ["Có biên nhận thưởng", report.funnel.hasRewardReceipt],
          ]} />
          {report.funnel.playedAgain !== undefined && <dl className="mt-3 flex items-baseline justify-between gap-3 border-t border-[var(--line)] pt-3">
            <dt className="muted text-sm">Đã bắt đầu từ hai trận trong kỳ</dt>
            <dd className="font-semibold tabular-nums">{formatNumber(report.funnel.playedAgain)} người</dd>
          </dl>}
          {report.funnel.averageSecondsToFirstMatch != null && <dl className="mt-2 flex items-baseline justify-between gap-3">
            <dt className="muted text-sm">Từ đăng ký đến trận đầu, trung bình</dt>
            <dd className="font-semibold tabular-nums">
              {report.funnel.averageSecondsToFirstMatch < 60
                ? `${formatNumber(Math.round(report.funnel.averageSecondsToFirstMatch))} giây`
                : `${formatNumber(Math.round(report.funnel.averageSecondsToFirstMatch / 60))} phút`}
            </dd>
          </dl>}
        </Panel>}
        <Panel>
          <h2 className="admin-section-title">Người chơi mới quay lại</h2>
          <p className="muted mt-2 text-sm">Theo dõi người đăng ký từ ngày bắt đầu ghi nhận và mở game lần đầu trong kỳ đã chọn.</p>
          {report.retention.some(point => point.eligible > 0) ? <MatchComparison title="Người chơi mới quay lại"
            labels={report.retention.map(row => "Sau " + row.day + " ngày")}
            series={[
              { label: "Tỷ lệ đúng ngày", ratios: true,
                values: report.retention.map(row => row.eligible > 0 ? row.returned / row.eligible : null),
                detail: report.retention.map(row => retentionSample(row.returned, row.eligible)) },
              { label: "Tỷ lệ từ ngày đó", ratios: true,
                values: report.retention.map(row => row.eligible > 0 ? row.returnedOnOrAfter / row.eligible : null),
                detail: report.retention.map(row => retentionSample(row.returnedOnOrAfter, row.eligible)) },
              { label: "Đủ ngày theo dõi", values: report.retention.map(row => row.eligible) },
              { label: "Quay lại đúng ngày", values: report.retention.map(row => row.eligible > 0 ? row.returned : null) },
            ]}>
            <table aria-label="Người chơi mới quay lại" className="finance-table w-full text-left text-sm">
              <thead><tr className="border-b border-[var(--line)]">
                <th scope="col" className="py-2 pr-3">Thời điểm</th>
                <th scope="col" className="py-2 pr-3 text-right">Đủ ngày theo dõi</th>
                <th scope="col" className="py-2 pr-3 text-right">Quay lại đúng ngày</th>
                <th scope="col" className="py-2 pr-3 text-right">Tỷ lệ đúng ngày</th>
                <th scope="col" className="py-2 text-right">Tỷ lệ từ ngày đó</th>
              </tr></thead>
              <tbody>{report.retention.map(point => <tr key={point.day} className="border-b border-[var(--line)] tabular-nums">
                <th scope="row" className="py-2 pr-3 font-normal">Sau {point.day} ngày</th>
                <td className="py-2 pr-3 text-right">{count(point.eligible)}</td>
                <td className="py-2 pr-3 text-right">{point.eligible > 0 ? count(point.returned) : "—"}</td>
                <td className="py-2 pr-3 text-right">{point.eligible > 0 ? percent.format(point.returned / point.eligible) : "—"}</td>
                <td className="py-2 text-right">{point.eligible > 0 ? percent.format(point.returnedOnOrAfter / point.eligible) : "—"}</td>
              </tr>)}</tbody>
            </table>
          </MatchComparison> : <p className="muted mt-2 text-sm">Chưa đủ dữ liệu để tính tỷ lệ quay lại.</p>}
        </Panel>
      </div>}
  </>;
}
