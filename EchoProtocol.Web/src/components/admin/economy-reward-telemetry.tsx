"use client";

import { MatchComparison } from "./match-comparison";
import { useState } from "react";
import { RecordCell, RecordTable } from "@/components/ui/record-table";
import type { EconomyData } from "@/lib/types/operations";
import { difficultyLabel, mapLabel } from "@/lib/utils/game-labels";
import { rewardPolicyLabel } from "./economy-labels";

type Telemetry = NonNullable<EconomyData["rewardTelemetry"]>;
const legacyMapIds: Record<string, string> = {
  "M2-MAP-1": "SciFi", "EXPEDITION-SCENE-A": "Scene_A", "PURGE-SCENE-B": "Scene_B",
};
function mapName(value?: string | null) {
  if (!value) return "—";
  const label = mapLabel(legacyMapIds[value] ?? value);
  return label === value ? "Bản đồ chưa xác định" : label;
}
const pageSize = 10;
const number = new Intl.NumberFormat("vi-VN", { maximumFractionDigits: 1 });
const amount = (value: number | null) => value == null ? "—" : number.format(value);

export function EconomyRewardTelemetry({ data, activePolicy }: { data: Telemetry; activePolicy: string }) {
  const [filters, setFilters] = useState({ mapId: "", difficulty: "", playerCount: "", policy: "" });
  const [page, setPage] = useState(1);
  const groups = data.cohorts;
  const selected = groups.filter(row => (!filters.mapId || (row.mapId ?? "") === filters.mapId)
    && (!filters.difficulty || row.difficulty === filters.difficulty)
    && (!filters.playerCount || String(row.playerCount) === filters.playerCount)
    && (!filters.policy || (row.rewardPolicyVersion ?? "unknown") === filters.policy))
    .sort((a, b) => Number(b.rewardPolicyVersion === activePolicy) - Number(a.rewardPolicyVersion === activePolicy));
  const totalPages = Math.max(1, Math.ceil(selected.length / pageSize));
  const current = Math.min(page, totalPages);
  const visible = selected.slice((current - 1) * pageSize, current * pageSize);
  function filter(key: keyof typeof filters, label: string, values: string[], display: (value: string) => string) {
    return <label className="admin-field">{label}<select className="input" value={filters[key]} onChange={event => {
      setFilters({ ...filters, [key]: event.target.value }); setPage(1);
    }}>
      <option value="">Tất cả</option>
      {[...new Set(values.filter(Boolean))].map(value => <option value={value} key={value}>{display(value)}</option>)}
    </select></label>;
  }
  return <div className="mt-3 min-w-0">
    <p className="muted mb-3 text-sm">{data.days} ngày · Gợi ý thời lượng khi đủ 50 trận thắng hợp lệ trong nhóm.
      {data.truncated && " Mẫu giới hạn ở " + number.format(data.limit) + " trận gần nhất."}</p>
    {groups.length > 0 && <div className="mb-3 grid gap-3 sm:grid-cols-2 xl:grid-cols-4">
      {filter("mapId", "Bản đồ", groups.map(row => row.mapId ?? ""), mapName)}
      {filter("difficulty", "Độ khó", groups.map(row => row.difficulty ?? ""), difficultyLabel)}
      {filter("playerCount", "Số người", groups.map(row => String(row.playerCount)), value => value)}
      {filter("policy", "Cách tính thưởng", groups.map(row => row.rewardPolicyVersion ?? "unknown"), value => rewardPolicyLabel(value === "unknown" ? null : value))}
    </div>}
    {selected.length ? <MatchComparison title="Dữ liệu phần thưởng theo nhóm trận"
      labels={visible.map(row => <span key={JSON.stringify([row.mapId, row.difficulty, row.playerCount, row.rewardPolicyVersion])}>
        {mapName(row.mapId)} · {difficultyLabel(row.difficulty)} · {row.playerCount} người
        <small className="muted block">{rewardPolicyLabel(row.rewardPolicyVersion)}</small>
      </span>)}
      series={[
        { label: "Số trận", values: visible.map(row => row.matches) },
        { label: "Thắng hợp lệ", values: visible.map(row => row.eligibleWins) },
        { label: "Thời gian thắng trung vị (phút)", values: visible.map(row => row.medianWinMinutes) },
        { label: "Credits/người-giờ", values: visible.map(row => row.creditsPerPlayerHour) },
        { label: "XP/người-giờ", values: visible.map(row => row.xpPerPlayerHour) },
        { label: "Thời lượng gợi ý (phút)", values: visible.map(row => row.suggestedReferenceMinutes) },
      ].map(item => ({ ...item, formatted: item.values.map(amount) }))}>
      <RecordTable label="Dữ liệu phần thưởng theo nhóm trận"
        headings={["Bản đồ", "Độ khó", "Đội", "Số trận", "Thắng hợp lệ", "Thời gian thắng trung vị (phút)", "Credits/người-giờ", "XP/người-giờ", "Thời lượng gợi ý (phút)"]}>
        {visible.map(row => <tr role="row" key={JSON.stringify([row.mapId, row.difficulty, row.playerCount, row.rewardPolicyVersion])}>
          <RecordCell label="Bản đồ">{mapName(row.mapId)}<small className="muted block">{rewardPolicyLabel(row.rewardPolicyVersion)}</small></RecordCell>
          <RecordCell label="Độ khó">{difficultyLabel(row.difficulty)}</RecordCell><RecordCell label="Đội">{row.playerCount}</RecordCell>
          <RecordCell label="Số trận">{amount(row.matches)}</RecordCell><RecordCell label="Thắng hợp lệ">{amount(row.eligibleWins)}</RecordCell>
          <RecordCell label="Thời gian thắng trung vị (phút)">{amount(row.medianWinMinutes)}</RecordCell>
          <RecordCell label="Credits/người-giờ">{amount(row.creditsPerPlayerHour)}</RecordCell><RecordCell label="XP/người-giờ">{amount(row.xpPerPlayerHour)}</RecordCell>
          <RecordCell label="Thời lượng gợi ý (phút)">{amount(row.suggestedReferenceMinutes)}</RecordCell>
        </tr>)}
      </RecordTable>
    </MatchComparison> : <p className="muted">{groups.length ? "Không có nhóm phù hợp." : "Chưa có trận hợp lệ đã trả thưởng."}</p>}
    {totalPages > 1 && <nav className="mt-4 flex flex-wrap items-center gap-2" aria-label="Phân trang nhóm trận">
      <button type="button" className="button button-secondary" disabled={current === 1} onClick={() => setPage(current - 1)}>Trang trước</button>
      <span className="muted text-sm">Trang {current} / {totalPages}</span>
      <button type="button" className="button button-secondary" disabled={current === totalPages} onClick={() => setPage(current + 1)}>Trang sau</button>
    </nav>}
  </div>;
}
