import { formatNumber } from "@/lib/utils/format";

export function MatchBar({ value, total, color = "var(--series)" }: {
  value: number; total: number; color?: string;
}) {
  if (total <= 0) return null;
  return <span aria-hidden="true" className="block h-2 overflow-hidden rounded-sm bg-[var(--line)]">
    <span className="block h-full rounded-sm" style={{ width: (100 * value / total) + "%", backgroundColor: color }} />
  </span>;
}

export function CountBars({ rows, peak, unit }: {
  rows: [string, number][]; peak?: number; unit: string;
}) {
  const max = peak ?? Math.max(1, ...rows.map(([, count]) => count));
  return <dl className="mt-3 grid grid-cols-[1fr_auto] items-center gap-x-3 gap-y-2 text-sm tabular-nums sm:grid-cols-[minmax(7rem,auto)_1fr_auto]">
    {rows.map(([label, count]) => <div key={label} className="col-span-full grid grid-cols-subgrid items-center gap-y-1">
      <dt>{label}</dt>
      <dd className="contents">
        <span className="col-span-full row-start-2 sm:col-span-1 sm:row-start-auto">
          <MatchBar value={count} total={max} />
        </span>
        <span className="text-right font-semibold">{formatNumber(count)} {unit}</span>
      </dd>
    </div>)}
  </dl>;
}
