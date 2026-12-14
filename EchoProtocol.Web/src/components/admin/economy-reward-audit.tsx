import { MatchComparison } from "./match-comparison";
import Link from "next/link";
import { Panel } from "@/components/ui/panel";
import { RecordCell, RecordTable } from "@/components/ui/record-table";
import type { EconomyData } from "@/lib/types/operations";
import { formatAdminDate, formatNumber } from "@/lib/utils/format";
import { matchDifficultyLabel, matchMapLabel, modeLabel } from "@/lib/utils/game-labels";

const xp = new Intl.NumberFormat("vi-VN", { maximumFractionDigits: 1 });
const averageXp = (experience: number, samples: number) => samples > 0 ? xp.format(experience / samples) : "—";

export function EconomyRewardAudit({ data }: { data: NonNullable<EconomyData["rewardAudit"]> }) {
  return <Panel>
    <div className="flex flex-wrap items-baseline justify-between gap-x-4 gap-y-1">
      <h2 className="admin-section-title">Phần thưởng trận đấu</h2>
      <p className="muted text-sm">{formatNumber(data.days)} ngày gần nhất</p>
    </div>
    <dl className="mt-3 grid gap-3 sm:grid-cols-2 xl:grid-cols-4">
      {([
        ["Đủ biên nhận", data.complete],
        ["Chờ xử lý thưởng", data.pending],
        ["Đã xử lý, thiếu biên nhận", data.missing],
      ] as const).map(([label, count]) => <div key={label} className="rounded-md border border-[var(--line)] p-3">
        <dt className="muted text-sm">{label}</dt>
        <dd className="mt-1 text-xl font-semibold tabular-nums">{formatNumber(count)}</dd>
      </div>)}
      <div className="rounded-md border border-[var(--line)] p-3">
        <dt className="muted text-sm">XP trung bình mỗi lượt</dt>
        <dd className="mt-1 text-xl font-semibold tabular-nums">{averageXp(data.experience, data.xpSamples)}</dd>
        <dd className="muted mt-1 text-xs">{formatNumber(data.xpSamples)} lượt có ghi XP</dd>
      </div>
    </dl>
    {data.missingMatches.length > 0 && <details className="mt-3">
      <summary className="cursor-pointer text-sm font-semibold">Trận cần đối soát</summary>
      <div className="mt-2">
        <RecordTable label="Trận thiếu biên nhận thưởng"
          headings={["Bản đồ", "Độ khó", "Kết thúc", "Biên nhận", "Chi tiết"]}>
          {data.missingMatches.map(match => <tr role="row" key={match.matchId}>
            <RecordCell label="Bản đồ">{matchMapLabel(match.mapId ?? "")}</RecordCell>
            <RecordCell label="Độ khó">{matchDifficultyLabel(match.difficulty ?? "")}</RecordCell>
            <RecordCell label="Kết thúc">{formatAdminDate(match.endedAtUtc)}</RecordCell>
            <RecordCell label="Biên nhận">{formatNumber(match.received)} / {formatNumber(match.expected)}</RecordCell>
            <RecordCell label="Chi tiết"><Link className="admin-link" href={"/admin/matches/" + match.matchId}>Xem trận</Link></RecordCell>
          </tr>)}
        </RecordTable>
      </div>
      {data.missing > data.missingMatches.length && <p className="muted mt-2 text-xs">
        Hiển thị {formatNumber(data.missingMatches.length)} trận gần nhất trong {formatNumber(data.missing)} trận thiếu biên nhận.
      </p>}
    </details>}
    <h3 className="mt-4 border-t border-[var(--line)] pt-3 font-semibold">Credits thưởng theo nhóm trận</h3>
    {data.groups.length > 0 ? <div className="mt-2">
      <MatchComparison title="Credits thưởng theo nhóm trận"
          labels={data.groups.map(row => matchMapLabel(row.mapId ?? "") + " · " + matchDifficultyLabel(row.difficulty ?? ""))}
          series={[
            { label: "Credits thưởng", values: data.groups.map(row => row.credits),
              detail: data.groups.map(row => (row.mode ? modeLabel(row.mode) : "Chưa rõ") + " · " + formatNumber(row.receipts) + " lượt có biên nhận") },
            { label: "Lượt có biên nhận", values: data.groups.map(row => row.receipts) },
            { label: "XP TB mỗi lượt", values: data.groups.map(row => row.xpSamples > 0 ? row.experience / row.xpSamples : null),
              formatted: data.groups.map(row => averageXp(row.experience, row.xpSamples)) },
          ]}>
        <RecordTable label="Credits thưởng theo nhóm trận"
          headings={["Bản đồ", "Chế độ", "Độ khó", "Lượt có biên nhận", "Credits thưởng", "XP TB mỗi lượt"]}>
          {data.groups.map(row => <tr role="row" key={JSON.stringify([row.mapId, row.difficulty])}>
            <RecordCell label="Bản đồ">{matchMapLabel(row.mapId ?? "")}</RecordCell>
            <RecordCell label="Chế độ">{row.mode ? modeLabel(row.mode) : "Chưa rõ"}</RecordCell>
            <RecordCell label="Độ khó">{matchDifficultyLabel(row.difficulty ?? "")}</RecordCell>
            <RecordCell label="Lượt có biên nhận">{formatNumber(row.receipts)}</RecordCell>
            <RecordCell label="Credits thưởng">{formatNumber(row.credits)}</RecordCell>
            <RecordCell label="XP TB mỗi lượt">{averageXp(row.experience, row.xpSamples)}</RecordCell>
          </tr>)}
        </RecordTable>
      </MatchComparison>
    </div> : <p className="muted mt-2 text-sm">Chưa có biên nhận thưởng trong kỳ.</p>}
    <p className="muted mt-2 text-xs">Tính theo ngày kết thúc trận. XP trung bình chỉ tính lượt có ghi nhận XP.</p>
  </Panel>;
}
