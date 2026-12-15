import { MatchView } from "@/components/admin/match-comparison";
import { CountReport } from "@/components/admin/match-bars";
import Link from "next/link";
import { Suspense, type ReactNode } from "react";
import { DashboardRefresh } from "@/components/admin/dashboard-refresh";
import { financeCopy, financeOptions } from "@/components/admin/finance-copy";
import { FinancePeriod } from "@/components/admin/finance-period";
import { FinanceSummaryCards, paidOrdersHref } from "@/components/admin/finance-totals";
import { PlayerTrend } from "@/components/admin/player-trend";
import { qualitySummary } from "@/components/admin/quality-summary";
import { matchFilters, operationLabels, qualityFilters } from "@/components/admin/report-filters";
import { PageHeader, Panel } from "@/components/ui/panel";
import { adminApi } from "@/lib/api/server-api";
import { BackendApiError } from "@/lib/errors";
import type { AdminDashboard as DashboardData, AdminFinanceReport, AdminGameActivity, AdminGameQuality, AdminMatchAnalytics } from "@/lib/types/admin";
import type { SearchParams } from "@/lib/types/common";
import { formatAdminDate, formatNumber, queryString } from "@/lib/utils/format";
import { matchDifficultyLabel, matchMapLabel } from "@/lib/utils/game-labels";
import { formatCalendarDate, vietnamDateTimeInput } from "@/lib/utils/vietnam-time";

function localFailure(error: unknown) {
  if (error instanceof BackendApiError && error.status !== 403) return null;
  throw error;
}

function Unavailable({ message = "Chưa tải được dữ liệu" }: { message?: string }) {
  return <div className="flex flex-wrap items-center gap-2 text-sm">
    <span role="status">{message}</span><DashboardRefresh label="Thử lại" />
  </div>;
}

function Loading() {
  return <p role="status" className="muted py-2 text-sm">Đang tải…</p>;
}

const percent = new Intl.NumberFormat("vi-VN", { style: "percent", minimumFractionDigits: 1, maximumFractionDigits: 1 });
function validCount(value: unknown): value is number {
  return typeof value === "number" && Number.isSafeInteger(value) && value >= 0;
}

function fraction(value?: number, total?: number) {
  return validCount(value) && validCount(total) && total > 0 && value <= total
    ? formatNumber(value) + "/" + formatNumber(total) + " · " + percent.format(value / total) : "—";
}

function operationsScope(data: DashboardData) {
  const a = data.activity;
  const startedFrom = vietnamDateTimeInput(a?.fromUtc).slice(0, 10);
  const startedTo = vietnamDateTimeInput(data.observedAtUtc).slice(0, 10);
  if (!a || !startedFrom || !startedTo || startedFrom > startedTo ||
    ![a.players, a.started, a.withResult, a.missingResult, a.inProgress, a.expired, a.unclassified].every(validCount) ||
    a.withResult + a.missingResult + a.inProgress + a.expired + a.unclassified !== a.started || (!a.started && a.players)) return null;
  const scope = { tab: "matches", reportScope: "operations", observedAtUtc: data.observedAtUtc, startedFrom, startedTo };
  return {
    ...a, startedFrom, startedTo,
    starts: "/admin/matches" + queryString(scope),
    byState: (operationState: string) => "/admin/matches" + queryString({ ...scope, operationState }),
    results: "/admin/matches" + queryString({ ...scope, outcomes: "WIN,LOSE" }),
    missing: "/admin/matches" + queryString({ ...scope, missingResultOnly: "true" }),
  };
}

