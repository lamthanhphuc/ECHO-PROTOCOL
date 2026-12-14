import { PlayerRefresh } from "@/components/player/player-refresh";
import Link from "next/link";
import { PaymentFlowButton } from "@/components/payments/payment-flow-button";
import { WalletNavigation } from "@/components/player/wallet-navigation";
import { PageHeader, Panel } from "@/components/ui/panel";
import { playerApi } from "@/lib/api/server-api";
import type { SearchParams } from "@/lib/types/common";
import { formatMoney, formatNumber, param } from "@/lib/utils/format";

export const metadata = { title: "Ví của tôi" };

export default async function WalletPage({ searchParams }: { searchParams: Promise<SearchParams> }) {
  const [profile, catalog, query] = await Promise.all([playerApi.profile(), playerApi.paymentCatalog(), searchParams]);
  const product = param(query.product);
  const selectedItem = catalog.items.find(item => item.productReference === product);
  const items = selectedItem ? [selectedItem] : catalog.items;
  return <>
    <div className="flex flex-wrap items-start justify-between gap-x-3">
      <PageHeader title="Ví" />
      <PlayerRefresh />
    </div>
    <WalletNavigation path="/wallet" />
    <div className="grid max-w-4xl gap-4">
      <Panel>
        <p className="muted text-sm">Số dư hiện tại</p>
        <p className="mt-1 text-3xl font-semibold tabular-nums">{formatNumber(profile.walletBalance)} Credits</p>
        <p className="muted mt-2 text-sm">Dùng chung với Credits trong game.</p>
      </Panel>
      <Panel>
        <h2 className="text-lg font-semibold">{selectedItem ? "Gói đã chọn" : "Chọn gói nạp"}</h2>
        {product && !selectedItem && <p className="mt-2 text-sm text-amber-200" role="alert">Gói đã chọn đã ngừng bán. Hãy chọn gói còn khả dụng.</p>}
        {!items.length ? <p className="muted mt-3 text-sm">Hiện chưa có gói nạp khả dụng.</p> : <div className="mt-2 divide-y divide-[var(--line)]">
          {items.map(item => <article key={item.productReference} className="flex flex-wrap items-start justify-between gap-3 py-3">
            <div className="min-w-0 max-w-full">
              {item.revision ? <p className="mb-1 break-words text-sm">{item.displayName}</p> : null}
              <h3 className="font-semibold">{formatNumber(item.walletCredit)} Credits</h3>
              <p className="muted mt-1 text-sm tabular-nums">{formatMoney(item.amount, item.currency)}</p>
            </div>
            <PaymentFlowButton key={item.revision} productReference={item.productReference} provider={item.provider} expectedRevision={item.revision ?? 0} />
          </article>)}
        </div>}
        {selectedItem && <Link className="admin-link mt-2 inline-block text-sm" href="/wallet">Xem tất cả gói</Link>}
      </Panel>
    </div>
  </>;
}
