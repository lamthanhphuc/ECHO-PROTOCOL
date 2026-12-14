"use client";

import { useOptimistic, useTransition } from "react";
import { useRouter } from "next/navigation";
import { financeCopy, financePeriods } from "./finance-copy";
import { queryString } from "@/lib/utils/format";

export function FinancePeriod({ path, days, userId, filters }: {
  path: "/admin" | "/admin/finance"; days: number; userId?: string; filters?: Record<string, string>;
}) {
  const router = useRouter();
  const [pending, startTransition] = useTransition();
  const [selection, setSelection] = useOptimistic(days);
  const copy = financeCopy;
  const href = (period: number) =>
    path + queryString({ days: period, userId, ...filters });
  return <div className="flex flex-wrap items-center gap-3">
    <select className="input finance-period-select" aria-label={copy.period} aria-busy={pending} value={selection}
      onChange={(event) => {
        const next = Number(event.target.value);
        startTransition(() => {
          setSelection(next);
          router.push(href(next), { scroll: false });
        });
      }}>
      {financePeriods.map(value => <option key={value} value={value}>{value === 1 ? copy.today : copy.days(value)}</option>)}
    </select>
  </div>;
}
