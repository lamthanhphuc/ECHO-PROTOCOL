import type { ReactNode } from "react";
import { formatAdminDate } from "@/lib/utils/format";

export function WalletHistoryRow({ title, date, amount, status, children }: {
  title: ReactNode; date: string; amount: string; status?: ReactNode; children?: ReactNode;
}) {
  return <li className="grid grid-cols-[minmax(0,1fr)_minmax(0,42%)] sm:grid-cols-[minmax(0,1fr)_auto] gap-x-3 gap-y-1 px-4 py-3 sm:px-5">
    <div className="min-w-0 break-words">
      <div className="font-semibold">{title}</div>
      <time dateTime={date} className="muted mt-1 block text-xs">{formatAdminDate(date)}</time>
      {children}
    </div>
    <div className="flex min-w-0 flex-col items-end break-words gap-1 text-right">
      <p className="font-medium tabular-nums">{amount}</p>
      {status}
    </div>
  </li>;
}
