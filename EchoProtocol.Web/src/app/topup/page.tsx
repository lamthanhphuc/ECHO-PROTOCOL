import Link from "next/link";
import { backendRequest } from "@/lib/api/backend-client";
import type { PaymentCatalog } from "@/lib/types/payment";
import { formatMoney, formatNumber } from "@/lib/utils/format";
import { PageHeader } from "@/components/ui/panel";

export const metadata = { title: "Các gói nạp Credits" };
export const dynamic = "force-dynamic";

export default async function TopUpPage() {
  const catalog = await backendRequest<PaymentCatalog>("/api/payments/catalog");

  return <main className="mx-auto max-w-4xl px-4 py-8 sm:px-6 sm:py-12">
    <PageHeader title="Các gói nạp Credits" description="Dùng Credits để mua vật phẩm trong game. Đăng nhập để tiếp tục với gói đã chọn." />
    {catalog.items.length === 0 ? <p className="muted">Hiện chưa có gói nạp khả dụng.</p> :
      <div className="grid gap-3 sm:grid-cols-2">
        {catalog.items.map(item => <article key={item.productReference} className="panel flex flex-wrap items-center justify-between gap-3 rounded-lg px-4 py-3">
          <div className="min-w-0 max-w-full">{item.revision ? <p className="mb-1 break-words text-sm">{item.displayName}</p> : null}
            <h2 className="font-semibold">{formatNumber(item.walletCredit)} Credits</h2>
            <p className="muted mt-1 text-sm tabular-nums">{formatMoney(item.amount, item.currency)}</p></div>
          <Link className="button" href={`/wallet?product=${encodeURIComponent(item.productReference)}`}>Chọn gói</Link>
        </article>)}
      </div>}
  </main>;
}
