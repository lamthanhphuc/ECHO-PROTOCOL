import Link from "next/link";
import { ShopItemImage } from "@/components/ui/shop-item-image";
import { TransactionTable } from "@/components/admin/transaction-filters";
import { TransactionHeader } from "@/components/admin/transaction-navigation";
import { Pagination } from "@/components/ui/pagination";
import { statusLabel } from "@/components/ui/status-badge";
import { adminApi } from "@/lib/api/server-api";
import type { SearchParams } from "@/lib/types/common";
import { formatAdminDate as formatDate, formatNumber, queryString } from "@/lib/utils/format";
import { parseTransactions, purchaseCategories, rangeFields, userFields, type TransactionField } from "@/lib/utils/transaction-query";

const path = "/admin/purchases";
const advanced: TransactionField[] = [
  { name: "userId", label: "Mã người dùng", type: "guid" },
  { name: "shopItemId", label: "Mã vật phẩm", type: "guid" },
];
const itemFields = [
  { name: "itemName", label: "Tên vật phẩm", maxLength: 128 },
  { name: "category", label: "Danh mục", options: purchaseCategories.map(value => ({ value, text: statusLabel(value) })) },
];
const priceFields = rangeFields("minPrice", "maxPrice");

export default async function PurchasesPage({ searchParams }: { searchParams: Promise<SearchParams> }) {
  const filters = parseTransactions(await searchParams, [...advanced, ...userFields, ...itemFields, ...priceFields], [["minPrice", "maxPrice"]]);
  const { values, page, errors } = filters;
  const result = Object.keys(errors).length ? { items: [], page: 1, totalPages: 0 }
    : await adminApi.purchases(queryString({ page, pageSize: 20, ...values }));
  const from = path + queryString({ ...values, page: page > 1 ? page : undefined });

  return <>
    <TransactionHeader active={path} />
    <TransactionTable label="Mua vật phẩm" filters={{ path, ...filters }} advanced={advanced}
      columns={[
        { label: "Vật phẩm", filter: { id: "purchase-item", fields: itemFields } },
        { label: "Người dùng", mobileHidden: true, filter: { id: "purchase-user", fields: userFields } },
        { label: "Credits đã trả", filter: { id: "purchase-price", fields: priceFields } },
        { label: "Ngày mua", mobileHidden: true, filter: { id: "purchase-date", dates: true } },
      ]}
      empty={!result.items.length ? Object.keys(errors).length ? "Kiểm tra điều kiện lọc" : "Không có lượt mua phù hợp" : undefined}>
      {result.items.map(item => {
        const player = <Link className="admin-link break-words" href={`/admin/users/${item.userId}`}>{item.displayName ?? item.username}</Link>;
        const receipt = item.walletTransactionId
          ? "/admin/wallet-transactions/" + item.walletTransactionId + queryString({ from })
          : "/admin/wallet-transactions" + queryString({ reference: item.purchaseId });
        return <tr key={item.purchaseId}>
          <td><div className="flex items-start gap-3"><ShopItemImage itemId={item.shopItemId} name={item.shopItemName} /><div className="min-w-0">
            <Link className="admin-link break-words font-medium" href={receipt}>{item.shopItemName}</Link>
            <p className="muted mt-1 text-xs">{statusLabel(item.category)}</p>
            <div className="muted mt-1 text-xs lg:hidden">{player} · {formatDate(item.createdAtUtc)}</div>
          </div></div></td>
          <td className="hidden lg:table-cell">{player}</td>
          <td className="tabular-nums">{formatNumber(item.priceAtPurchase)} Credits</td>
          <td className="hidden lg:table-cell">{formatDate(item.createdAtUtc)}</td>
        </tr>;
      })}
    </TransactionTable>
    <Pagination page={result.page} totalPages={result.totalPages} pathname={path} params={values} />
  </>;
}
