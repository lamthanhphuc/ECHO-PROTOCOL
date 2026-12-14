import Link from "next/link";
import { TransactionTable } from "@/components/admin/transaction-filters";
import { TransactionHeader } from "@/components/admin/transaction-navigation";
import { Pagination } from "@/components/ui/pagination";
import { adminApi } from "@/lib/api/server-api";
import { statusLabel } from "@/components/ui/status-badge";
import type { AdminWalletTransaction } from "@/lib/types/admin";
import type { SearchParams } from "@/lib/types/common";
import { formatAdminDate as formatDate, formatNumber, paymentProductLabel, queryString } from "@/lib/utils/format";
import { parseTransactions, rangeFields, userFields, walletTypes, type TransactionField } from "@/lib/utils/transaction-query";

const path = "/admin/wallet-transactions";
const advanced: TransactionField[] = [
  { name: "userId", label: "Mã người dùng", type: "guid" },
  { name: "reference", label: "Mã tham chiếu", type: "guid" },
];
const typeFields = [{ name: "type", label: "Loại giao dịch", options: walletTypes.map(value => ({ value, text: statusLabel(value) })) }];
const amountFields = rangeFields("minAmount", "maxAmount", "signed");
const balanceFields = rangeFields("minBalance", "maxBalance");
const changeFields: TransactionField[] = [{
  name: "direction", label: "Cộng hoặc trừ", options: [
    { value: "credit", text: "Cộng Credits" },
    { value: "debit", text: "Trừ Credits" },
    { value: "unchanged", text: "Không thay đổi (0 Credits)" },
  ],
}, ...amountFields];

function transactionLabel(item: AdminWalletTransaction) {
  if (item.type === "PURCHASE") return item.description?.startsWith("Mua ") ? item.description : "Mua vật phẩm";
  if (item.type === "PAYMENT_FULFILLMENT" && item.description) return "Nạp Credits · " + paymentProductLabel(item.description, item.amount);
  return statusLabel(item.type);
}

export default async function WalletTransactionsPage({ searchParams }: { searchParams: Promise<SearchParams> }) {
  const filters = parseTransactions(await searchParams, [...advanced, ...userFields, ...typeFields, ...changeFields, ...balanceFields],
    [["minAmount", "maxAmount"], ["minBalance", "maxBalance"]]);
  const { values, page, errors } = filters;
  const result = Object.keys(errors).length ? { items: [], page: 1, totalPages: 0 }
    : await adminApi.walletTransactions(queryString({ page, pageSize: 20, ...values }));
  const from = path + queryString({ ...values, page: page > 1 ? page : undefined });

  return <>
    <TransactionHeader active={path} />
    <TransactionTable label="Cộng và trừ Credits" filters={{ path, ...filters }} advanced={advanced}
      columns={[
        { label: "Giao dịch", filter: { id: "wallet-type", fields: typeFields } },
        { label: "Người dùng", mobileHidden: true, filter: { id: "wallet-user", fields: userFields } },
        { label: "Thay đổi Credits", filter: { id: "wallet-change", fields: changeFields } },
        { label: "Số dư sau giao dịch", filter: { id: "wallet-balance", fields: balanceFields } },
        { label: "Ngày tạo", mobileHidden: true, filter: { id: "wallet-date", dates: true } },
      ]}
      empty={!result.items.length ? Object.keys(errors).length ? "Kiểm tra điều kiện lọc" : "Không có giao dịch Credits phù hợp" : undefined}>
      {result.items.map(item => {
        const player = <Link className="admin-link break-words" href={`/admin/users/${item.userId}`}>{item.displayName ?? item.username}</Link>;
        return <tr key={item.transactionId}>
          <td>
            <Link className="admin-link break-words font-medium" href={path + "/" + item.transactionId + queryString({ from })}>{transactionLabel(item)}</Link>
            <div className="muted mt-1 text-xs lg:hidden">{player} · {formatDate(item.createdAtUtc)}</div>
          </td>
          <td className="hidden lg:table-cell">{player}</td>
          <td className={`tabular-nums ${item.amount > 0 ? "text-emerald-300" : item.amount < 0 ? "text-rose-300" : ""}`}>
            {item.amount > 0 ? "+" : item.amount < 0 ? "−" : ""}{formatNumber(Math.abs(item.amount))} Credits
          </td>
          <td className="tabular-nums">{formatNumber(item.balanceAfter)} Credits</td>
          <td className="hidden lg:table-cell">{formatDate(item.createdAtUtc)}</td>
        </tr>;
      })}
    </TransactionTable>
    <Pagination page={result.page} totalPages={result.totalPages} pathname={path} params={values} />
  </>;
}
