import type { ReactNode } from "react";
import { formatAdminDate } from "@/lib/utils/format";

export function WalletHistoryRow({ title, date, amount, status, children, alignBalance = false }: {
  title: ReactNode; date: string; amount: string; status?: ReactNode; children?: ReactNode; alignBalance?: boolean;
}) {
  return <li className={`grid grid-cols-[minmax(0,1fr)_minmax(0,42%)] gap-x-3 gap-y-1 px-4 py-3 sm:grid-cols-[minmax(0,1fr)_auto] sm:px-5 ${alignBalance ? "md:grid-cols-[minmax(0,1fr)_10rem_10rem] md:items-center md:gap-x-5 md:py-2.5" : ""}`}>
    <div className="min-w-0 break-words">
      <div className="font-semibold">{title}</div>
      <time dateTime={date} className="muted mt-1 block text-xs">{formatAdminDate(date)}</time>
      {children}
    </div>
    <div className={`flex min-w-0 flex-col items-end break-words gap-1 text-right ${alignBalance ? "md:contents" : ""}`}>
      <p className="font-medium tabular-nums">{amount}</p>
      {status}
    </div>
  </li>;
}
