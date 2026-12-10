import Link from "next/link";
import { EmptyState } from "@/components/ui/empty-state";
import { PageHeader, Panel } from "@/components/ui/panel";
import { Pagination } from "@/components/ui/pagination";
import { RecordCell, RecordTable } from "@/components/ui/record-table";
import { StatusBadge } from "@/components/ui/status-badge";
import { adminApi } from "@/lib/api/server-api";
import type { SearchParams } from "@/lib/types/common";
import { formatAdminDate, formatNumber, param, queryString } from "@/lib/utils/format";
import { matchMapLabel } from "@/lib/utils/game-labels";

const path = "/admin/matches/profile-jobs";
const reasons: Record<string, string> = {
  other: "Lỗi xử lý khác",
  MATCH_RESULT_PENDING: "Chưa có kết quả trận",
  MATCH_AUTHORITY_PENDING: "Trận chưa chốt trạng thái",
  TERMINAL_TELEMETRY_MISSING: "Thiếu dữ liệu kết thúc trận",
  TERMINAL_TELEMETRY_CONFLICT: "Dữ liệu kết thúc trận mâu thuẫn",
  AI_PROFILE_POLICY_NOT_CONFIGURED: "Thiếu quy tắc tính hồ sơ",
  AI_PROFILE_LINEAGE_VERSION_CONFLICT: "Phiên bản hồ sơ không khớp",
  AI_PROFILE_IMMUTABLE_SCORE_CONFLICT: "Điểm đã lưu không khớp",
  PLAYER_PROFILE_PENDING: "Hồ sơ người chơi chưa xử lý xong",
  TEAM_PROFILE_PENDING: "Hồ sơ đội chưa xử lý xong",
};
const reasonLabel = (value: string) => Object.hasOwn(reasons, value) ? reasons[value] : "Lỗi xử lý khác";

export default async function ProfileJobsPage({ searchParams }: { searchParams: Promise<SearchParams> }) {
  const raw = await searchParams;
  const requestedStatus = param(raw.status);
  const status = requestedStatus === "failed" || requestedStatus === "expired" ? requestedStatus : "";
  const reason = param(raw.reason).slice(0, 200);
  const minimum = param(raw.minAttempts);
  const minAttempts = /^\d{1,9}$/.test(minimum) ? minimum : "";
  const page = Math.min(100000, Math.max(1, parseInt(param(raw.page), 10) || 1));
  const params = { status, reason, minAttempts };
  const result = await adminApi.profileJobs(queryString({ page, pageSize: 20, ...params }));
  const from = path + queryString({ ...params, page: page > 1 ? page : undefined });
  const reasonOptions = result.reasons.filter(value => Object.hasOwn(reasons, value));

  return <>
    <Link className="admin-link mb-4 inline-block" href="/admin/matches?tab=matches">← Trận đấu</Link>
    <PageHeader title="Hồ sơ AI cần kiểm tra" />
    <Panel className="mb-4">
      <form action={path} className="grid items-end gap-3 sm:grid-cols-2">
        <label className="admin-field">Trạng thái
          <select className="input" name="status" defaultValue={status}>
            <option value="">Tất cả cần kiểm tra</option><option value="failed">Thất bại</option>
            <option value="expired">Quá thời gian xử lý</option>
          </select>
        </label>
        <label className="admin-field">Lý do
          <select className="input" name="reason" defaultValue={reason}>
            <option value="">Tất cả</option>
            {reason && !reasonOptions.includes(reason) && <option value={reason}>{reasonLabel(reason)}</option>}
            {reasonOptions.map(value => <option key={value} value={value}>{reasonLabel(value)}</option>)}
          </select>
        </label>
        <details open={Boolean(minAttempts)} className="sm:col-span-2">
          <summary className="admin-link cursor-pointer text-sm">Lọc thêm</summary>
          <label className="admin-field mt-2 max-w-xs">Số lần thử tối thiểu
            <input className="input" name="minAttempts" type="number" min={0} max={999999999} step={1} defaultValue={minAttempts} />
          </label>
        </details>
        <div className="flex flex-wrap items-center gap-2">
          <button className="button">Áp dụng bộ lọc</button>
          {(status || reason || minAttempts) && <Link className="admin-link text-sm" href={path}>Xóa bộ lọc</Link>}
        </div>
      </form>
    </Panel>
    <p className="muted mb-3 text-sm">{formatNumber(result.totalItems)} hồ sơ cần kiểm tra</p>
    {!result.items.length ? <EmptyState title="Không có hồ sơ AI phù hợp" /> :
      <RecordTable label="Hồ sơ AI cần kiểm tra" headings={["Trận đấu", "Vấn đề", "Chi tiết", "Thao tác"]}>
        {result.items.map(job => <tr role="row" key={job.matchId}>
          <RecordCell label="Trận đấu">
            <p className="break-words font-semibold">{job.roomCode || (job.hasMatch ? "Trận chưa có tên" : "Không tìm thấy trận")}</p>
            <p className="muted text-xs">{[job.mapId && matchMapLabel(job.mapId), job.endedAtUtc && formatAdminDate(job.endedAtUtc)].filter(Boolean).join(" · ")}</p>
          </RecordCell>
          <RecordCell label="Vấn đề">
            <p>{job.lastError ? reasonLabel(job.lastError) : "Chưa có lý do"}</p>
            <div className="mt-1"><StatusBadge status={job.status} label={job.status === "FAILED" ? "Chưa cập nhật được" : "Quá thời gian xử lý"} /></div>
          </RecordCell>
          <RecordCell label="Chi tiết">
            <details className="muted text-sm">
              <summary className="cursor-pointer">Chi tiết xử lý</summary>
              <p className="mt-1">{formatNumber(job.attempts)} lần thử</p>
              {job.lastError && <code className="block break-all text-xs">{job.lastError}</code>}
            </details>
          </RecordCell>
          <RecordCell label="Thao tác">
            {job.hasMatch ? <Link className="admin-link inline-block py-1" href={`/admin/matches/${job.matchId}${queryString({ from })}`}>
              Xem trận<span className="sr-only">{job.roomCode && " " + job.roomCode}</span>
            </Link> : "—"}
          </RecordCell>
        </tr>)}
      </RecordTable>}
    <Pagination page={result.page} totalPages={result.totalPages} pathname={path} params={params} />
  </>;
}
