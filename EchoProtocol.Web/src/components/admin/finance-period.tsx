"use client";

import Link from "next/link";
import { useOptimistic, useTransition } from "react";
import { useRouter } from "next/navigation";
import { financeCopy, financePeriods, type FinanceLanguage } from "./finance-copy";
import { queryString } from "@/lib/utils/format";

export function FinancePeriod({ path, days, lang, userId }: {
  path: "/admin" | "/admin/finance"; days: number; lang: FinanceLanguage; userId?: string;
}) {
  const router = useRouter();
  const [pending, startTransition] = useTransition();
  const [selection, setSelection] = useOptimistic(days);
  const copy = financeCopy(lang);
  const href = (period: number, language: FinanceLanguage) =>
    path + queryString({ days: period, userId, lang: language === "en" ? language : undefined });
  return <div className="flex flex-wrap items-center gap-3">
    <select className="input finance-period-select" aria-label={copy.period} aria-busy={pending} value={selection}
      onChange={(event) => {
        const next = Number(event.target.value);
        startTransition(() => {
          setSelection(next);
          router.push(href(next, lang), { scroll: false });
        });
      }}>
      {financePeriods.map(value => <option key={value} value={value}>{value === 1 ? copy.today : copy.days(value)}</option>)}
    </select>
    <Link className="admin-link p-2 text-sm" href={href(days, lang === "vi" ? "en" : "vi")} scroll={false}
      lang={lang === "vi" ? "en" : "vi"} aria-label={lang === "vi" ? "English" : "Tiếng Việt"}>
      {lang === "vi" ? "EN" : "VI"}
    </Link>
  </div>;
}
