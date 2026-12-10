import Link from "next/link";
import { redirect } from "next/navigation";
import { WalletHistoryRow } from "@/components/player/wallet-history-row";
import { WalletNavigation } from "@/components/player/wallet-navigation";
import { EmptyState } from "@/components/ui/empty-state";
import { Pagination } from "@/components/ui/pagination";
import { PageHeader } from "@/components/ui/panel";
import { StatusBadge, statusLabel } from "@/components/ui/status-badge";
import { playerApi } from "@/lib/api/server-api";
import type { SearchParams } from "@/lib/types/common";
import { formatAdminDate, formatNumber, param, queryString } from "@/lib/utils/format";

export const metadata = { title: "Lịch sử mua vật phẩm" };
const path = "/wallet/history/purchases";
const pageSize = 20;

export default async function PurchaseHistoryPage({ searchParams }: { searchParams: Promise<SearchParams> }) {
  const requestedPage = Number(param((await searchParams).page));
  const page = Number.isSafeInteger(requestedPage) && requestedPage > 0
    ? Math.min(requestedPage, Math.floor(2_147_483_647 / pageSize)) : 1;
  const history = await playerApi.purchaseHistory(page, pageSize);
  if (page > Math.max(1, history.totalPages)) {
    redirect(path + queryString({ page: history.totalPages > 1 ? history.totalPages : undefined }));
  }
  return <>
    <PageHeader title="Lịch sử mua vật phẩm" />
    <WalletNavigation path={path} />
    <div className="max-w-4xl">
      {history.items.length === 0 ? <EmptyState title="Chưa có giao dịch mua vật phẩm">
        <Link className="button button-secondary mt-3" href="/shop">Mở cửa hàng</Link>
      </EmptyState> : <ul className="panel divide-y divide-[var(--line)] rounded-lg" aria-label="Giao dịch mua vật phẩm">
        {history.items.map(item => <WalletHistoryRow key={item.purchaseId} title={item.itemName}
          date={item.purchasedAtUtc} amount={`${formatNumber(item.pricePaid)} Credits`} status={<StatusBadge status={item.status} />}>
          <p className="muted mt-1 text-xs">{statusLabel(item.category)}</p>
          {item.expiresAtUtc && <p className="muted mt-1 text-xs">Gói 24 giờ · Hết hạn lúc {formatAdminDate(item.expiresAtUtc)}</p>}
        </WalletHistoryRow>)}
      </ul>}
      <Pagination page={history.page} totalPages={history.totalPages} pathname={path} />
    </div>
  </>;
}
