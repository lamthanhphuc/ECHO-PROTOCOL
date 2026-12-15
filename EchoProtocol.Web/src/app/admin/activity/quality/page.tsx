import { MatchComparison } from "@/components/admin/match-comparison";
import { CountReport } from "@/components/admin/match-bars";
import { TableRegion } from "@/components/ui/table-region";
import { VersionFilter } from "./version-filter";
import Link from "next/link";
import { GameActivityTabs } from "@/components/admin/game-activity-tabs";
import { PageHeader, Panel } from "@/components/ui/panel";
import { adminApi } from "@/lib/api/server-api";
import { BackendApiError } from "@/lib/errors";
import { fps, measure, perSample, qualitySummary } from "@/components/admin/quality-summary";
import { qualityFilters } from "@/components/admin/report-filters";
import type { SearchParams } from "@/lib/types/common";
import { formatNumber, queryString } from "@/lib/utils/format";

const periods = [1, 7, 30, 90];
const percent = new Intl.NumberFormat("vi-VN", { style: "percent", maximumFractionDigits: 1 });
const issueGroups = [
  { key: "joinFailures", label: "Không vào được phòng", color: "#eda292" },
  { key: "createFailures", label: "Không tạo được phòng", color: "#d9a772" },
  { key: "matchInterruptions", label: "Gián đoạn trong trận", color: "#a9afdf" },
  { key: "reconnectFailures", label: "Kết nối lại thất bại", color: "#da8baf" },
] as const;


