import Link from "next/link";
import { walletTypes } from "@/lib/types/commerce";
import type { SearchParams } from "@/lib/types/common";
import { WalletHistoryRow } from "@/components/player/wallet-history-row";
import { WalletNavigation } from "@/components/player/wallet-navigation";
import { PageHeader, Panel } from "@/components/ui/panel";
import { Pagination } from "@/components/ui/pagination";
import { VietnamDateInput } from "@/components/ui/vietnam-date-input";
import { playerApi } from "@/lib/api/server-api";
import { normalizeCalendarDate, validCalendarDate, vietnamMinuteUtc } from "@/lib/utils/vietnam-time";
import { formatNumber, param, queryString } from "@/lib/utils/format";

const path = "/wallet/ledger";

export default async function WalletLedgerPage({ searchParams }: { searchParams: Promise<SearchParams> }) {
  const params = await searchParams;
  const page = Math.min(100000, Math.max(1, parseInt(param(params.page), 10) || 1));
  const requestedType = param(params.type);
  const type = Object.hasOwn(walletTypes, requestedType) ? requestedType : "";
  const from = normalizeCalendarDate(param(params.from));
  const through = normalizeCalendarDate(param(params.through));
  const fromError = Boolean(from && !validCalendarDate(from));
  const throughError = Boolean(through && !validCalendarDate(through));
  const validRange = !fromError && !throughError && (!from || !through || from <= through);
  const toUtc = validRange && through ? new Date(Date.parse(vietnamMinuteUtc(through + "T00:00")!) + 86400000).toISOString() : "";
  const ledger = validRange ? await playerApi.walletLedger(queryString({ page, type, fromUtc: from ? vietnamMinuteUtc(from + "T00:00") ?? "" : "", toUtc })) : { items: [], page: 1, totalPages: 0 };
  const filters = { type, from, through };
  const backToLedger = path + queryString({ ...filters, page: page > 1 ? page : undefined });

  return <>
    <PageHeader title="Biến động số dư" />
    <WalletNavigation path={path} />
    <div className="max-w-4xl">
      <Panel className="mb-4">
        <details open={Boolean(type || from || through)}>
          <summary className="font-semibold">Lọc biến động số dư</summary>
          <form key={queryString(filters)} action={path} className="mt-2 grid items-end gap-3 sm:grid-cols-3">
            <label className="admin-field">Loại giao dịch<select name="type" className="input" defaultValue={type}>
              <option value="">Tất cả</option>
              {Object.entries(walletTypes).map(([key, label]) => <option key={key} value={key}>{label}</option>)}
            </select></label>
            <VietnamDateInput name="from" label="Từ ngày" value={from} error={fromError ? "Chọn ngày bắt đầu hợp lệ." : undefined} />
            <VietnamDateInput name="through" label="Đến hết ngày" value={through}
              error={throughError ? "Chọn ngày kết thúc hợp lệ." : !fromError && !validRange ? "Ngày kết thúc phải bằng hoặc sau ngày bắt đầu." : undefined} />
            <div className="flex flex-wrap items-center gap-3 sm:col-span-3">
              <button className="button" type="submit">Lọc</button>
              {(type || from || through) && <Link className="admin-link text-sm" href={path}>Xóa bộ lọc</Link>}
            </div>
          </form>
        </details>
      </Panel>
      {ledger.items.length > 0 ? <ul className="panel divide-y divide-[var(--line)] rounded-lg" aria-label="Giao dịch số dư">
        {ledger.items.map(entry => <WalletHistoryRow key={entry.id} date={entry.createdAtUtc}
          title={<Link className="admin-link" href={path + "/" + encodeURIComponent(entry.id) + queryString({ from: backToLedger !== path ? backToLedger : undefined })}>
            {entry.itemName ?? walletTypes[entry.type] ?? "Giao dịch khác"}
          </Link>}
          amount={`${entry.amount > 0 ? "+" : ""}${formatNumber(entry.amount)} Credits`}
          status={<p className="muted text-xs">Số dư {formatNumber(entry.balanceAfter)} Credits</p>} />)}
      </ul> : <Panel><p className="muted text-sm">Chưa có giao dịch trong trang này.</p></Panel>}
      <Pagination page={ledger.page} totalPages={ledger.totalPages} pathname={path}
        params={Object.fromEntries(Object.entries(filters).filter(([, value]) => value))} />
    </div>
  </>;
}
