import { MatchComparison } from "@/components/admin/match-comparison";
import { CountReport } from "@/components/admin/match-bars";
import { RecordCell, RecordTable } from "@/components/ui/record-table";
import Link from "next/link";
import { difficultyLabel, mapLabel } from "@/lib/utils/game-labels";
import { PageHeader, Panel, StatCard } from "@/components/ui/panel";
import { adminApi } from "@/lib/api/server-api";

import type { SearchParams } from "@/lib/types/common";
import { formatAdminDate, formatNumber, param, queryString } from "@/lib/utils/format";

const labels: Record<string, string> = {
  FIXED: "Độ khó cố định", ADAPTIVE_APPLIED: "Đã đổi độ khó trong trận",
  ADAPTIVE_CONFIG_CONFIRMED: "Đã đổi cấu hình trước trận",
  ADAPTIVE_FALLBACK: "Dùng cấu hình dự phòng",
  ADAPTIVE_HOLD: "Giữ nguyên độ khó",
  ADAPTIVE_UNVERIFIED: "Chờ xác nhận điều chỉnh",
  UNKNOWN: "Chưa xác định",
};

const reasonLabels: Record<string, string> = {
  HOLD_SAFE_WINDOW_CLOSED: "Chờ thời điểm phù hợp để đổi độ khó",
  HOLD_RULE: "Đội đang chơi ở độ khó phù hợp",
  HOLD_PREMATCH_V02_UNAVAILABLE: "Chủ phòng chưa nhận được điều chỉnh trước khi trận bắt đầu",
  INPUT_INVALID: "Chưa đủ dữ liệu về đội",
  NO_APPROVED_NEXT_VALUE: "Chưa có mức điều chỉnh phù hợp",
  POLICY_DISABLED: "Đã tắt điều chỉnh tự động",
  HOLD_MINION_ZONE_INACTIVE: "Đội chưa đến khu vực cần điều chỉnh",
  HOLD_PREVIOUS_RECEIPT_PENDING: "Chờ xác nhận lần điều chỉnh trước",
  HOLD_TEAM_OVERLOADED: "Đội đang gặp khó khăn hoặc vừa có người gục",
  HOLD_PACING_COOLDOWN: "Chưa đến lúc xét thay đổi tiếp theo",
  HOLD_SUPPORT_QUOTA: "Đã hết lượt hỗ trợ",
  HOLD_HOST_COMMIT_NOT_ACCEPTED: "Chủ phòng chưa xác nhận thay đổi",
};

function resultRate(count: number, total: number, countLabel: string, totalLabel: string) {
  if (!total) return "—";
  const percent = new Intl.NumberFormat("vi-VN", { style: "percent", maximumFractionDigits: 1 }).format(count / total);
  return <>
    {formatNumber(count)} {countLabel} / {formatNumber(total)} {totalLabel}{" "}
    <span className="muted text-xs">({percent})</span>
  </>;
}

