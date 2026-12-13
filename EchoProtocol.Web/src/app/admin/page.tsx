import Link from "next/link";
import { Suspense } from "react";
import { RoomStatus } from "@/components/admin/connection-evidence";
import { DashboardRefresh } from "@/components/admin/dashboard-refresh";
import { financeCopy, financeOptions } from "@/components/admin/finance-copy";
import { FinancePeriod } from "@/components/admin/finance-period";
import { FinanceSummaryCards } from "@/components/admin/finance-totals";
import { EmptyState } from "@/components/ui/empty-state";
import { PageHeader, Panel } from "@/components/ui/panel";
import { adminApi } from "@/lib/api/server-api";
import { BackendApiError } from "@/lib/errors";
import type { AdminDashboard as DashboardData } from "@/lib/types/admin";
import type { SearchParams } from "@/lib/types/common";
import { formatAdminDate, formatNumber, queryString } from "@/lib/utils/format";
import { vietnamDateTimeInput } from "@/lib/utils/vietnam-time";

function localFailure(error: unknown) {
  if (error instanceof BackendApiError && error.status !== 403) return null;
  throw error;
}

async function DashboardFinance({ days }: { days: number }) {
  const report = await adminApi.finance(queryString({ days })).catch(localFailure);
  return report ? <FinanceSummaryCards report={report} />
    : <Panel><p role="status">{financeCopy.unavailable}</p></Panel>;
}

async function DashboardActivity({ data, days }: { days: number; data: Promise<DashboardData | null> }) {
  const dashboard = await data;
  if (!dashboard) return <Panel><p role="status">Chưa tải được số liệu phòng, trận và người chơi.</p></Panel>;
  const live = [
    { label: "Phòng đang mở", value: dashboard.activeRooms, href: "/admin/matches?tab=rooms&activeOnly=true" },
    { label: "Trận đang diễn ra", value: dashboard.activeMatches, href: "/admin/matches?tab=matches&status=InMatch&liveOnly=true" },
    { label: "Người chơi có hoạt động gần đây", value: dashboard.onlinePlayersEstimate, href: "/admin/users?onlineEstimateOnly=true" },
  ];
  const activity = dashboard.activity;
  const scope = { tab: "matches", reportScope: "operations", observedAtUtc: dashboard.observedAtUtc,
    startedFrom: vietnamDateTimeInput(activity?.fromUtc).slice(0, 10),
    startedTo: vietnamDateTimeInput(dashboard.observedAtUtc).slice(0, 10) };
  return <div className="space-y-4">
    {activity && <section aria-labelledby="activity-title">
      <div className="mb-3 flex flex-wrap items-baseline justify-between gap-2">
        <div>
          <h2 id="activity-title" className="admin-section-title">Hoạt động trong game</h2>
          <p className="muted mt-1 text-sm">Tất cả trận bắt đầu trong kỳ</p>
        </div>
        <div className="flex flex-wrap items-baseline gap-x-4 gap-y-1 text-sm">
          <p className="muted">Cập nhật {formatAdminDate(dashboard.observedAtUtc)}</p>
          <Link href={`/admin/activity?days=${days}`} className="admin-link">Xem hoạt động người chơi</Link>
        </div>
      </div>
      <div className="grid gap-3 sm:grid-cols-3">
        <div className="panel operation-metric">
          <p>Người chơi đã vào trận</p>
          <strong>{formatNumber(activity.players)}</strong>
          <span className="muted text-xs">Tính mỗi người một lần</span>
        </div>
        <Link className="panel operation-metric" href={"/admin/matches" + queryString(scope)}>
          <p>Trận đã bắt đầu</p><strong>{formatNumber(activity.started)}</strong>
        </Link>
        <Link className="panel operation-metric" href={"/admin/matches" + queryString({ ...scope, outcomes: "WIN,LOSE" })}>
          <p>Trận có kết quả</p><strong>{formatNumber(activity.withResult)}</strong>
        </Link>
      </div>
      {activity.missingResult > 0 && <Link className="panel operation-attention mt-3"
        href={"/admin/matches" + queryString({ ...scope, missingResultOnly: "true" })}>
        <span><strong>Trận cần xem</strong><span className="muted mt-1 block text-sm">Đã kết thúc, chưa có kết quả</span></span>
        <span className="operation-warning">{formatNumber(activity.missingResult)} trận <span aria-hidden="true">›</span></span>
      </Link>}
    </section>}
    <Panel className="operation-live">
      <div className="mb-3 flex flex-wrap items-baseline justify-between gap-2">
        <h2 className="admin-section-title">Đang hoạt động</h2>
        <Link href="/admin/users?role=PLAYER" className="admin-link text-sm">{formatNumber(dashboard.registeredPlayers)} người chơi đã đăng ký</Link>
      </div>
      <div className="grid gap-3 sm:grid-cols-3">
        {live.map(metric => <Link key={metric.href} href={metric.href} className="operation-live-link">
          <span>{metric.label}</span><strong className="tabular-nums">{formatNumber(metric.value)}</strong>
        </Link>)}
      </div>
    </Panel>
  </div>;
}

