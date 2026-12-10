import Link from "next/link";
import { accountStatusLabel, playerGameActivity } from "@/components/admin/connection-evidence";
import { TableFilterPopover } from "@/components/admin/table-filter-popover";
import { EmptyState } from "@/components/ui/empty-state";
import { Pagination } from "@/components/ui/pagination";
import { PageHeader, Panel } from "@/components/ui/panel";
import { RecordCell, RecordTable } from "@/components/ui/record-table";
import { StatusBadge, statusLabel } from "@/components/ui/status-badge";
import { adminApi } from "@/lib/api/server-api";
import type { SearchParams } from "@/lib/types/common";
import { formatNumber, param, queryString } from "@/lib/utils/format";

const listPath = "/admin/users";
const roles = ["PLAYER", "ADMIN"];
const statuses = ["ACTIVE", "LOCKED"];

export default async function UsersPage({ searchParams }: { searchParams: Promise<SearchParams> }) {
  const raw = await searchParams;
  const page = Math.min(100000, Math.max(1, parseInt(param(raw.page), 10) || 1));
  const search = param(raw.search).trim().slice(0, 255);
  const role = roles.find(value => value === param(raw.role)) ?? "";
  const status = statuses.find(value => value === param(raw.status)) ?? "";
  const online = param(raw.onlineEstimateOnly) === "true";
  const params = { search, role, status, onlineEstimateOnly: online ? "true" : "" };
  const result = await adminApi.users(queryString({ page, pageSize: 20, ...params }));
  const from = listPath + queryString({ ...params, page: page > 1 ? page : undefined });
  const filtered = Boolean(search || role || status || online);
  const applied = [role && statusLabel(role), status && accountStatusLabel(status), online && "Online"].filter(Boolean);

  return <>
    <PageHeader title="Người dùng" />
    <Panel className="mb-4">
      <div className="flex flex-wrap items-center gap-2">
        <form action={listPath} className="flex min-w-0 flex-[1_1_18rem] flex-wrap items-center gap-2">
          {Object.entries(params).filter(([name, value]) => name !== "search" && value)
            .map(([name, value]) => <input type="hidden" name={name} value={value} key={name} />)}
          <input className="input min-w-0 flex-1" aria-label="Tìm tài khoản" name="search" maxLength={255}
            defaultValue={search} placeholder="Tên, tài khoản hoặc email" />
          <button className="button" type="submit">Tìm kiếm</button>
        </form>
        <TableFilterPopover id="admin-user-filters" label="Người dùng" triggerLabel="Bộ lọc" active={applied.length > 0}>
          <form action={listPath} className="grid gap-3">
            {search && <input type="hidden" name="search" value={search} />}
            <label className="admin-field">Vai trò
              <select className="input" name="role" defaultValue={role}><option value="">Tất cả</option>
                {roles.map(value => <option key={value} value={value}>{statusLabel(value)}</option>)}
              </select>
            </label>
            <label className="admin-field">Trạng thái tài khoản
              <select className="input" name="status" defaultValue={status}><option value="">Tất cả</option>
                {statuses.map(value => <option key={value} value={value}>{accountStatusLabel(value)}</option>)}
              </select>
            </label>
            <label className="flex items-center gap-2 text-sm">
              <input type="checkbox" name="onlineEstimateOnly" value="true" defaultChecked={online} /> Chỉ hiện người chơi Online
            </label>
            <button className="button justify-self-start">Áp dụng</button>
          </form>
        </TableFilterPopover>
        {filtered && <Link href={listPath} className="admin-link text-sm">Xóa bộ lọc</Link>}
      </div>
      {applied.length > 0 && <p className="muted mt-3 text-sm">{applied.join(" · ")}</p>}
    </Panel>
    {typeof result.totalItems === "number" && <p className="muted mb-3 text-sm">{formatNumber(result.totalItems)} tài khoản{filtered ? " phù hợp" : ""}</p>}
    {result.items.length === 0 ? <EmptyState title="Không tìm thấy người dùng" /> :
      <RecordTable label="Người dùng" headings={["Người dùng", "Vai trò", "Cấp", "Số dư Credits", "Tài khoản", "Kết nối game", "Hoạt động gần nhất"]}>
        {result.items.map(user => {
          const activity = playerGameActivity(user);
          return <tr role="row" key={user.userId}>
            <RecordCell label="Người dùng">
              <Link className="admin-link block break-words font-semibold"
                href={listPath + "/" + encodeURIComponent(user.userId) + queryString({ from })}>
                {user.displayName || user.username}
              </Link>
              {user.displayName && user.displayName !== user.username && <p className="muted break-words text-xs">{user.username}</p>}
            </RecordCell>
            <RecordCell label="Vai trò">{statusLabel(user.role)}</RecordCell>
            <RecordCell label="Cấp">{formatNumber(user.role === "PLAYER" ? user.level : null)}</RecordCell>
            <RecordCell label="Số dư Credits">{formatNumber(user.role === "PLAYER" ? user.walletBalance : null)}</RecordCell>
            <RecordCell label="Tài khoản"><StatusBadge status={user.status} label={accountStatusLabel(user.status)} /></RecordCell>
            <RecordCell label="Kết nối game">{user.role === "PLAYER" ? <StatusBadge status={activity.connection === "Online" ? "ACTIVE" : "UNKNOWN"} label={activity.connection} /> : "—"}</RecordCell>
            <RecordCell label="Hoạt động gần nhất">{activity.lastActivity}</RecordCell>
          </tr>;
        })}
      </RecordTable>}
    <Pagination page={result.page} totalPages={result.totalPages} pathname={listPath} params={params} />
  </>;
}