export default async function BalanceAnalyticsPage({ searchParams }: { searchParams: Promise<SearchParams> }) {
  const raw = await searchParams;
  const days = param(raw.days) || "30";
  const map = param(raw.map), difficulty = param(raw.difficulty), teamSize = param(raw.teamSize);
  const baseline = param(raw.baseline), testOnly = param(raw.testOnly) === "true";
  const [data, catalog] = await Promise.all([
    adminApi.balanceAnalytics(queryString({ days, map, difficulty, teamSize, baseline, testOnly: String(testOnly) })),
    adminApi.matchContent(),
  ]);
  const minutes = (seconds: number) => new Intl.NumberFormat("vi-VN", { maximumFractionDigits: 1 }).format(seconds / 60) + " phút";
  const groups = data.cohorts;

  return <>
    <PageHeader title="Báo cáo trận đấu" />
    <p className="mb-3 text-sm">
      <strong>{data.testOnly ? "Ngoài tập chính thức" : "Trận chính thức"}</strong>
      <span className="muted"> · Kết thúc từ {formatAdminDate(data.fromUtc)} đến {formatAdminDate(data.observedAtUtc)} (UTC+7)
        · Tối đa {formatNumber(data.limit)} trận mới nhất</span>
      {data.testOnly && <span className="block">Gồm cả QA, demo và trận chưa xác định nguồn.</span>}
    </p>
    <div className="mb-4 grid gap-3 sm:grid-cols-3">
      <StatCard label="Trận trong báo cáo" value={formatNumber(data.total)} />
      <StatCard label="Trận dùng độ khó cố định" value={formatNumber(data.fixedMatches)} />
      <StatCard label="Trận có AI đánh giá" value={formatNumber(data.adaptiveMatches)} />
    </div>
    <Panel>
      <details open={Boolean(days !== "30" || map || difficulty || teamSize || baseline || testOnly)}>
        <summary className="admin-section-title cursor-pointer">Bộ lọc báo cáo</summary>
        <form className="mt-3 grid gap-3 sm:grid-cols-2 lg:grid-cols-3" action="/admin/balance-analytics">
          <label className="admin-field">Số ngày gần nhất<input className="input" type="number" name="days" min={1} max={90} required defaultValue={days} /></label>
          <label className="admin-field">Bản đồ<select className="input" name="map" defaultValue={map}>
            <option value="">Tất cả</option>{[...new Set(catalog.entries.map((entry) => entry.map))].map((value) => <option key={value} value={value}>{mapLabel(value)}</option>)}
          </select></label>
          <label className="admin-field">Độ khó<select className="input" name="difficulty" defaultValue={difficulty}>
            <option value="">Tất cả</option>{catalog.difficulties.map((value) => <option key={value} value={value}>{difficultyLabel(value)}</option>)}
          </select></label>
          <label className="admin-field">Quy mô đội<select className="input" name="teamSize" defaultValue={teamSize}>
            <option value="">Tất cả</option>{[1, 2, 3, 4].map((size) => <option key={size} value={size}>{size} người</option>)}
          </select></label>
          <details open={Boolean(baseline || testOnly)} className="sm:col-span-2 lg:col-span-3">
            <summary className="admin-link cursor-pointer text-sm">Lọc thêm</summary>
            <div className="mt-2 grid gap-3 sm:grid-cols-2">
              <label className="admin-field">Mã cấu hình<input className="input" name="baseline" defaultValue={baseline} /></label>
              <label className="admin-field">Loại trận<select className="input" name="testOnly" defaultValue={String(testOnly)}>
                <option value="false">Trận chính thức</option><option value="true">Ngoài tập chính thức</option>
              </select></label>
            </div>
          </details>
          <div><button className="button">Áp dụng bộ lọc</button></div>
        </form>
      </details>
    </Panel>
    <Panel className="mt-5">
      <h2 className="admin-section-title">Kết quả theo nhóm trận</h2>
      {data.truncated && <p className="my-2 text-sm">Báo cáo chỉ tính {formatNumber(data.limit)} trận mới nhất. Thu hẹp bộ lọc để xem phạm vi cần kiểm tra.</p>}
      <p className="muted my-2 text-sm">{data.qualification === "COMPARABLE_DESCRIPTIVE"
        ? "Kết quả tham khảo của các trận cùng điều kiện."
        : "Chưa đủ dữ liệu để so sánh hiệu quả giữa hai nhóm."}</p>
      <details className="muted mb-3 text-sm">
        <summary className="cursor-pointer">Điều kiện so sánh</summary>
        Cần cả hai nhóm, đủ bằng chứng, cùng bản đồ, độ khó, quy mô đội, bản game và cấu hình tương thích. Không so sánh khi báo cáo bị cắt.
      </details>
      {data.cohorts.length === 0 ? <p className="muted">Chưa có kết quả trận phù hợp.</p> :
        <MatchComparison title="So sánh kết quả theo nhóm" labels={groups.map(row => labels[row.group] ?? "Chưa xác định")}
          series={[
            { label: "Số trận", values: groups.map(row => row.matches) },
            { label: "Tỷ lệ thắng", ratios: true, values: groups.map(row => row.matches > 0 ? row.wins / row.matches : null),
              detail: groups.map(row => formatNumber(row.wins) + " thắng / " + formatNumber(row.matches) + " trận") },
            { label: "Thời lượng trung bình", values: groups.map(row => row.averageSeconds),
              formatted: groups.map(row => minutes(row.averageSeconds)) },
            { label: "Tỷ lệ sống sót", ratios: true, values: groups.map(row => row.players > 0 ? row.survivors / row.players : null),
              detail: groups.map(row => formatNumber(row.survivors) + " sống sót / " + formatNumber(row.players) + " người") },
          ]}>
          <RecordTable label="So sánh kết quả theo nhóm" headings={["Nhóm trận", "Số trận", "Tỷ lệ thắng", "Thời lượng trung bình", "Tỷ lệ sống sót", "Trận gần đây"]}>
            {data.cohorts.map(row => <tr role="row" key={row.group}>
              <RecordCell label="Nhóm trận">{labels[row.group] ?? "Chưa xác định"}</RecordCell>
              <RecordCell label="Số trận">{formatNumber(row.matches)}</RecordCell>
              <RecordCell label="Tỷ lệ thắng">{resultRate(row.wins, row.matches, "thắng", "trận")}</RecordCell>
              <RecordCell label="Thời lượng trung bình">{minutes(row.averageSeconds)}</RecordCell>
              <RecordCell label="Tỷ lệ sống sót">{resultRate(row.survivors, row.players, "sống sót", "người")}</RecordCell>
              <RecordCell label="Trận gần đây">
                <div className="flex flex-wrap gap-x-3 gap-y-1">
                  {row.recentMatchIds.map((id, index) => <Link key={id} className="admin-link" href={`/admin/matches/${id}`}>Trận {index + 1}</Link>)}
                </div>
              </RecordCell>
            </tr>)}
          </RecordTable>
        </MatchComparison>}
    </Panel>
    <Panel className="mt-5">
      <details>
        <summary className="admin-section-title cursor-pointer">Chi tiết điều chỉnh</summary>
        <CountReport title="Chi tiết điều chỉnh" category="Ghi nhận" unit="lần" rows={[
          ["Đã duyệt thay đổi", data.approved], ["Game đã áp dụng", data.applied],
          ["Máy người chơi ghi nhận", data.clientObserved], ["Áp dụng thất bại", data.failedEffect],
        ]} />
        <p className="muted mt-3 text-sm">Hoàn tác đã xác nhận · {data.confirmedRollbacks == null ? "Chưa ghi nhận" : data.confirmedRollbacks + " lần"}</p>
        <h3 className="mt-4 font-semibold">Lý do giữ nguyên hoặc dùng cấu hình dự phòng</h3>
        {data.reasons.length === 0 ? <p className="muted mt-2">Chưa ghi nhận lý do.</p> :
          <>
            <CountReport title="Lý do giữ nguyên hoặc dùng cấu hình dự phòng" category="Lý do" unit="trận"
              rows={data.reasons.map(row => [reasonLabels[row.reason] ?? row.reason, row.matches])} />
            <details className="muted mt-2 text-xs">
              <summary className="cursor-pointer">Mã lý do và số trận</summary>
              <ul className="mt-2 space-y-1 break-all">{data.reasons.map(row => <li key={row.reason}>
                <code>{row.reason}</code> · {formatNumber(row.matches)} trận
              </li>)}</ul>
            </details>
          </>}
      </details>
    </Panel>
  </>;
}