export default async function GameQualityPage({ searchParams }: { searchParams: Promise<SearchParams> }) {
  const params = await searchParams;
  const days = periods.includes(Number(params.days)) ? Number(params.days) : 30;
  const { version, build: selectedBuild } = qualityFilters(params);
  const baseQuery = { days, version: version || undefined };
  const report = await adminApi.gameQuality(queryString({ ...baseQuery, build: selectedBuild || undefined })).catch(error => {
    if (error instanceof BackendApiError && error.status !== 403) return null;
    throw error;
  });
  const { sum, roomAttempts, roomFailures, hostFps, clientFps, pingCount, averagePing } = qualitySummary(report?.builds ?? []);
  const ids = report?.builds.map(build => build.buildId) ?? [];
  function buildLabel(id: string) {
    const prefix = id.slice(0, 8);
    const similar = ids.filter(other => other !== id && other.startsWith(prefix));
    if (!similar.length) return prefix;
    let length = 4;
    while (similar.some(other => other.endsWith(id.slice(-length)))) length++;
    return length >= id.length - 8 ? id : prefix + "…" + id.slice(-length);
  }
  const issues = issueGroups.map(group => ({ ...group, count: sum(group.key) }));
  const maxIssueCount = Math.max(1, ...issues.map(issue => issue.count));
  const pingP95 = report?.pingP95;
  const buildNames = report?.builds.map(build => <span key={build.buildId}>
    <span className="block break-all">{build.version}</span>
    {selectedBuild === build.buildId
      ? <span className="muted block text-xs">Bản {buildLabel(build.buildId)}</span>
      : <Link className="admin-link mt-0.5 inline-block break-all text-xs" href={"/admin/activity/quality" +
        queryString({ days, version: build.version, build: build.buildId })}>Bản {buildLabel(build.buildId)}</Link>}
  </span>) ?? [];
  const failures = report?.builds.map(build => issueGroups.reduce((n, group) => n + build[group.key], 0)) ?? [];

  return <>
    <PageHeader title="Chất lượng chơi" />
    <GameActivityTabs active="quality" days={days} />
    <Panel className="mb-4">
      <form className="operation-filters flex flex-wrap items-end gap-3">
        <label className="grid min-w-40 gap-1 text-sm">Thời gian
          <select name="days" aria-label="Thời gian" className="input" defaultValue={days}>
            {periods.map(period => <option key={period} value={period}>{period} ngày gần nhất</option>)}
          </select>
        </label>
        <VersionFilter key={version + selectedBuild + days} version={version} versions={report?.versions ?? []} build={selectedBuild} />
        <button className="button" type="submit">Áp dụng</button>
        {report && report.builds.length > 0 && <p className="muted ml-auto self-end pb-2 text-sm">
          {formatNumber(report.players)} người được ghi nhận · {formatNumber(report.builds.length)} bản game
        </p>}
      </form>
      {selectedBuild && <p className="mt-2 flex flex-wrap gap-x-3 text-sm">
        <span className="break-all">Bản {selectedBuild}</span>
        <Link className="admin-link" href={"/admin/activity/quality" + queryString(baseQuery)}>Xem tất cả bản trong bộ lọc</Link>
      </p>}
    </Panel>
    {!report ? <Panel><p role="status">Chưa tải được báo cáo chất lượng chơi.</p></Panel> :
      report.builds.length === 0 ? <Panel>
        <h2 className="admin-section-title">Chưa có dữ liệu trong khoảng đã chọn</h2>
        <p className="muted mt-2 text-sm">Số liệu xuất hiện khi bản game có hỗ trợ gửi dữ liệu.</p>
      </Panel> : <div className="space-y-4">
        <div className="grid gap-3 md:grid-cols-3">
          <div className="panel operation-metric">
            <p>FPS trong trận</p>
            <strong>{clientFps !== "—" ? clientFps : hostFps}</strong>
            <p>{clientFps !== "—" ? "Máy người chơi" : hostFps !== "—" ? "Máy chủ phòng" : "Chưa có mẫu đo"}</p>
          </div>
          <div className="panel operation-metric">
            <p>Ping đến chủ phòng</p>
            <strong>{averagePing}</strong>
            <p>{pingCount > 0 ? `Trung bình · ${formatNumber(pingCount)} mẫu` : "Chưa có mẫu đo"}</p>
            {pingCount > 0 && <p>{pingP95 ? <>P95 <b className="text-[var(--text)]">{formatNumber(pingP95.milliseconds)} ms</b>
              <span> · {formatNumber(pingP95.samples)} mẫu</span></> : "Chưa có P95"}</p>}
          </div>
          <div className="panel operation-metric">
            <p>Vào phòng thất bại</p>
            <strong>{roomAttempts > 0 ? percent.format(roomFailures / roomAttempts) : "—"}</strong>
            <p>{roomAttempts > 0 ? formatNumber(roomFailures) + " trên " + formatNumber(roomAttempts) + " lần vào phòng" : "Chưa có lượt vào phòng được ghi nhận"}</p>
          </div>
        </div>
        {pingCount === 0 && clientFps === "—" && <p className="muted text-sm">
          Chưa nhận được mẫu FPS và ping từ máy người chơi trong phạm vi đã chọn.
        </p>}
        <div className="grid gap-4 xl:grid-cols-[minmax(0,2fr)_minmax(0,1fr)]">
          <Panel className="min-w-0">
            <div className="flex flex-wrap items-baseline justify-between gap-2">
              <h2 className="admin-section-title">Theo bản game</h2>
            </div>
            <MatchComparison title="Chất lượng theo bản game" labels={buildNames} series={[
              { label: "FPS người chơi", values: report.builds.map(b => perSample(b.clientFrames * 1000, b.clientMilliseconds)),
                formatted: report.builds.map(b => fps(b.clientFrames, b.clientMilliseconds)) },
              { label: "FPS chủ phòng", values: report.builds.map(b => perSample(b.hostFrames * 1000, b.hostMilliseconds)),
                formatted: report.builds.map(b => fps(b.hostFrames, b.hostMilliseconds)) },
              { label: "Ping trung bình", values: report.builds.map(b => perSample(b.pingMilliseconds, b.pingSamples)),
                formatted: report.builds.map(b => measure(b.pingMilliseconds, b.pingSamples, "ms")) },
              { label: "Ping P95", values: report.builds.map(b => b.pingSamples > 0 ? b.pingP95?.milliseconds ?? null : null),
                formatted: report.builds.map(b => b.pingP95 ? formatNumber(b.pingP95.milliseconds) + " ms" : "—") },
              { label: "Số người", values: report.builds.map(b => b.players) },
              { label: "Lỗi kết nối", values: failures },
            ]}>
              <TableRegion label="Bảng chất lượng theo bản game">
                <table className="w-full !min-w-[30rem] table-fixed text-sm [&_th]:!whitespace-normal [&_th]:!px-2.5 [&_td]:!px-2.5">
                  <caption className="sr-only">Chất lượng theo bản game</caption>
                  <thead><tr>
                    <th scope="col" className="w-[27%]">Bản game</th>
                    <th scope="col" className="w-[12%] text-right">Số người</th>
                    <th scope="col" className="w-[17%] text-right">FPS chủ phòng</th>
                    <th scope="col" className="w-[17%] text-right">FPS người chơi</th>
                    <th scope="col" className="w-[12%] text-right">Ping</th>
                    <th scope="col" className="text-right">Lỗi kết nối</th>
                  </tr></thead>
                  <tbody>{report.builds.map((build, index) =>
                    <tr key={build.version + ":" + build.buildId} className="tabular-nums">
                      <th scope="row" className="normal-case tracking-normal">{buildNames[index]}</th>
                      <td className="text-right">{formatNumber(build.players)}</td>
                      <td className="text-right whitespace-nowrap">{fps(build.hostFrames, build.hostMilliseconds)}</td>
                      <td className="text-right whitespace-nowrap">{fps(build.clientFrames, build.clientMilliseconds)}</td>
                      <td className="text-right whitespace-nowrap">{measure(build.pingMilliseconds, build.pingSamples, "ms")}
                        {build.pingSamples > 0 && <span className="muted block text-xs">
                          {build.pingP95 ? `P95 ${formatNumber(build.pingP95.milliseconds)} ms` : "Chưa có P95"}
                        </span>}
                      </td>
                      <td className="text-right">{formatNumber(failures[index])}</td>
                    </tr>)}</tbody>
                </table>
              </TableRegion>
            </MatchComparison>
          </Panel>
          <Panel>
            <h2 className="admin-section-title">Lỗi theo giai đoạn</h2>
            <CountReport title="Lỗi theo giai đoạn" category="Giai đoạn" unit="lỗi"
              rows={issues.map(issue => [issue.label, issue.count])} chart={
              <dl className="mt-4 space-y-3">
                {issues.map(issue => <div key={issue.key} className="grid grid-cols-[minmax(0,1fr)_auto] gap-x-3 gap-y-1.5">
                  <dt className="muted text-sm">{issue.label}</dt>
                  <dd className="text-sm font-semibold tabular-nums">{formatNumber(issue.count)}</dd>
                  <div aria-hidden="true" className="col-span-2 h-1.5 overflow-hidden rounded-full bg-white/10">
                    <div className="h-full rounded-full" style={{ width: (100 * issue.count / maxIssueCount) + "%", backgroundColor: issue.color }} />
                  </div>
                </div>)}
              </dl>
            } />
          </Panel>
        </div>
        <details className="muted rounded-lg border border-[var(--line)] px-4 py-3 text-sm">
          <summary className="cursor-pointer">Cách đọc số liệu</summary>
          <ul className="mt-2 list-disc space-y-1 pl-5">
            <li>FPS đo khi cửa sổ game ở phía trước trong trận. Ping đo từ máy người chơi đến chủ phòng.</li>
            <li>Khoảng 95% mẫu ping bằng hoặc thấp hơn P95. Chỉ bản có gửi từng mẫu đo mới có P95.</li>
            <li>Lỗi kết nối là số sự kiện. Một lần gián đoạn có thể phát sinh thêm một sự kiện kết nối lại thất bại.</li>
            <li>Dấu gạch ngang nghĩa là chưa có mẫu đủ để tính.</li>
          </ul>
        </details>
      </div>}
  </>;
}
