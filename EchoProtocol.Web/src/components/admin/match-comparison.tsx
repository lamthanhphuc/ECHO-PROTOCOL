"use client";

import { useState, type ReactNode } from "react";
import { formatNumber } from "@/lib/utils/format";

const percent = new Intl.NumberFormat("vi-VN", { style: "percent", maximumFractionDigits: 1 });

type Series = {
  label: string;
  values: (number | null)[];
  ratios?: boolean;
  detail?: string[];
  formatted?: string[];
};

export function MatchView({ title, controls, chart, children }: {
  title: string; controls?: ReactNode; chart: ReactNode; children: ReactNode;
}) {
  const [table, setTable] = useState(false);
  return <div role="group" aria-label={title} className="mt-3">
    <div className="mb-3 flex flex-wrap items-center justify-between gap-2">
      <div className="flex max-sm:w-full rounded-lg border border-[var(--line)] bg-[var(--void)] p-1">
        {["Biểu đồ", "Bảng số liệu"].map((view, i) =>
          <button key={view} type="button" aria-pressed={table === (i === 1)} onClick={() => setTable(i === 1)}
            className="flex-1 whitespace-nowrap cursor-pointer rounded-md px-3 py-1.5 text-sm font-medium text-[var(--muted)] hover:text-[var(--text)] aria-pressed:bg-[var(--panel-2)] aria-pressed:text-[var(--text)]">
            {view}
          </button>)}
      </div>
      {!table && controls}
    </div>
    {table ? children : chart}
  </div>;
}

export function MatchComparison({ title, labels, series, children }: {
  title: string; labels: string[]; series: Series[]; children: ReactNode;
}) {
  const [metric, setMetric] = useState(0);
  const { label, values, ratios, detail, formatted } = series[metric] ?? series[0];
  const peak = ratios ? 1 : Math.max(1, ...values.map(value => value ?? 0));
  const format = (value: number) => ratios ? percent.format(value) : formatNumber(value);
  return <MatchView title={title} controls={
    <select className="input sm:!w-auto max-w-full" aria-label="Chỉ số so sánh" value={metric}
      onChange={event => setMetric(Number(event.target.value))}>
      {series.map((item, i) => <option value={i} key={item.label}>{item.label}</option>)}
    </select>
  } chart={
    <figure aria-label={label} className="text-sm tabular-nums">
      <ul className="divide-y divide-[var(--line)]">
        {labels.map((name, i) => {
          const value = values[i];
          return <li key={i} className="grid grid-cols-[1fr_auto] items-center gap-x-4 gap-y-1.5 py-3 md:grid-cols-[minmax(9rem,25%)_1fr_6rem]">
            <div className="min-w-0 font-medium [overflow-wrap:anywhere]">{name}
              {detail?.[i] && <span className="muted mt-0.5 block text-xs font-normal">{detail[i]}</span>}
            </div>
            <div aria-hidden="true" className="col-span-2 row-start-2 h-3 rounded-sm bg-[var(--line)] empty:invisible md:col-span-1 md:row-start-auto">
              {value != null && <div className="h-full rounded-sm" style={{
                width: Math.min(100, value / peak * 100) + "%",
                backgroundColor: ratios ? "var(--finance-secondary)" : "var(--series)",
              }} />}
            </div>
            <strong className="text-right text-base">{value == null ? "—" : formatted?.[i] ?? format(value)}</strong>
          </li>;
        })}
      </ul>
    </figure>
  }>{children}</MatchView>;
}
