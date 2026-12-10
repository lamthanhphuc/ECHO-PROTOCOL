import Link from "next/link";
import { Suspense } from "react";
import { RoomStatus } from "@/components/admin/connection-evidence";
import { DashboardRefresh } from "@/components/admin/dashboard-refresh";
import { FinanceSummaryCards } from "@/components/admin/finance-totals";
import { EmptyState } from "@/components/ui/empty-state";
import { PageHeader, Panel } from "@/components/ui/panel";
import { StatusBadge } from "@/components/ui/status-badge";
import { adminApi } from "@/lib/api/server-api";
import { BackendApiError } from "@/lib/errors";
import { formatAdminDate, formatMoney, formatNumber, paymentProductLabel } from "@/lib/utils/format";

const financeDays = 30;

function localFailure(error: unknown) {
  if (error instanceof BackendApiError && error.status !== 403) return null;
  throw error;
}

async function DashboardFinance() {
  const report = await adminApi.finance(`?days=${financeDays}`).catch(localFailure);
  return report ? <FinanceSummaryCards report={report} dashboardDays={financeDays} />
    : <Panel><p role="status">Chưa tải được số liệu nạp và chi tiêu.</p></Panel>;
}

async function DashboardActivity() {
  const dashboard = await adminApi.dashboard().catch(localFailure);
  if (!dashboard) return <Panel><p role="status">Chưa tải được số liệu phòng, trận và người chơi.</p></Panel>;
  const metrics = [
    { label: "Phòng đang mở", value: dashboard.activeRooms, href: "/admin/matches?tab=rooms&activeOnly=true" },
    { label: "Trận đang diễn ra", value: dashboard.activeMatches, href: "/admin/matches?tab=matches&status=InMatch&liveOnly=true" },
    { label: "Người chơi có hoạt động gần đây", value: dashboard.onlinePlayersEstimate, href: "/admin/users?onlineEstimateOnly=true" },
  ];
  return <>
    <div className="mb-3 flex flex-wrap items-baseline justify-between gap-x-4 gap-y-1">
      <h2 className="admin-section-title">Hoạt động game</h2>
      <p className="muted text-sm">Cập nhật lúc {formatAdminDate(dashboard.observedAtUtc)}</p>
    </div>
    <div className="grid gap-3 sm:grid-cols-3">
      {metrics.map(metric => <Link key={metric.href} href={metric.href} className="panel group block rounded-lg p-4 hover:border-[#cf7774] focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-[#ffb5ab]">
        <p className="text-sm font-semibold group-hover:underline">{metric.label}</p>
        <p className="mt-2 text-2xl font-semibold tabular-nums text-white">{formatNumber(metric.value)}</p>
      </Link>)}
    </div>

    <Panel className="mt-5">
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
    </Panel>

  </>;
}

async function RecentPayment() {
  const result = await adminApi.payments("?page=1&pageSize=1").catch(localFailure);
  const payment = result?.items[0];
  if (!payment) return <p className="muted mt-1 text-sm">{result ? "Chưa có thanh toán" : "Chưa tải được thanh toán gần đây."}</p>;
  return <div className="mt-2 space-y-1 text-sm">
    <Link className="admin-link break-words" href={"/admin/payments/" + payment.paymentOrderId}>
      {paymentProductLabel(payment.productReference, payment.walletCreditAmount ?? payment.creditsCredited)}
    </Link>
    <p className="muted">{formatMoney(payment.amount, payment.currency)} · {formatAdminDate(payment.createdAtUtc)}</p>
    <StatusBadge status={payment.status} />
  </div>;
}

async function RecentPurchase() {
  const result = await adminApi.purchases("?page=1&pageSize=1").catch(localFailure);
  const purchase = result?.items[0];
  if (!purchase) return <p className="muted mt-1 text-sm">{result ? "Chưa có giao dịch mua" : "Chưa tải được giao dịch mua gần đây."}</p>;
  return <div className="mt-2 space-y-1 text-sm">
    <p className="break-words">{purchase.shopItemName}</p>
    <p className="muted">{formatNumber(purchase.priceAtPurchase)} Credits · {formatAdminDate(purchase.createdAtUtc)}</p>
    <StatusBadge status={purchase.status} />
  </div>;
}

export default function AdminDashboard() {
  return <>
    <div className="flex flex-wrap items-start justify-between gap-3">
      <PageHeader title="Tổng quan vận hành" />
      <DashboardRefresh label="Làm mới" />
    </div>
    <section aria-labelledby="dashboard-finance-title" className="mb-5">
      <div className="mb-3 flex flex-wrap items-baseline justify-between gap-x-4 gap-y-1">
        <div className="flex flex-wrap items-baseline gap-x-3 gap-y-1">
          <h2 id="dashboard-finance-title" className="admin-section-title">Nạp và chi tiêu</h2>
          <span className="muted text-sm">{financeDays} ngày gần nhất</span>
        </div>
        <Link className="admin-link text-sm" href="/admin/finance" aria-label="Xem chi tiết nạp và chi tiêu">Xem chi tiết</Link>
      </div>
      <Suspense fallback={<Panel><p role="status">Đang tải số liệu nạp và chi tiêu…</p></Panel>}>
        <DashboardFinance />
      </Suspense>
    </section>
    <Suspense fallback={<Panel><p role="status">Đang tải số liệu phòng, trận và người chơi…</p></Panel>}>
      <DashboardActivity />
    </Suspense>
    <Panel className="mt-5">
      <h2 className="admin-section-title mb-3">Giao dịch gần đây</h2>
      <div className="grid gap-4 sm:grid-cols-2">
        <section>
          <Link className="admin-link font-semibold" href="/admin/payments">Thanh toán</Link>
          <Suspense fallback={<p className="muted mt-1 text-sm">Đang tải thanh toán…</p>}><RecentPayment /></Suspense>
        </section>
        <section>
          <Link className="admin-link font-semibold" href="/admin/purchases">Mua vật phẩm</Link>
          <Suspense fallback={<p className="muted mt-1 text-sm">Đang tải giao dịch mua…</p>}><RecentPurchase /></Suspense>
        </section>
      </div>
    </Panel>
  </>;
}
