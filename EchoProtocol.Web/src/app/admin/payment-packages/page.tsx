import { PaymentPackageEditor } from "@/components/admin/payment-package-editor";
import { Pagination } from "@/components/ui/pagination";
import { Panel } from "@/components/ui/panel";
import { adminApi } from "@/lib/api/server-api";
import type { SearchParams } from "@/lib/types/common";
import type { PaymentPackage } from "@/lib/types/payment";
import { formatAdminDate, formatMoney, formatNumber, param } from "@/lib/utils/format";

export const metadata = { title: "Quản lý gói nạp" };

function summary(item: PaymentPackage) {
  return [item.displayName, formatMoney(item.amount, "VND"), formatNumber(item.walletCredit) + " Credits",
    item.isActive ? "Đang bán" : "Ngừng bán"].join(" · ");
}

export default async function PaymentPackagesPage({ searchParams }: { searchParams: Promise<SearchParams> }) {
  const page = Number(param((await searchParams).page));
  const result = await adminApi.paymentPackages(Number.isInteger(page) && page > 0 && page <= 107374182 ? page : 1);
  return <>
    <PaymentPackageEditor items={result.items} />
    <Panel className="mt-5">
      <h2 className="admin-section-title">Lịch sử thay đổi</h2>
      {!result.history.length && <p className="muted mt-3 text-sm">Chưa có thay đổi trên trang này.</p>}
      <ol className="divide-y divide-[var(--line)] text-sm">
        {result.history.map(({ admin, adminUserId, changedAtUtc, before, after }) =>
          <li key={after.productReference + "-" + after.revision} className="grid gap-2 py-4 last:pb-0 md:grid-cols-[13rem_1fr]">
            <div className="min-w-0 break-words">
              <p className="font-semibold">{admin ?? adminUserId}</p>
              <time dateTime={changedAtUtc} className="muted text-xs">{formatAdminDate(changedAtUtc)}</time>
            </div>
            <div className="min-w-0 break-words">
              {before && <p className="muted mb-1">Trước · {summary(before)}</p>}
              <p>{before ? "Sau" : "Thêm gói"} · {summary(after)}</p>
            </div>
          </li>)}
      </ol>
      <Pagination page={result.page} totalPages={result.totalPages} pathname="/admin/payment-packages" />
    </Panel>
  </>;
}