async function Live({ data }: { data: Promise<DashboardData | null> }) {
  const dashboard = await data;
  if (!dashboard) return <Unavailable message="Chưa tải được số liệu phòng, trận và người chơi." />;
  const live = [
    { label: "Người hoạt động gần đây (ước tính)", value: dashboard.onlinePlayersEstimate, href: "/admin/users?onlineEstimateOnly=true" },
    { label: "Phòng đang mở", value: dashboard.activeRooms, href: "/admin/matches?tab=rooms&activeOnly=true" },
    { label: "Trận đang diễn ra", value: dashboard.activeMatches, href: "/admin/matches?tab=matches&status=InMatch&liveOnly=true" },
  ];
  return <Panel className="live-strip">
    <div className="mb-1 flex flex-wrap items-baseline justify-between gap-x-4 text-[.8125rem]">
      <h2 className="font-semibold">Hiện tại <span className="muted ml-2 font-normal">{formatAdminDate(dashboard.observedAtUtc)} (UTC+7)</span></h2>
      <Link href="/admin/users?role=PLAYER" className="admin-link">{formatNumber(dashboard.registeredPlayers)} người chơi đã đăng ký</Link>
    </div>
    <div className="grid sm:grid-cols-[1.4fr_1fr_1fr] sm:gap-6">
      {live.map(metric => <Link key={metric.href} href={metric.href} className="operation-live-link">
        <span>{metric.label}</span><strong>{formatNumber(metric.value)}</strong>
      </Link>)}
    </div>
  </Panel>;
}

async function AlertPeriod({ data, days }: { data: Promise<DashboardData | null>; days: number }) {
  const dashboard = await data;
  const scope = dashboard && operationsScope(dashboard);
  return <span className="muted block text-xs font-normal">{scope
    ? [formatCalendarDate(scope.startedFrom), ...(scope.startedFrom === scope.startedTo ? [] : [formatCalendarDate(scope.startedTo)])].join(" – ")
    : days + " ngày gần nhất"}</span>;
}

async function MatchAlert({ data }: { data: Promise<DashboardData | null> }) {
  const dashboard = await data;
  const scope = dashboard && operationsScope(dashboard);
  if (!scope) return <span className="muted">Thiếu số liệu trận</span>;
  return scope.missingResult ? <Link className="operation-warning" href={scope.missing}>
    <span className="sr-only">Trận cần xem · </span>{formatNumber(scope.missingResult)} trận kết thúc, thiếu kết quả ›
  </Link> : <span className="muted">Không có trận kết thúc thiếu kết quả</span>;
}

async function PaymentAlert({ data }: { data: Promise<AdminFinanceReport | null> }) {
  const report = await data;
  if (!report || !validCount(report.awaitingCreditsCount)) return <span className="muted">Thiếu số liệu thanh toán</span>;
  return report.awaitingCreditsCount ? <Link className="operation-warning" href={paidOrdersHref(report) + "&status=PAID"}>
    <span className="sr-only">Giao dịch cần kiểm tra · </span>{formatNumber(report.awaitingCreditsCount)} đơn đã thanh toán, chờ cộng Credits ›
  </Link> : <span className="muted">Không có đơn chờ cộng Credits</span>;
}

