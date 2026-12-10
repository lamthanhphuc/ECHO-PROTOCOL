import Link from "next/link";
import { notFound } from "next/navigation";
import { CopyReference } from "@/components/admin/copy-reference";
import { PageHeader, Panel } from "@/components/ui/panel";
import { StatusBadge } from "@/components/ui/status-badge";
import { playerApi } from "@/lib/api/server-api";
import { BackendApiError } from "@/lib/errors";
import type { SearchParams } from "@/lib/types/common";
import { formatAdminDate, formatMoney, formatNumber, listReturnHref, paymentProductLabel } from "@/lib/utils/format";

export default async function PaymentDetailsPage({ params, searchParams }: {
  params: Promise<{ paymentOrderId: string }>;
  searchParams: Promise<SearchParams>;
}) {
  const [{ paymentOrderId }, query] = await Promise.all([params, searchParams]);
  const order = await playerApi.paymentOrder(paymentOrderId).catch((error: unknown) => {
    if (error instanceof BackendApiError && error.status === 404) notFound();
    throw error;
  });
  const itemOrder = order.fulfillmentKind === "INVENTORY_ITEM";
  return <>
    <Link className="admin-link mb-4 inline-block" href={listReturnHref("/wallet/history", query.from)}>← Lịch sử thanh toán</Link>
    <PageHeader title="Chi tiết thanh toán" description={paymentProductLabel(order.productReference, order.walletCreditAmount)} />
    <Panel className="max-w-3xl">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <p className="text-xl font-semibold">{formatMoney(order.amount, order.currency)}</p>
        <StatusBadge status={order.status} />
      </div>
      {order.status === "PAID" && <p className="muted mt-2 text-sm">{itemOrder ? "Đang chờ cấp vật phẩm vào kho đồ." : "Đang chờ cộng Credits vào ví."}</p>}
      <dl className="mt-4 grid gap-3 text-sm sm:grid-cols-2 [&_dt]:muted">
        <div><dt>Tạo đơn</dt><dd>{formatAdminDate(order.createdAtUtc)}</dd></div>
        <div><dt>Cổng thanh toán</dt><dd>{order.provider}</dd></div>
        {order.paidAtUtc && <div><dt>Đã nhận tiền</dt><dd>{formatAdminDate(order.paidAtUtc)}</dd></div>}
        {order.status === "FULFILLED" && <div>
          <dt>{itemOrder ? "Đã cấp vật phẩm" : "Đã cộng Credits"}</dt>
          <dd>{!itemOrder && order.walletCreditAmount != null && `${formatNumber(order.walletCreditAmount)} Credits · `}{formatAdminDate(order.fulfilledAtUtc)}</dd>
        </div>}
      </dl>
      <div className="mt-4 border-t border-[var(--line)] pt-3">
        <CopyReference label="Mã đơn để tra cứu" value={order.paymentOrderId} />
      </div>
    </Panel>
  </>;
}
