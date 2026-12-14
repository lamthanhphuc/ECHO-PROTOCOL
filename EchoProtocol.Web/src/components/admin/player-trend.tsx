import type { AdminGameActivity } from "@/lib/types/admin";
import { formatNumber } from "@/lib/utils/format";
import { formatCalendarDate } from "@/lib/utils/vietnam-time";
import { DailyBars } from "./daily-bars";

export function PlayerTrend({ report }: { report: AdminGameActivity }) {
  const { daily, coverageFrom } = report;
  if (!coverageFrom || !daily.length || daily.every(day => day.players == null))
    return <p className="muted mt-3 text-sm">Chưa có dữ liệu mở game trong kỳ.</p>;

  const peak = Math.max(1, ...daily.map(day => day.players ?? 0));
  const gaps = daily.some(day => day.players == null);
  const registrations = daily.some(day => day.registrations != null);
  const title = "Người mở game theo ngày";
  return <>
    <figure className="mt-3 text-[.8125rem]">
      <figcaption className="muted mb-3 flex flex-wrap justify-between gap-x-3">
        <span>Người / ngày</span>
        <span>Ghi nhận từ {formatCalendarDate(coverageFrom)}{gaps && " · Có ngày thiếu dữ liệu"}</span>
      </figcaption>
      <div className="flex gap-3">
        <div aria-hidden="true" className="muted flex flex-col justify-between pb-5 leading-none">
          <span>{formatNumber(peak)}</span><span>0</span>
        </div>
        <div className="player-series min-w-0 flex-1">
          <DailyBars title={title} peak={peak} points={daily.map(({ date, players }) => ({
            date, values: [players],
            label: formatCalendarDate(date) + " · " + (players == null ? "Thiếu dữ liệu" : formatNumber(players) + " người"),
          }))} />
        </div>
      </div>
    </figure>
    <details className="mt-3 text-sm">
      <summary className="admin-link cursor-pointer">Xem số liệu từng ngày</summary>
      <table className="finance-table mt-2 w-full">
        <caption className="sr-only">{title}</caption>
        <thead><tr><th scope="col">Ngày</th><th scope="col" className="text-right">Mở game</th>
          {registrations && <th scope="col" className="text-right">Đăng ký</th>}</tr></thead>
        <tbody>{[...daily].reverse().map(day => <tr key={day.date}>
          <th scope="row" className="font-normal">{formatCalendarDate(day.date)}</th>
          <td className="text-right">{formatNumber(day.players)}</td>
          {registrations && <td className="text-right">{formatNumber(day.registrations)}</td>}
        </tr>)}</tbody>
      </table>
    </details>
  </>;
}