async function Operations({ data }: { data: Promise<DashboardData | null> }) {
  const dashboard = await data;
  if (!dashboard) return null;
  const scope = operationsScope(dashboard);
  if (!scope) return <Unavailable message="Số liệu trận thiếu hoặc không nhất quán." />;
  const { started, withResult, missingResult } = scope;
  const segments = [
    { label: "Có kết quả", count: withResult, color: "var(--series)", href: scope.results },
    { label: "Kết thúc, thiếu kết quả", count: missingResult, color: "var(--warning)", href: scope.missing },
    { label: operationLabels.inProgress, count: scope.inProgress, color: "var(--finance-secondary)", href: scope.byState("inProgress") },
    { label: operationLabels.expired, count: scope.expired, color: "var(--signal)", href: scope.byState("expired") },
    { label: operationLabels.unclassified, count: scope.unclassified, color: "var(--remainder)", href: scope.byState("unclassified") },
  ];
  return <section aria-label="Vận hành">
    <div className="mb-2 flex flex-wrap items-baseline gap-x-3">
      <h2 className="admin-section-title">Hoạt động trong game</h2>
      <p className="muted text-[.8125rem]">Tất cả trận bắt đầu trong kỳ · {formatCalendarDate(scope.startedFrom)} – {formatCalendarDate(scope.startedTo)}</p>
    </div>
    <div className="grid gap-3 sm:grid-cols-3">
      <div className="panel operation-metric"><p>Người đã vào trận</p><strong>{formatNumber(scope.players)}</strong></div>
      <Link className="panel operation-metric" href={scope.starts}>
        <p>Trận đã bắt đầu</p><strong>{formatNumber(started)}</strong>
      </Link>
      <Link className="panel operation-metric" href={scope.results}>
        <p>Trận có kết quả</p><strong>{formatNumber(withResult)} <span className="muted text-base font-normal">{started ? percent.format(withResult / started) : "—"}</span></strong>
      </Link>
    </div>
    {!started ? <p className="muted mt-3 text-sm">Chưa có trận trong kỳ</p> :
      <MatchView title="Trạng thái ghi nhận kết quả" chart={
        <figure className="panel mt-3 rounded-lg px-4 py-3" aria-label="Trạng thái ghi nhận kết quả">
          <div className="relative flex h-3" aria-hidden="true">
            {segments.map(s => <div key={s.label} className="status-segment"
              style={{ width: 100 * s.count / started + "%", background: s.color }}>
              {s.count > 0 && <span className="chart-tip left-1/2 -translate-x-1/2">
                {s.label} · {fraction(s.count, started)}
              </span>}
            </div>)}
          </div>
          <figcaption className="mt-2 flex flex-wrap justify-between gap-x-4 gap-y-2 text-[.8125rem]">
            {segments.map(s => {
              const content = <><span className="mr-2 inline-block size-2.5" style={{ background: s.color }} />
                {s.label} <b>{formatNumber(s.count)}</b> <span className="muted">({percent.format(s.count / started)})</span></>;
              const tip = <span aria-hidden="true" className={"chart-tip " + (s.href === scope.results ? "left-0" : "right-0")}>
                {formatNumber(s.count)} / {formatNumber(started)} trận
              </span>;
              return <Link key={s.label} className="chart-point hover:underline" href={s.href}>{content}{tip}</Link>;
            })}
          </figcaption>
        </figure>
      }>
        <table aria-label="Trạng thái ghi nhận kết quả" className="finance-table w-full text-sm tabular-nums">
          <thead><tr><th scope="col">Trạng thái</th><th scope="col" className="text-right">Số trận</th>
            <th scope="col" className="text-right">Tỷ lệ</th></tr></thead>
          <tbody>{segments.map(s => <tr key={s.label}>
            <th scope="row"><Link className="admin-link" href={s.href}>{s.label}</Link></th>
            <td className="text-right">{formatNumber(s.count)}</td>
            <td className="text-right">{percent.format(s.count / started)}</td>
          </tr>)}</tbody>
        </table>
      </MatchView>}
  </section>;
}

function Metric({ label, children }: { label: ReactNode; children: ReactNode }) {
  return <div className="flex flex-wrap items-baseline justify-between gap-x-2">
    <dt className="muted">{label}</dt><dd className="font-semibold">{children}</dd>
  </div>;
}

