import { financeCopy, type FinanceLanguage } from "./finance-copy";

type Row = { day: string; values: number[] };

export function FinanceChart({ title, rows, labels, format, lang, fromUtc, toUtc }: {
  title: string; rows: Row[]; labels: string[]; format: (value: number) => string;
  lang: FinanceLanguage; fromUtc: string; toUtc: string;
}) {
  const copy = financeCopy(lang);
  if (!rows.length) return <p className="muted mt-2 text-sm">{copy.noActivity}</p>;
  const timeline = new Map(rows.map(row => [row.day.slice(0, 10), row.values]));
  const days: Row[] = [];
  const offset = 7 * 60 * 60 * 1000;
  const start = new Date(Date.parse(fromUtc) + offset).toISOString().slice(0, 10);
  const end = new Date(Date.parse(toUtc) + offset).toISOString().slice(0, 10);
  for (let day = Date.parse(start); day <= Date.parse(end); day += 86400000) {
    const key = new Date(day).toISOString().slice(0, 10);
    days.push({ day: key, values: timeline.get(key) ?? labels.map(() => 0) });
  }
  const maxValue = Math.max(1, ...rows.flatMap(row => row.values));
  const tones = ["bg-[var(--finance-primary,#ef9a90)]", "bg-[var(--finance-secondary,#9aa8bf)]"];
  return <>
    <figure className="mt-3" aria-label={title}>
      <figcaption className="mb-2 flex flex-wrap gap-x-4 gap-y-1 text-sm">
        {labels.map((label, i) => <span key={label} className="muted flex items-center gap-2">
          <span className={`h-2 w-2 rounded-sm ${tones[i]}`} aria-hidden="true" />{label}
        </span>)}
      </figcaption>
      <div className="flex h-24 items-end gap-px border-b border-[var(--line)]" aria-hidden="true">
        {days.map(row => <div key={row.day} className="flex h-full min-w-0 flex-1 items-end gap-px"
          title={copy.reportDay(row.day) + " · " + row.values.map((value, i) => labels[i] + " " + format(value)).join(" · ")}>
          {row.values.map((value, i) => <div key={labels[i]} className={`min-w-0 flex-1 rounded-t-sm ${tones[i]}`}
            style={{ height: `${value / maxValue * 100}%` }} />)}
        </div>)}
      </div>
      <div className="muted mt-1 flex justify-between text-xs" aria-hidden="true">
        <span>{copy.reportDay(start)}</span><span>{copy.reportDay(end)}</span>
      </div>
    </figure>
    <details className="mt-3 text-sm">
      <summary className="admin-link cursor-pointer">{copy.chartValues}</summary>
      <table className="finance-table mt-2 w-full">
        <thead><tr><th scope="col" className="text-left">{copy.date}</th>
          {labels.map(label => <th key={label} scope="col" className="text-right">{label}</th>)}
        </tr></thead>
        <tbody>{days.map(row => <tr key={row.day} className="border-t border-[var(--line)]">
          <th scope="row" className="py-1 text-left font-normal">{copy.reportDay(row.day)}</th>
          {row.values.map((value, i) => <td key={labels[i]} className="text-right tabular-nums">{format(value)}</td>)}
        </tr>)}</tbody>
      </table>
    </details>
  </>;
}