async function RecentRooms({ data }: { data: Promise<DashboardData | null> }) {
  const dashboard = await data;
  if (!dashboard) return null;
  return <Panel className="mt-5">
      <div className="mb-4 flex flex-wrap items-center justify-between gap-2">
        <h2 className="admin-section-title">Phòng gần đây</h2>
        <div className="flex flex-wrap gap-x-4 gap-y-2 text-sm">
          <Link className="admin-link" href="/admin/matches?tab=matches&flaggedOnly=true">Trận cần kiểm tra</Link>
          <Link className="admin-link" href="/admin/matches?tab=rooms">Xem danh sách</Link>
        </div>
      </div>
      {dashboard.recentRooms.length === 0 ? <EmptyState title="Chưa có phòng được ghi nhận" /> :
        <ul className="divide-y divide-[var(--line)]">
          {dashboard.recentRooms.map(room => <li key={room.roomInstanceId} className="grid grid-cols-[minmax(0,1fr)_minmax(0,1fr)] gap-3 py-3">
            <div className="min-w-0">
              <Link className="admin-link break-words font-semibold" href={"/admin/rooms/" + room.roomInstanceId}>{room.fusionSessionName}</Link>
              <p className="muted mt-1 break-words text-xs">{room.hostUsername || "—"} · {formatAdminDate(room.createdAtUtc)}</p>
            </div>
            <div className="justify-self-end"><RoomStatus room={room} observedAtUtc={dashboard.observedAtUtc} /></div>
          </li>)}
        </ul>}
  </Panel>;
}

export default async function AdminDashboard({ searchParams }: { searchParams: Promise<SearchParams> }) {
  const { days } = financeOptions(await searchParams);
  const copy = financeCopy;
  const dashboard = adminApi.dashboard(queryString({ days })).catch(localFailure);
  return <>
    <div className="flex flex-wrap items-start justify-between gap-3">
      <PageHeader title="Tổng quan vận hành" />
      <div className="flex flex-wrap items-center gap-2">
        <FinancePeriod path="/admin" days={days} />
        <DashboardRefresh label="Làm mới" />
      </div>
    </div>
    <Suspense fallback={<Panel><p role="status">Đang tải số liệu phòng, trận và người chơi…</p></Panel>}>
      <DashboardActivity data={dashboard} days={days} />
    </Suspense>
    <section aria-labelledby="dashboard-finance-title" className="mt-5">
      <div className="mb-3 flex flex-wrap items-center justify-between gap-3">
        <h2 id="dashboard-finance-title" className="admin-section-title">{copy.overview}</h2>
        <Link className="admin-link text-sm" href={"/admin/finance" + queryString({ days })}>{copy.reportLink}</Link>
      </div>
      <Suspense key={days} fallback={<Panel><p role="status">{copy.loading}</p></Panel>}>
        <DashboardFinance days={days} />
      </Suspense>
    </section>
    <Suspense fallback={null}>
      <RecentRooms data={dashboard} />
    </Suspense>
  </>;
}
