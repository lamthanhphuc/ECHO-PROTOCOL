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
  return <div role="group" aria-label={title} className="@container mt-3 min-w-0">
    <div className="mb-3 flex flex-wrap items-center justify-between gap-2">
      <div className="flex @max-[27rem]:w-full rounded-lg border border-[var(--line)] bg-[var(--void)] p-1">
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
  title: string; labels: ReactNode[]; series: Series[]; children: ReactNode;
}) {
  const [selected, setSelected] = useState("");
  const { label, values, ratios, detail, formatted } = series.find(item => item.label === selected) ?? series[0];
  const signed = values.some(value => value != null && value < 0);
  const peak = ratios ? 1 : Math.max(0, ...values.map(value => Math.abs(value ?? 0))) || 1;
  const format = (value: number) => ratios ? percent.format(value) : formatNumber(value);
  return <MatchView title={title} controls={
    <select className="input @min-[27rem]:!w-auto max-w-full" aria-label="Chỉ số so sánh" value={label}
      onChange={event => setSelected(event.target.value)}>
      {series.map(item => <option value={item.label} key={item.label}>{item.label}</option>)}
    </select>
  } chart={
    <figure aria-label={label} className="text-sm tabular-nums">
      <ul tabIndex={labels.length > 8 ? 0 : undefined}
        className="max-h-[30rem] divide-y divide-[var(--line)] overflow-y-auto">
        {labels.map((name, i) => {
          const value = values[i];
          return <li key={i} className="grid grid-cols-[1fr_auto] items-center gap-x-3 gap-y-1.5 py-3 @min-[30rem]:grid-cols-[minmax(9rem,27%)_1fr_7rem]">
            <div className="min-w-0 font-medium [overflow-wrap:anywhere]">{name}
              {detail?.[i] && <span className="muted mt-0.5 block text-xs font-normal">{detail[i]}</span>}
            </div>
            <div aria-hidden="true" className="relative col-span-2 row-start-2 h-3 rounded-sm bg-[var(--line)] empty:invisible @min-[30rem]:col-span-1 @min-[30rem]:row-start-auto">
              {value != null && <>
                {signed && <span className="absolute -inset-y-1 left-1/2 w-px bg-[var(--muted)]" />}
                <div className="absolute h-full rounded-sm" style={{
                  width: Math.min(1, Math.abs(value) / peak) * (signed ? 50 : 100) + "%",
                  left: signed && value >= 0 ? "50%" : undefined,
                  right: value < 0 ? "50%" : undefined,
                  backgroundColor: value < 0 ? "var(--signal)" : ratios || signed ? "var(--finance-secondary)" : "var(--series)",
                }} />
              </>}
            </div>
            <strong className="text-right text-base [overflow-wrap:anywhere]">{value == null ? "—" : formatted?.[i] ?? format(value)}</strong>
          </li>;
        })}
      </ul>
    </figure>
  }>{children}</MatchView>;
}
