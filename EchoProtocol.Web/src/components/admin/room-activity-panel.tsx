import { MatchComparison } from "./match-comparison";
import { CountReport } from "./match-bars";
import Link from "next/link";
import { Panel } from "@/components/ui/panel";
import type { AdminRoomActivity } from "@/lib/types/admin";
import { formatNumber, queryString } from "@/lib/utils/format";

export const roomReportPeriods = [7, 30, 90];
const roomReasonLabels: Record<string, string> = {
  ADMIN: "Theo yêu cầu quản trị",
  HOST_LEFT: "Chủ phòng rời phòng",
  ROOM_LEASE_EXPIRED: "Phòng hết hạn",
  OTHER: "Lý do khác",
  UNKNOWN: "Chưa rõ lý do",
};
const regionNames: Record<string, string> = {
  asia: "Singapore", au: "Úc", cae: "Đông Canada", cn: "Trung Quốc đại lục",
  eu: "Châu Âu", hk: "Hồng Kông", in: "Ấn Độ", jp: "Nhật Bản", za: "Nam Phi",
  sa: "Nam Mỹ", kr: "Hàn Quốc", tr: "Thổ Nhĩ Kỳ", uae: "Các Tiểu vương quốc Ả Rập Thống nhất",
  us: "Đông Hoa Kỳ", usw: "Tây Hoa Kỳ", ussc: "Nam Trung Hoa Kỳ",
};
const formatDay = (day: string) => day.split("-").reverse().join("/");

export function RoomActivityPanel({ report, days, scope }: {
  report: AdminRoomActivity | null; days: number; scope: Record<string, string>;
}) {
  const regions = new Map<string, { rooms: number; matches: number }>();
  for (const row of report?.regions ?? []) {
    const label = row.region == null ? "Chưa ghi nhận khu vực" :
      Object.hasOwn(regionNames, row.region) ? regionNames[row.region] : "Khu vực khác";
    const totals = regions.get(label) ?? { rooms: 0, matches: 0 };
    totals.rooms += row.rooms;
    totals.matches += row.matches;
    regions.set(label, totals);
  }
  const closures: [string, number][] = [];
  for (const [reason, label] of Object.entries(roomReasonLabels)) {
    const row = report?.closuresByReason.find(item => item.reason === reason);
    if (row) closures.push([label, row.count]);
  }

  return <Panel className="mb-4">
    <div className="flex flex-wrap items-start justify-between gap-3">
      <div>
        <h2 className="admin-section-title">Tổng hợp phòng và trận đấu</h2>
        {report && <p className="muted mt-1 text-sm">Toàn hệ thống · {formatDay(report.from)} – {formatDay(report.through)}</p>}
      </div>
      <nav aria-label="Khoảng thời gian thống kê phòng" className="flex flex-wrap gap-2">
        {roomReportPeriods.map(period => <Link key={period} className={period === days ? "button" : "button button-secondary"}
          aria-current={period === days ? "page" : undefined}
          href={"/admin/matches" + queryString({ ...scope, roomDays: period === 30 ? undefined : period })}>
          {period} ngày
        </Link>)}
      </nav>
    </div>
    {report ? <>
      <dl className="mt-4 grid gap-3 sm:grid-cols-2">
        <div className="rounded-md border border-[var(--line)] p-3">
          <dt className="muted text-sm">Phòng đã đóng</dt>
          <dd className="mt-1 text-2xl font-semibold tabular-nums">{formatNumber(report.closedRooms)}</dd>
        </div>
        <div className="rounded-md border border-[var(--line)] p-3">
          <dt className="muted text-sm">Đóng khi chưa từng bắt đầu trận</dt>
          <dd className="mt-1 text-2xl font-semibold tabular-nums">{formatNumber(report.closedWithoutMatch)}</dd>
        </div>
      </dl>
      <div className="mt-4 grid gap-4 lg:grid-cols-2">
        <section className="min-w-0">
          <h3 className="font-semibold">Lý do đóng phòng</h3>
          {closures.length > 0 ? <CountReport title="Lý do đóng phòng" category="Lý do" unit="phòng" rows={closures} />
            : <p className="muted mt-2 text-sm">Chưa có phòng đã mở nào đóng trong kỳ.</p>}
        </section>
        <section className="min-w-0">
          <h3 className="font-semibold">Khu vực kết nối thực tế</h3>
          {regions.size > 0 ? <MatchComparison title="Khu vực kết nối thực tế"
            labels={[...regions.keys()]} series={[
              { label: "Phòng đã mở", values: [...regions.values()].map(row => row.rooms) },
              { label: "Trận đã bắt đầu", values: [...regions.values()].map(row => row.matches) },
            ]}>
            <table aria-label="Khu vực kết nối thực tế" className="!min-w-0 text-sm [&_th]:!whitespace-normal">
              <thead><tr>
                <th scope="col">Khu vực</th>
                <th scope="col" className="!text-right">Phòng đã mở</th>
                <th scope="col" className="!text-right">Trận đã bắt đầu</th>
              </tr></thead>
              <tbody>{[...regions].map(([name, row]) => <tr key={name}>
                <th scope="row" className="normal-case tracking-normal">{name}</th>
                <td className="text-right tabular-nums">{formatNumber(row.rooms)}</td>
                <td className="text-right tabular-nums">{formatNumber(row.matches)}</td>
              </tr>)}</tbody>
            </table>
          </MatchComparison> : <p className="muted mt-2 text-sm">Chưa có phòng mở hoặc trận bắt đầu trong kỳ.</p>}
        </section>
      </div>
    </> : <p className="muted mt-3 text-sm" role="status">Chưa tải được thống kê phòng.</p>}
  </Panel>;
}
