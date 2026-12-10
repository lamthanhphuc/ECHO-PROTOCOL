import Link from "next/link";
import { redirect } from "next/navigation";
import { WalletHistoryRow } from "@/components/player/wallet-history-row";
import { WalletNavigation } from "@/components/player/wallet-navigation";
import { EmptyState } from "@/components/ui/empty-state";
import { Pagination } from "@/components/ui/pagination";
import { PageHeader } from "@/components/ui/panel";
import { StatusBadge } from "@/components/ui/status-badge";
import { playerApi } from "@/lib/api/server-api";
import type { SearchParams } from "@/lib/types/common";
import { formatMoney, paymentProductLabel, param, queryString } from "@/lib/utils/format";

export const metadata = { title: "Lịch sử thanh toán" };
const path = "/wallet/history";
const pageSize = 20;

export default async function PaymentHistoryPage({ searchParams }: { searchParams: Promise<SearchParams> }) {
  const requestedPage = Number(param((await searchParams).page));
  const page = Number.isSafeInteger(requestedPage) && requestedPage > 0
    ? Math.min(requestedPage, Math.floor(2_147_483_647 / pageSize)) : 1;
  const history = await playerApi.paymentHistory(page, pageSize);
  if (page > Math.max(1, history.totalPages)) {
    redirect(path + queryString({ page: history.totalPages > 1 ? history.totalPages : undefined }));
  }
  const from = page > 1 ? path + queryString({ page }) : undefined;
  return <>
    <PageHeader title="Lịch sử thanh toán" />
    <WalletNavigation path={path} />
    <div className="max-w-4xl">
      {history.items.length === 0 ? <EmptyState title="Chưa có giao dịch thanh toán">
        <Link className="button button-secondary mt-3" href="/wallet">Xem các gói nạp Credits</Link>
      </EmptyState> : <ul className="panel divide-y divide-[var(--line)] rounded-lg" aria-label="Đơn thanh toán">
        {history.items.map(order => <WalletHistoryRow key={order.paymentOrderId} date={order.createdAtUtc}
          amount={formatMoney(order.amount, order.currency)} status={<StatusBadge status={order.status} />}
          title={<Link className="admin-link" href={path + "/" + encodeURIComponent(order.paymentOrderId) + queryString({ from })}>
            {paymentProductLabel(order.productReference, order.walletCreditAmount)}
          </Link>}>
          {order.status === "PAID" && <p className="muted mt-1 text-xs">Đang chờ cấp phát</p>}
        </WalletHistoryRow>)}
      </ul>}
      <Pagination page={history.page} totalPages={history.totalPages} pathname={path} />
    </div>
  </>;
}
