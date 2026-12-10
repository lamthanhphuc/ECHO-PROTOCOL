import Link from "next/link";
import { FinanceSummaryCards } from "@/components/admin/finance-totals";
import { PageHeader, Panel } from "@/components/ui/panel";
import { ShopItemImage } from "@/components/ui/shop-item-image";
import { adminApi } from "@/lib/api/server-api";
import type { SearchParams } from "@/lib/types/common";
import { formatAdminDate, formatMoney, formatNumber, param, queryString } from "@/lib/utils/format";

const periods = [[1, "Hôm nay"], [7, "7 ngày"], [30, "30 ngày"], [90, "90 ngày"]] as const;
const reference = /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i;
const credits = (amount: number) => formatNumber(amount) + " Credits";

export default async function FinancePage({ searchParams }: { searchParams: Promise<SearchParams> }) {
  const raw = await searchParams;
  const requested = Number(param(raw.days));
  const days = periods.some(([value]) => value === requested) ? requested : 30;
  const requestedUser = param(raw.userId);
  const userId = reference.test(requestedUser) ? requestedUser : "";
  const [report, user] = await Promise.all([
    adminApi.finance(queryString({ days, userId })),
    userId ? adminApi.user(userId) : undefined,
  ]);
  const filters = { userId, fromUtc: report.fromUtc, toUtc: report.toUtc };
  return <>
    <PageHeader title="Nạp và chi tiêu" description={user ? user.displayName ?? user.username : undefined} />
    <Panel className="mb-4">
      <form className="flex flex-wrap items-end gap-3" aria-label="Khoảng thời gian">
        <label className="admin-field">Khoảng thời gian<select className="input" name="days" defaultValue={days}>
          {periods.map(([value, label]) => <option value={value} key={value}>{label}</option>)}
        </select></label>
        {userId && <input type="hidden" name="userId" value={userId} />}
        <button className="button">Áp dụng</button>
        {userId && <Link className="admin-link py-2" href="/admin/finance">Xem tất cả người chơi</Link>}
      </form>
    </Panel>
    <FinanceSummaryCards report={report} />
    <nav aria-label="Giao dịch liên quan" className="my-4 flex flex-wrap gap-3">
      <Link className="button button-secondary" href={"/admin/payments" + queryString({ ...filters, dateBy: "paid" })}>Xem thanh toán</Link>
      <Link className="button button-secondary" href={"/admin/wallet-transactions" + queryString({ ...filters, type: "PAYMENT_FULFILLMENT" })}>Xem Credits đã cộng</Link>
      <Link className="button button-secondary" href={"/admin/purchases" + queryString(filters)}>Xem lượt mua vật phẩm</Link>
    </nav>
    <div className="grid gap-4 xl:grid-cols-2">
      <Panel>
        <h2 className="admin-section-title">Vật phẩm được mua nhiều</h2>
        {report.topItems.length === 0 ? <p className="muted mt-2">Chưa có lượt mua trong khoảng đã chọn.</p> :
          <ul className="mt-2 divide-y divide-[var(--line)]">{report.topItems.map(item => <li key={item.itemId} className="flex items-center gap-3 py-3">
            <ShopItemImage itemId={item.itemId} name={item.name} />
            <div className="min-w-0">
              <Link className="admin-link break-words font-medium" href={"/admin/purchases" + queryString({ ...filters, shopItemId: item.itemId })}>{item.name}</Link>
              <p className="muted text-sm">{formatNumber(item.purchases)} lượt mua · {credits(item.creditsSpent)} đã chi</p>
            </div>
          </li>)}</ul>}
      </Panel>
      <Panel>
        <h2 className="admin-section-title">Đã trả tiền, chờ cộng Credits</h2>
        {report.awaitingCreditsCount === 0 ? <p className="muted mt-2">Không có đơn chờ cộng Credits trong khoảng đã chọn.</p> : <>
          <p className="muted mt-2 text-sm">{report.awaitingCreditsCount} đơn đang chờ</p>
          <ul className="mt-2 divide-y divide-[var(--line)]">{report.awaitingCredits.map(order => <li key={order.paymentOrderId} className="py-3">
            <Link className="admin-link font-medium" href={"/admin/payments/" + order.paymentOrderId}>{order.username} · {formatMoney(order.amount, order.currency)}</Link>
            <p className="muted text-sm">{formatAdminDate(order.paidAtUtc)}</p>
          </li>)}</ul>
          <Link className="admin-link" href={"/admin/payments" + queryString({ ...filters, status: "PAID", dateBy: "paid" })}>Xem các đơn chờ xử lý</Link>
        </>}
      </Panel>
    </div>
    <Panel className="mt-4">
      <h2 id="nguoi-choi-chua-mua" className="admin-section-title scroll-mt-4">Danh sách người chơi đã nạp, chưa mua</h2>
      {report.withoutPurchaseCount === 0 ? <p className="muted mt-2">Không có người chơi phù hợp trong khoảng đã chọn.</p> :
        <>
          {report.withoutPurchaseCount > report.withoutPurchase.length &&
            <p className="muted mt-2 text-sm">Hiện 20 người nạp gần nhất trong {report.withoutPurchaseCount} người phù hợp.</p>}
          <ul className="mt-2 divide-y divide-[var(--line)]">{report.withoutPurchase.map(player => <li key={player.userId} className="flex flex-wrap items-center justify-between gap-x-4 gap-y-1 py-3">
            <Link className="admin-link break-words font-medium" href={"/admin/finance" + queryString({ days, userId: player.userId })}>{player.username}</Link>
            <p className="muted text-sm">Đã nạp trong kỳ {credits(player.creditsAdded)} · Số dư hiện tại {credits(player.balance)}</p>
          </li>)}</ul>
        </>}
    </Panel>
  </>;
}
