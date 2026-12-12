import Link from "next/link";
import { TransactionTabs } from "@/components/admin/transaction-navigation";
import { notFound } from "next/navigation";
import { CopyReference } from "@/components/admin/copy-reference";
import { financeFormat } from "@/components/admin/finance-copy";
import { PaymentRecoveryButton } from "@/components/admin/payment-recovery-button";
import { PageHeader, Panel } from "@/components/ui/panel";
import { StatusBadge, statusLabel } from "@/components/ui/status-badge";
import { adminApi } from "@/lib/api/server-api";
import { BackendApiError } from "@/lib/errors";
import type { SearchParams } from "@/lib/types/common";
import { formatAdminDate as formatDate, formatMoney, formatNumber, listReturnHref, param, paymentProductLabel, queryString } from "@/lib/utils/format";

const path = "/admin/payments";

export default async function PaymentDetailPage({ params, searchParams }: {
  params: Promise<{ paymentOrderId: string }>;
  searchParams: Promise<SearchParams>;
}) {
  const [{ paymentOrderId }, query] = await Promise.all([params, searchParams]);
  const detail = await adminApi.payment(paymentOrderId).catch((error: unknown) => {
    if (error instanceof BackendApiError && error.status === 404) notFound();
    throw error;
  });
  const { order, fulfillment, walletTransaction, checkout, providerEvents } = detail;
  const legacyFilters = new URLSearchParams(param(query.filters)).toString();
  const backHref = listReturnHref(path, query.from || (legacyFilters ? path + "?" + legacyFilters : undefined));
  const detailHref = path + "/" + order.paymentOrderId + queryString({ from: backHref !== path ? backHref : undefined });
  const fulfilled = Boolean(fulfillment || order.fulfilledAtUtc || order.status === "FULFILLED");
  const paid = Boolean(order.paidAtUtc || order.status === "PAID" || fulfilled);
  const credits = fulfillment ? fulfillment.kind === "WALLET_CREDIT" : order.purpose === "WALLET_CREDIT";
  const credited = credits ? walletTransaction?.amount ?? order.creditsCredited : null;
  const fulfillmentStatus = fulfilled ? "Đã hoàn tất"
    : paid ? (credits ? "Chờ cộng Credits" : "Chờ cấp vật phẩm") : statusLabel(order.status);
  const walletId = walletTransaction?.transactionId ?? fulfillment?.walletTransactionId;
  const creditEntry = fulfillment?.kind === "WALLET_CREDIT" && walletTransaction?.type === "PAYMENT_FULFILLMENT"
    && walletTransaction.amount > 0 && walletTransaction.userId === order.userId ? walletTransaction : null;
  const creditPostingSeconds = order.status === "FULFILLED" && order.paidAtUtc && creditEntry
    ? (Date.parse(creditEntry.createdAtUtc) - Date.parse(order.paidAtUtc)) / 1000 : null;
  const matchedEvidence = providerEvents.some(event => event.normalizedStatus === "PAID" && event.verificationStatus === "VERIFIED"
    && event.provider === order.provider && event.providerEventId === order.providerTransactionId
    && event.amount === order.amount && event.currency === order.currency);

  return <>
    <Link className="mb-4 inline-block admin-link" href={backHref}>← Danh sách thanh toán</Link>
    <PageHeader title="Chi tiết đơn thanh toán" description={paymentProductLabel(order.productReference,
      order.walletCreditAmount ?? (credits ? walletTransaction?.amount : null))} />
    <TransactionTabs active={path} />
    <Panel className="mb-4">
      <dl aria-label="Tóm tắt thanh toán" className="grid gap-4 text-sm sm:grid-cols-3">
        <Field label={paid ? "Số tiền đã trả" : "Số tiền của đơn"}>
          <span className="text-xl font-semibold">{formatMoney(order.amount, order.currency)}</span>
        </Field>
        {credits && <Field label="Credits thực cộng">
          {credited != null ? <span className="text-xl font-semibold">{formatNumber(credited)} Credits</span>
            : <span className="muted">{fulfilled ? "Chưa có số liệu" : "Chưa cộng"}</span>}
        </Field>}
        <Field label="Trạng thái">
          <StatusBadge status={fulfilled ? "FULFILLED" : paid ? "FULFILLMENT_PENDING" : order.status} label={fulfillmentStatus} />
        </Field>
      </dl>
      <dl className="mt-4 grid gap-4 border-t border-[var(--line)] pt-4 text-sm sm:grid-cols-3">
        <Field label="Người dùng"><Link className="admin-link break-words" href={`/admin/users/${order.userId}`}>{order.displayName ?? order.username}</Link></Field>
        <Field label="Cổng thanh toán">{order.provider}</Field>
      </dl>
    </Panel>

    <Panel className="mb-4">
      <h2 className="admin-section-title">Tiến trình thanh toán</h2>
      <ol className="mt-3 divide-y divide-[var(--line)]">
        <li className="flex flex-wrap items-center justify-between gap-2 py-3">
          <div><h3 className="font-semibold">Tạo đơn</h3><p className="muted text-sm">{formatDate(order.createdAtUtc)}</p></div>
          {order.expiresAtUtc && !paid && <p className="muted text-sm">Hết hạn · {formatDate(order.expiresAtUtc)}</p>}
        </li>
        <li className="flex flex-wrap items-center justify-between gap-2 py-3">
          <div><h3 className="font-semibold">Thanh toán</h3>
            <p className="muted text-sm">{order.paidAtUtc ? formatDate(order.paidAtUtc) : "Chưa có mốc nhận tiền"}</p></div>
          <StatusBadge status={paid ? "PAID" : order.status} />
        </li>
        <li className="py-3">
          <div className="flex flex-wrap items-start justify-between gap-2">
            <div>
              <h3 className="font-semibold">{credits ? "Cộng Credits vào ví" : "Cấp vật phẩm"}</h3>
              {(creditEntry || fulfillment?.completedAtUtc || order.fulfilledAtUtc) && <p className="muted text-sm">
                {formatDate(creditEntry?.createdAtUtc ?? fulfillment?.completedAtUtc ?? order.fulfilledAtUtc)}
              </p>}
            </div>
            <p className={fulfilled ? "font-medium text-emerald-300" : paid ? "font-medium text-amber-200" : "muted"}>
              {fulfilled ? (credits ? "Đã cộng Credits" : "Đã cấp vật phẩm") : paid ? (credits ? "Đang chờ cộng Credits" : "Đang chờ cấp vật phẩm") : (credits ? "Chưa cộng Credits" : "Chưa cấp vật phẩm")}
            </p>
          </div>
          {walletTransaction && <p className="mt-2 text-sm">+{formatNumber(walletTransaction.amount)} Credits · Số dư {formatNumber(walletTransaction.balanceBefore)} → {formatNumber(walletTransaction.balanceAfter)} Credits</p>}
          {creditPostingSeconds != null && Number.isFinite(creditPostingSeconds) && creditPostingSeconds >= 0 &&
            <p className="muted mt-1 text-sm">Từ xác nhận đến cộng Credits · {financeFormat("vi").duration(creditPostingSeconds)}</p>}
          {walletId && <Link className="mt-2 inline-block admin-link" href={"/admin/wallet-transactions/" + walletId + queryString({ from: detailHref })}>Xem giao dịch cộng Credits</Link>}
          {fulfillment?.kind === "INVENTORY_ITEM" && fulfillment.inventoryItemId && <Link className="mt-2 inline-block admin-link"
            href={`/admin/users/${encodeURIComponent(order.userId)}` + queryString({ tab: "inventory", inventoryItemId: fulfillment.inventoryItemId }) + "#inventory-item"}>
            Xem vật phẩm trong kho đồ
          </Link>}
          {order.status === "PAID" && !fulfilled && (matchedEvidence
            ? <PaymentRecoveryButton orderId={order.paymentOrderId} />
            : <p className="muted mt-3 text-sm">Chưa có xác nhận khớp với đơn này. Kiểm tra lịch sử từ cổng thanh toán trước khi yêu cầu cấp lại.</p>)}
        </li>
      </ol>
    </Panel>

    <details className="panel mb-4 rounded-lg p-5">
      <summary className="font-semibold">Lịch sử từ cổng thanh toán · {providerEvents.length}</summary>
      {providerEvents.length === 0 ? <p className="muted mt-3 text-sm">Chưa nhận sự kiện thanh toán.</p> : <ol className="mt-3 space-y-4">
        {providerEvents.map(event => <li key={event.paymentProviderEventId} className="border-t border-[var(--line)] pt-3">
          <div className="flex flex-wrap items-center gap-2 text-sm">
            <StatusBadge status={event.normalizedStatus} /><span>{statusLabel(event.processingOutcome)}</span>
            <span className="muted">{statusLabel(event.verificationStatus)}</span>
          </div>
          <p className="muted mt-1 text-sm">{formatDate(event.receivedAtUtc)} · {formatMoney(event.amount, event.currency ?? order.currency)}</p>
          <details className="muted mt-2 text-xs"><summary>Mã giao dịch và thời gian xử lý</summary>
            <CopyReference label="Mã sự kiện tại cổng thanh toán" value={event.providerEventId} alwaysVisible />
            {event.processedAtUtc && <p className="mt-2">Xử lý lúc · {formatDate(event.processedAtUtc)}</p>}
          </details>
        </li>)}
      </ol>}
    </details>

    <details className="panel rounded-lg p-5">
      <summary className="font-semibold">Thông tin kỹ thuật</summary>
      <div className="mt-4 grid gap-3 sm:grid-cols-2">
        <CopyReference label="Mã đơn thanh toán" value={order.paymentOrderId} alwaysVisible />
        <CopyReference label="Mã sản phẩm" value={order.productReference} alwaysVisible />
        {order.providerOrderId && <CopyReference label="Mã đơn tại cổng thanh toán" value={order.providerOrderId} alwaysVisible />}
        {order.providerTransactionId && <CopyReference label="Mã giao dịch tại cổng thanh toán" value={order.providerTransactionId} alwaysVisible />}
        {checkout?.providerPaymentLinkId && <CopyReference label="Mã liên kết thanh toán" value={checkout.providerPaymentLinkId} alwaysVisible />}
        {fulfillment?.fulfillmentReference && <CopyReference label="Mã tham chiếu cấp phát" value={fulfillment.fulfillmentReference} alwaysVisible />}
        {walletId && <CopyReference label="Mã giao dịch số dư" value={walletId} alwaysVisible />}
        {fulfillment?.inventoryItemId && <CopyReference label="Mã vật phẩm đã cấp" value={fulfillment.inventoryItemId} alwaysVisible />}
      </div>
      <dl className="mt-4 grid gap-3 text-sm sm:grid-cols-2">
        <Field label="Mục đích">{statusLabel(order.purpose)}</Field>
        <Field label="Ngày cập nhật">{formatDate(order.updatedAtUtc)}</Field>
        {checkout && <Field label="Liên kết thanh toán">
          {statusLabel(checkout.status)} · Lần tạo {checkout.checkoutSequenceId}
          {checkout.readyAtUtc && " · Sẵn sàng lúc " + formatDate(checkout.readyAtUtc)}
        </Field>}
      </dl>
    </details>
  </>;
}

function Field({ label, children }: { label: string; children: React.ReactNode }) {
  return <div className="min-w-0"><dt className="muted text-sm">{label}</dt><dd className="mt-1">{children}</dd></div>;
}
