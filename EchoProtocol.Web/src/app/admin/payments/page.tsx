import Link from "next/link";
import { TransactionTable } from "@/components/admin/transaction-filters";
import { TransactionHeader } from "@/components/admin/transaction-navigation";
import { Pagination } from "@/components/ui/pagination";
import { StatusBadge, statusLabel } from "@/components/ui/status-badge";
import { BackendApiError } from "@/lib/errors";
import { backendRequest } from "@/lib/api/backend-client";
import { adminApi } from "@/lib/api/server-api";
import type { SearchParams } from "@/lib/types/common";
import type { PaymentCatalog } from "@/lib/types/payment";
import { formatAdminDate as formatDate, formatMoney, formatNumber, paymentProductLabel, param, queryString } from "@/lib/utils/format";
import { parseTransactions, paymentProductOptions, paymentStatuses, rangeFields, userFields } from "@/lib/utils/transaction-query";
import type { TransactionField } from "@/lib/utils/transaction-query";

const path = "/admin/payments";
const advanced: TransactionField[] = [
  { name: "paymentOrderId", label: "Mã đơn thanh toán", type: "guid" },
  { name: "providerTransactionId", label: "Mã giao dịch tại cổng thanh toán", maxLength: 200 },
  { name: "provider", label: "Đơn vị thanh toán", maxLength: 50 },
  { name: "userId", label: "Mã người dùng", type: "guid" },
];
const moneyFields = rangeFields("minAmount", "maxAmount", "decimal");
const statusFields = [{ name: "status", label: "Trạng thái", options: paymentStatuses.map(value => ({ value, text: statusLabel(value) })) }];

export default async function PaymentsPage({ searchParams }: { searchParams: Promise<SearchParams> }) {
  const raw = await searchParams;
  const [catalog, references] = await Promise.all([
    backendRequest<PaymentCatalog>("/api/payments/catalog").catch(() => null),
    adminApi.paymentReferences().catch((error: unknown) => {
      if (error instanceof BackendApiError && error.status !== 403) return [];
      throw error;
    }),
  ]);
  const selected = param(raw.productReference).trim();
  const productFields = [{ name: "productReference", label: "Gói nạp", maxLength: 128,
    options: paymentProductOptions(catalog?.items ?? [], selected.length <= 128 ? selected : "", references) }];
  const filters = parseTransactions(raw, [...advanced, ...productFields, ...userFields, ...moneyFields, ...statusFields], [["minAmount", "maxAmount"]], true);
  const { values, page, errors } = filters;
  const result = Object.keys(errors).length ? { items: [], page: 1, totalPages: 0 }
    : await adminApi.payments(queryString({ page, pageSize: 20, ...values }));
  const from = path + queryString({ ...values, page: page > 1 ? page : undefined });
  const dateLabel = values.dateBy === "paid" ? "Ngày thanh toán" : "Ngày tạo";

  return <>
    <TransactionHeader active={path} />
    <TransactionTable label="Thanh toán" filters={{ path, ...filters }} advanced={advanced}
      info={<Link className="admin-link text-sm" href="/admin/finance">Tổng quan nạp và chi tiêu</Link>}
      columns={[
        { label: "Gói nạp hoặc vật phẩm", filter: { id: "payment-product", fields: productFields } },
        { label: "Người dùng", mobileHidden: true, filter: { id: "payment-user", fields: userFields } },
        { label: "Số tiền", filter: { id: "payment-money", fields: moneyFields } },
        { label: "Trạng thái", filter: { id: "payment-status", fields: statusFields } },
        { label: dateLabel, mobileHidden: true, filter: { id: "payment-date", dates: true, paidDate: true } },
      ]}
      empty={!result.items.length ? Object.keys(errors).length ? "Kiểm tra điều kiện lọc" : "Không có đơn thanh toán phù hợp" : undefined}>
      {result.items.map(item => {
        const product = paymentProductLabel(item.productReference, item.walletCreditAmount ?? item.creditsCredited);
        const date = formatDate(values.dateBy === "paid" ? item.paidAtUtc : item.createdAtUtc);
        const player = <Link className="admin-link break-words" href={`/admin/users/${item.userId}`}>{item.displayName ?? item.username}</Link>;
        return <tr key={item.paymentOrderId}>
          <td>
            <Link className="admin-link font-medium" href={path + "/" + item.paymentOrderId + queryString({ from })}>{product}</Link>
            <div className="muted mt-1 text-xs lg:hidden">{player} · {date}</div>
          </td>
          <td className="hidden lg:table-cell">{player}</td>
          <td className="tabular-nums">{formatMoney(item.amount, item.currency)}
          </td>
          <td>
            <StatusBadge status={item.status} />
            {item.isWalletTopUp && (item.creditsCredited != null || item.status === "PAID") && <p className="muted mt-1 text-xs">
              {item.creditsCredited != null ? "Đã cộng " + formatNumber(item.creditsCredited) + " Credits" : "Chờ cộng Credits"}
            </p>}
          </td>
          <td className="hidden lg:table-cell">{date}</td>
        </tr>;
      })}
    </TransactionTable>
    <Pagination page={result.page} totalPages={result.totalPages} pathname={path} params={values} />
  </>;
}
