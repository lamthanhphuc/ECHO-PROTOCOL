import { MatchComparison } from "./match-comparison";
import { Panel } from "@/components/ui/panel";
import { RecordCell, RecordTable } from "@/components/ui/record-table";
import type { EconomyData } from "@/lib/types/operations";
import { formatNumber } from "@/lib/utils/format";

type Progression = NonNullable<NonNullable<EconomyData["rewardAudit"]>["progression"]>;

export function EconomyProgressionReport({ data, days }: { data: Progression; days: number }) {
  return <Panel>
    <div className="flex flex-wrap items-baseline justify-between gap-x-4 gap-y-1">
      <h2 className="admin-section-title">Tiến trình người chơi</h2>
      <p className="muted text-sm">{formatNumber(days)} ngày gần nhất</p>
    </div>
    {data.experienceTotals && <p className="muted mt-2 text-sm">Tổng XP tính trong 720 giờ gần nhất. Mốc cấp và vật phẩm tính theo ngày Việt Nam.</p>}
    {data.experienceTotals && <dl aria-label="Tổng XP trong 30 ngày"
      className="mt-3 grid grid-cols-2 divide-x divide-[var(--line)] rounded-md border border-[var(--line)]">
      <div className="min-w-0 p-3">
        <dt className="muted text-sm">Tổng XP từ trận</dt>
        <dd className="mt-1 text-xl font-semibold tabular-nums">{formatNumber(data.experienceTotals.gameplay)} XP</dd>
      </div>
      <div className="min-w-0 p-3">
        <dt className="muted text-sm">Tổng XP do admin cấp</dt>
        <dd className="mt-1 text-xl font-semibold tabular-nums">{formatNumber(data.experienceTotals.admin)} XP</dd>
      </div>
    </dl>}
    <div className="mt-3 grid gap-5 xl:grid-cols-2">
      <section className="min-w-0">
        <h3 className="mb-2 font-semibold">Người chơi đạt mốc cấp</h3>
        {data.milestones.length > 0 ? <>
          <MatchComparison title="Người chơi đạt mốc cấp" labels={data.milestones.map(row => "Cấp " + formatNumber(row.level))}
              series={[
                { label: "Tổng số người", values: data.milestones.map(row => row.players) },
                { label: "Người đạt mốc từ XP trận", values: data.milestones.map(row => row.matchPlayers) },
                { label: "Người đạt mốc từ XP admin cấp", values: data.milestones.map(row => row.adminPlayers) },
              ]}>
            <RecordTable label="Người chơi đạt mốc cấp"
              headings={["Mốc cấp", "Tổng số người", "XP từ trận", "XP do admin cấp"]}>
              {data.milestones.map(row => <tr role="row" key={row.level} className="tabular-nums">
                <RecordCell label="Mốc cấp">Cấp {formatNumber(row.level)}</RecordCell>
                <RecordCell label="Tổng số người">{formatNumber(row.players)}</RecordCell>
                <RecordCell label="XP từ trận">{formatNumber(row.matchPlayers)}</RecordCell>
                <RecordCell label="XP do admin cấp">{formatNumber(row.adminPlayers)}</RecordCell>
              </tr>)}
            </RecordTable>
          </MatchComparison>
          <p className="muted mt-2 text-xs">Tổng số người đếm mỗi người một lần ở từng mốc.</p>
        </> : <p className="muted text-sm">Chưa ghi nhận người chơi lên cấp trong kỳ.</p>}
      </section>
      <section className="min-w-0">
        <h3 className="mb-2 font-semibold">Ngoại trang tiến trình đã nhận</h3>
        {data.cosmetics.length > 0 ? <MatchComparison title="Ngoại trang tiến trình đã nhận"
            labels={data.cosmetics.map(row => row.name)} series={[
              { label: "Đã nhận trong kỳ", values: data.cosmetics.map(row => row.inPeriod) },
              { label: "Tổng đã nhận", values: data.cosmetics.map(row => row.received) },
            ]}>
          <RecordTable label="Ngoại trang tiến trình đã nhận"
            headings={["Ngoại trang", "Đã nhận trong kỳ", "Tổng đã nhận"]}>
            {data.cosmetics.map(row => <tr role="row" key={row.rewardKey} className="tabular-nums">
              <RecordCell label="Ngoại trang">{row.name}</RecordCell>
              <RecordCell label="Đã nhận trong kỳ">{formatNumber(row.inPeriod)}</RecordCell>
              <RecordCell label="Tổng đã nhận">{formatNumber(row.received)}</RecordCell>
            </tr>)}
          </RecordTable>
        </MatchComparison> : <p className="muted text-sm">Chưa ghi nhận lượt cấp ngoại trang tiến trình.</p>}
      </section>
    </div>
  </Panel>;
}