async function OfficialMatches({ data, href }: { data: Promise<AdminMatchAnalytics | null>; href: string }) {
  const report = await data;
  if (!report) return <Unavailable />;
  const { activity, departureRate: departures, results } = report;
  const maps = [...(activity?.maps ?? [])].sort((a, b) => b.started - a.started ||
    matchMapLabel(a.mapId ?? "").localeCompare(matchMapLabel(b.mapId ?? ""), "vi"));
  const peak = maps[0]?.started;
  const wins = results?.every(row => validCount(row.wins) && validCount(row.results) && row.wins <= row.results)
    ? fraction(results.reduce((sum, row) => sum + row.wins, 0), results.reduce((sum, row) => sum + row.results, 0)) : "—";
  return <>
    <h3 className="muted mb-2">Lượt bắt đầu theo bản đồ</h3>
    {!activity || !maps.every(row => validCount(row.started)) ? <p>Chưa có số liệu bản đồ</p>
      : !peak ? <p>Chưa có trận chính thức trong kỳ</p> :
      <CountReport title="Lượt bắt đầu theo bản đồ" category="Bản đồ" unit="trận"
        rows={maps.map(row => [matchMapLabel(row.mapId ?? ""), row.started])} chart={
        <ul className="space-y-2">
          {maps.map(({ mapId, started }) => {
            const label = matchMapLabel(mapId ?? "");
            return <li key={mapId} tabIndex={0} className="chart-point grid grid-cols-[minmax(0,1.4fr)_1fr_auto] items-center gap-3">
              <span>{label}</span>
              <span className="h-2 rounded-sm bg-[var(--line)]"><span className="block h-full rounded-sm bg-[var(--series)]" style={{ width: 100 * started / peak + "%" }} /></span>
              <strong className="min-w-5 text-right">{formatNumber(started)}</strong>
              <span className="chart-tip right-0" aria-hidden="true">{label} · {formatNumber(started)} lượt bắt đầu</span>
            </li>;
          })}
        </ul>
      } />}
    <dl className="mt-3 space-y-2 border-t border-[var(--line)] pt-3">
      <Metric label="Thắng / kết quả trong kỳ">{wins}</Metric>
      <Metric label="Người đạt mốc trận thứ hai">{fraction(activity?.secondMatchPlayers, activity?.players)}</Metric>
      <Metric label={<Link href={href + "#departures"} className="admin-link">Lượt rời trận đã xác nhận</Link>}>
        {fraction(departures?.confirmedDepartures, departures?.classifiedParticipations)}
      </Metric>
      {!!departures?.classifiedParticipations && <Metric label="Người đã rời trận">{formatNumber(departures.confirmedPlayers)}</Metric>}
    </dl>
  </>;
}

async function Quality({ data }: { data: Promise<AdminGameQuality | null> }) {
  const report = await data;
  if (!report) return <Unavailable />;
  if (!report.builds.length) return <p className="muted">Chưa có mẫu đo trong kỳ.</p>;
  const { hostFps, clientFps, averagePing, pingCount, roomFailures, roomAttempts } = qualitySummary(report.builds);
  const p95 = report.pingP95;
  return <dl className="space-y-2">
    <Metric label="Vào phòng thất bại">{fraction(roomFailures, roomAttempts)}</Metric>
    <Metric label={`Host / Client · ${formatNumber(report.players)} người`}>{hostFps} / {clientFps}</Metric>
    <Metric label={`Ping trung bình · ${formatNumber(pingCount)} mẫu`}>{averagePing}</Metric>
    <Metric label="Ping P95">{p95 && p95.samples > 0 && pingCount > 0 && validCount(p95.milliseconds)
      ? formatNumber(p95.milliseconds) + " ms · " + formatNumber(p95.samples) + " mẫu" : "—"}</Metric>
  </dl>;
}

async function Stability({ data, href }: { data: Promise<AdminMatchAnalytics | null>; href: string }) {
  const report = await data;
  if (!report) return <Unavailable message="Chưa tải được dữ liệu kết nối" />;
  const sample = report.disconnections;
  const reconnect = report.timings?.find(row => row.kind === "Reconnect");
  return <dl className="mt-3 space-y-2 border-t border-[var(--line)] pt-3">
    <Metric label={<Link href={href} className="admin-link">Lượt mất kết nối trong trận</Link>}>
      {fraction(sample?.disconnectedParticipations, sample?.observedParticipations)}
    </Metric>
    {sample && <Metric label="Sự kiện / người bị ảnh hưởng">{formatNumber(sample.events)} / {formatNumber(sample.players)}</Metric>}
    {reconnect && <Metric label="Kết nối lại">{formatNumber(reconnect.succeeded)} thành công · {formatNumber(reconnect.failed)} lỗi
      {" · "}{formatNumber(reconnect.cancelled)} hủy · {formatNumber(reconnect.pending)} chờ</Metric>}
  </dl>;
}

async function Players({ data }: { data: Promise<AdminGameActivity | null> }) {
  const report = await data;
  if (!report) return <Unavailable />;
  return <>
    <dl className="flex flex-wrap gap-x-6 gap-y-1">
      <Metric label="Hôm nay">{formatNumber(report.todayPlayers)}</Metric>
      <Metric label="Người chơi cũ quay lại trong kỳ">{formatNumber(report.players?.returningPlayers)}</Metric>
    </dl>
    <PlayerTrend report={report} />
  </>;
}

