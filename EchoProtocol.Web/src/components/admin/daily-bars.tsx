"use client";

import { financeCopy } from "./finance-copy";

export function DailyBars({ points, peak, title }: {
  points: { date: string; values: (number | null)[]; label: string }[];
  peak: number; title: string;
}) {
  const last = points.length - 1;
  const ticks = [...new Set([0, ...(last >= 6 ? [.25, .5, .75].map(part => Math.round(last * part)) : []), last])];
  return <>
    <div className="daily-bars" role="group" aria-label={title + ". Dùng phím trái, phải để xem từng ngày."}>
      {points.map(({ date, label, values }, index) =>
        <div key={date} role="img" aria-label={label} tabIndex={index === 0 ? 0 : -1}
          className="daily-column chart-point"
          onKeyDown={event => {
            const column = event.currentTarget;
            const next = event.key === "ArrowRight" ? column.nextElementSibling
              : event.key === "ArrowLeft" ? column.previousElementSibling : null;
            if (next instanceof HTMLElement) {
              event.preventDefault();
              next.focus();
            }
          }}>
          {values.map((value, i) => <span key={i} className="daily-bar"
            style={{ height: value == null ? 0 : (100 * value / peak) + "%",
              background: i ? "var(--finance-secondary)" : "var(--finance-primary)" }} />)}
          <span aria-hidden="true" className="chart-tip" style={index < points.length / 2 ? { left: 0 } : { right: 0 }}>{label}</span>
        </div>)}
    </div>
    <div className="muted mt-1 flex justify-between text-xs" aria-hidden="true">
      {ticks.map(i => <span key={i}>{financeCopy.reportDay(points[i].date)}</span>)}
    </div>
  </>;
}
