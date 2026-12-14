"use client";

import { DailyBars } from "./daily-bars";
import { TableRegion } from "@/components/ui/table-region";
import { useState } from "react";
import { formatNumber } from "@/lib/utils/format";
import { formatCalendarDate } from "@/lib/utils/vietnam-time";

type DayCount = { day: string; started: number };
type Period = "day" | "week" | "month";

function groupDays(from: string, through: string, daily: DayCount[], period: Period) {
  const counts = new Map(daily.map(row => [row.day, row.started]));
  const groups = new Map<string, { from: string; through: string; started: number }>();
  const date = new Date(from + "T00:00:00Z");
  const end = new Date(through + "T00:00:00Z");

  for (; date <= end; date.setUTCDate(date.getUTCDate() + 1)) {
    const day = date.toISOString().slice(0, 10);
    let key = day;
    if (period === "month") key = day.slice(0, 7);
    if (period === "week") {
      const monday = new Date(date);
      monday.setUTCDate(date.getUTCDate() - (date.getUTCDay() + 6) % 7);
      key = monday.toISOString().slice(0, 10);
    }
    const group = groups.get(key) ?? { from: day, through: day, started: 0 };
    group.through = day;
    group.started += counts.get(day) ?? 0;
    groups.set(key, group);
  }
  return [...groups.values()].reverse();
}

export function MatchStartTimeline({ from, through, daily }: { from: string; through: string; daily: DayCount[] }) {
  const [period, setPeriod] = useState<Period>("day");
  const rows = groupDays(from, through, daily, period);

  const peak = Math.max(0, ...daily.map(row => row.started));
  const days = period === "day" ? rows : groupDays(from, through, daily, "day");

  return <section className="mt-4 border-t border-[var(--line)] pt-4">
    {peak > 0 && days.length > 0 && <figure className="mb-3">
      <figcaption className="mb-2 font-semibold">Trận bắt đầu theo ngày</figcaption>
      <div className="flex gap-3">
        <div aria-hidden="true" className="muted flex flex-col justify-between pb-5 text-xs">
          <span>{formatNumber(peak)}</span><span>0</span>
        </div>
        <div className="player-series min-w-0 flex-1">
          <DailyBars title="Trận bắt đầu theo ngày" peak={peak} points={[...days].reverse().map(row => ({
            date: row.from, values: [row.started], label: formatCalendarDate(row.from) + " · " + formatNumber(row.started) + " trận",
          }))} />
        </div>
      </div>
    </figure>}
    <details>
      <summary className="cursor-pointer font-semibold">Trận bắt đầu theo thời gian</summary>
      <div className="mt-2 flex flex-wrap items-end justify-between gap-2">
        <p className="muted text-sm">Theo giờ Việt Nam. Tuần bắt đầu thứ Hai. Các mốc chỉ tính phần nằm trong khoảng đã chọn.</p>
        <label className="grid gap-1 text-sm">Nhóm theo
          <select className="input" value={period} onChange={event => setPeriod(event.target.value as Period)}>
            <option value="day">Ngày</option><option value="week">Tuần</option><option value="month">Tháng</option>
          </select>
        </label>
      </div>
      <TableRegion label="Danh sách trận bắt đầu theo thời gian" className="mt-2" compactHeight>
        <table aria-label="Trận bắt đầu theo thời gian" className="portal-fit-table text-sm">
          <thead><tr><th scope="col">Thời gian</th><th scope="col" className="!text-right">Trận bắt đầu</th></tr></thead>
          <tbody>{rows.map(row => <tr className="tabular-nums" key={row.from}>
            <th scope="row" className="normal-case tracking-normal">
              {formatCalendarDate(row.from)}{row.through !== row.from && " – " + formatCalendarDate(row.through)}
            </th>
            <td className="text-right">{formatNumber(row.started)}</td>
          </tr>)}</tbody>
        </table>
      </TableRegion>
    </details>
  </section>;
}