async function Economy({ data }: { data: Promise<AdminFinanceReport | null> }) {
  const report = await data;
  if (!report) return <Unavailable />;
  return <FinanceSummaryCards report={report} />;
}

function ReportHeader({ title, href, label }: { title: string; href: string; label: string }) {
  return <div className="mb-3 flex flex-wrap items-baseline justify-between gap-x-2">
    <h2 className="admin-section-title">{title}</h2>
    <Link href={href} className="admin-link" aria-label={label}>Xem báo cáo <span aria-hidden="true">↗</span></Link>
  </div>;
}

export default async function AdminDashboard({ searchParams }: { searchParams: Promise<SearchParams> }) {
  const params = await searchParams;
  const { days } = financeOptions(params);
  const matches = matchFilters(params);
  const quality = qualityFilters(params);
  const query = queryString({ days });
  const matchQuery = queryString({ days, ...matches });
  const qualityQuery = queryString({ days, ...quality });
  const matchHref = "/admin/activity/matches" + matchQuery;
  const dashboard = adminApi.dashboard(query).catch(localFailure);
  const finance = adminApi.finance(query).catch(localFailure);
  const players = adminApi.gameActivity(days).catch(localFailure);
  const official = adminApi.gameMatchAnalytics(matchQuery).catch(localFailure);
  const performance = adminApi.gameQuality(qualityQuery).catch(localFailure);
  const matchScope = [matches.map && matchMapLabel(matches.map), matches.difficulty && matchDifficultyLabel(matches.difficulty)].filter(Boolean).join(" · ");
  return <div className="overview space-y-3 text-sm tabular-nums">
    <div className="flex flex-wrap items-center justify-between gap-2">
      <PageHeader title="Tổng quan vận hành" />
      <div className="flex flex-wrap items-center gap-2">
        <FinancePeriod path="/admin" days={days} filters={{ ...matches, ...quality }} />
        <DashboardRefresh label="Làm mới" />
      </div>
    </div>
    <div key={matchQuery + qualityQuery} className="space-y-3">
      <Suspense fallback={<Loading />}><Live data={dashboard} /></Suspense>
      <section className="overview-alerts panel">
        <h2 className="font-semibold">Cần kiểm tra trong kỳ
          <Suspense fallback={null}><AlertPeriod data={dashboard} days={days} /></Suspense>
        </h2>
        <Suspense fallback={<Loading />}><MatchAlert data={dashboard} /></Suspense>
        <Suspense fallback={<Loading />}><PaymentAlert data={finance} /></Suspense>
      </section>
      <Suspense fallback={<Loading />}><Operations data={dashboard} /></Suspense>
      <div className="overview-grid">
        <Panel>
          <ReportHeader title="Người mở game theo ngày" href={"/admin/activity" + query} label="Xem hoạt động người chơi" />
          <Suspense fallback={<Loading />}><Players data={players} /></Suspense>
        </Panel>
        <Panel>
          <ReportHeader title="Trận chính thức" href={matchHref} label="Xem báo cáo trận chính thức" />
          {matchScope && <p className="mb-2">{matchScope}</p>}
          <Suspense fallback={<Loading />}><OfficialMatches data={official} href={matchHref} /></Suspense>
        </Panel>
        <section aria-label={financeCopy.overview} className="overview-finance">
          <ReportHeader title={financeCopy.overview} href={"/admin/finance" + query} label={financeCopy.reportLink} />
          <Suspense fallback={<Loading />}><Economy data={finance} /></Suspense>
        </section>
        <Panel>
          <ReportHeader title="Chất lượng chơi" href={"/admin/activity/quality" + qualityQuery} label="Xem báo cáo chất lượng chơi" />
          {(quality.version || quality.build) && <p className="mb-2 break-all">Bản {quality.version} {quality.build}</p>}
          <Suspense fallback={<Loading />}><Quality data={performance} /></Suspense>
          {matchScope && <p className="mt-3">{matchScope}</p>}
          <Suspense fallback={<Loading />}><Stability data={official} href={matchHref} /></Suspense>
        </Panel>
      </div>
    </div>
  </div>;
}
