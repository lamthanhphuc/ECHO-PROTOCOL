import { TableRegion } from "@/components/ui/table-region";
import { RemoteFixedActivation } from "@/components/admin/remote-fixed-activation";
import { FixedImpact } from "@/components/admin/fixed-impact";
import Link from "next/link";
import { redirect } from "next/navigation";
import { configurationLabel, fixedMatchSource } from "@/lib/utils/match-configuration";
import { difficultyLabel, gameplayLabel, mapLabel, modeLabel } from "@/lib/utils/game-labels";
import { PageHeader, Panel } from "@/components/ui/panel";
import { StatusBadge } from "@/components/ui/status-badge";
import { adminApi } from "@/lib/api/server-api";
import type { SearchParams } from "@/lib/types/common";
import { formatAdminDate as formatDate, param, queryString } from "@/lib/utils/format";

const auditLabels = {
  CREATE: "Tạo", ACTIVATE: "Kích hoạt", DEACTIVATE: "Ngừng kích hoạt",
  EDIT: "Sửa bản nháp", UPDATE: "Sửa bản nháp", DELETE: "Xóa bản nháp", ARCHIVE: "Ẩn khỏi danh sách", ROLLBACK: "Quay lại bản trước",
};
const automaticReasons = new Set(["Version created", "Draft deleted", "Draft updated"]);

const retiredLabels: Record<string, string> = {
  stalkerHearing: "Hệ số nghe của Stalker",
  listenerHearing: "Hệ số tầm nghe của Listener",
  doorTravelSeconds: "Thời gian đóng mở cửa (giây)",
  toolsPerZone: "Ngân sách công cụ mỗi Zone",
  zone1ToolBudget: "Phân bổ công cụ Zone 1",
  zone2ToolBudget: "Phân bổ công cụ Zone 2",
  zone3ToolBudget: "Phân bổ công cụ Zone 3",
};

export default async function RemoteFixedDetailPage({ params, searchParams }: { params: Promise<{ version: string }>; searchParams: Promise<SearchParams> }) {
  const { version } = await params;
  const query = await searchParams;
  const includeArchived = param(query.includeArchived);
  const [detail, gameplayFields, status, catalog, defaults] = await Promise.all([
    adminApi.remoteFixedVersion(version), adminApi.remoteGameplayFields(), adminApi.remoteFixedStatus(), adminApi.matchContent(), adminApi.unityBalanceDefaults(),
  ]);
  if (detail.mapId === "Salvage_SciFi") {
    redirect("/admin/remote-fixed" + queryString({ tab: "versions", mapId: detail.mapId, version, includeArchived, page: param(query.page) }));
  }
  let snapshot: (Record<string, unknown> & { schemaVersion?: string }) | null = null;
  try { snapshot = JSON.parse(detail.snapshotJson); } catch { snapshot = null; }
  const overrides: { key: string; value: number }[] = Array.isArray(snapshot?.gameplay) ? snapshot.gameplay : [];
  const content = snapshot?.content as unknown as { mode: string; monster: string; route: string; gameVersion: string } | undefined;
  const groups = [
    { title: "Người chơi", key: "player", fields: [["maxHealth", "Máu tối đa"], ["walkSpeed", "Tốc độ đi"], ["sprintSpeed", "Tốc độ chạy"], ["maxStamina", "Thể lực tối đa"]] },
    { title: "Kẻ săn đuổi", key: "stalker", fields: [["patrolSpeed", "Tốc độ tuần tra"], ["chaseSpeed", "Tốc độ truy đuổi"]] },
    { title: "Quái phụ", key: "minion", fields: [["roamSpeed", "Tốc độ lang thang"], ["trackSpeed", "Tốc độ theo dấu"]] },
  ];
  const scope = queryString({ mapId: detail.mapId, difficulty: detail.difficulty, page: 1, pageSize: 100 });
  const history = await adminApi.remoteFixedHistory(scope);
  const activeVersion = detail.activeVersion;
  const active = activeVersion && !detail.isActive ? await adminApi.remoteFixedVersion(activeVersion) : null;
  let previous: typeof snapshot = null;
  try { if (active) previous = JSON.parse(active.snapshotJson); } catch { previous = null; }
  const oldOverrides: { key: string; value: number }[] = Array.isArray(previous?.gameplay) ? previous.gameplay : [];
  const visibleLabels = new Map([...Object.entries(retiredLabels), ...gameplayFields.map(field => [field.key, field.label] as const)]);
  const changes = groups.flatMap(({ key, fields }) => fields.map(([field, label]) => ({
    label,
    before: (previous?.[key] as Record<string, number> | undefined)?.[field],
    after: (snapshot?.[key] as Record<string, number> | undefined)?.[field],
  }))).concat([...new Set([...overrides, ...oldOverrides].map((entry) => entry.key))].filter(key => visibleLabels.has(key)).map((key) => ({
    label: gameplayLabel(visibleLabels.get(key)!),
    before: oldOverrides.find((entry) => entry.key === key)?.value,
    after: overrides.find((entry) => entry.key === key)?.value,
  }))).filter(({ before, after }) => before !== after);
  const oldBuild = (previous?.content as { gameVersion?: string } | undefined)?.gameVersion;
  const variant = catalog.entries.find(entry => entry.map === detail.mapId);
  const scopeParams = { mapId: detail.mapId, difficulty: detail.difficulty, gameVersion: content?.gameVersion };
  const scopeLabel = [mapLabel(detail.mapId), variant && modeLabel(variant.mode), difficultyLabel(detail.difficulty)].filter(Boolean).join(" · ");
  const activationBlocked = content && !catalog.gameVersions.includes(content.gameVersion)
    ? `Phiên bản game ${content.gameVersion} chưa được hỗ trợ.`
      : null;
  const source = fixedMatchSource({ enabled: status.remoteFixedEnabled, activeVersion,
    snapshotJson: detail.isActive ? detail.snapshotJson : active?.snapshotJson,
    build: content?.gameVersion, supportedBuilds: catalog.gameVersions });
  const returnScope = param(query.fromList) === "1"
    ? { mapId: param(query.fromMap), difficulty: param(query.fromDifficulty) } : scopeParams;
  return <>
    <Link className="mb-4 inline-block admin-link" href={"/admin/remote-fixed" + queryString({ tab: "versions", ...returnScope, includeArchived, page: param(query.page) })}>← Phiên bản cấu hình</Link>
    <PageHeader title={configurationLabel(detail.version)} description={scopeLabel} />
    {!detail.isActive && <Link className="button button-secondary mb-4" href={"/admin/remote-fixed" + queryString({ ...scopeParams, create: 1, copy: detail.version })}>Sao chép thành bản mới</Link>}
    <Panel>
      <div className="flex flex-wrap items-center gap-x-4 gap-y-2 text-sm">
        <StatusBadge status={detail.isActive ? "ACTIVE" : detail.isArchived ? "ARCHIVED" : detail.hasBeenActivated ? "RETIRED" : "DRAFT"}
          label={detail.isActive ? "Đang kích hoạt" : undefined} />
        {content?.gameVersion && <span>Phiên bản game {content.gameVersion}</span>}
        <span className="muted">Ngày tạo · {formatDate(detail.createdAtUtc)}</span>
      </div>
      <p className="mt-3 text-sm">Nguồn cho trận mới · <strong>{source.label}</strong></p>
      {source.detail && <p className="muted mt-1 text-sm">{source.detail}</p>}
    </Panel>
    <div className="mt-5 grid gap-5 xl:grid-cols-2">
      <Panel><h2 className="admin-section-title mb-3">Thông số cân bằng</h2>
        {snapshot ? groups.map((group) => <div key={group.key} className="mb-4"><h3 className="mb-2 font-semibold">{group.title}</h3><dl className="grid gap-2 sm:grid-cols-2">{group.fields.map(([key, label]) => <div key={key} className="flex justify-between gap-3 border-b border-[var(--line)] py-1 text-sm"><dt className="muted">{label}</dt><dd>{(snapshot?.[group.key] as Record<string, number> | undefined)?.[key] ?? "—"}</dd></div>)}</dl></div>) : <p role="alert" className="text-rose-300">Không đọc được thông số cấu hình.</p>}
        {overrides.some(entry => visibleLabels.has(entry.key)) && <div>
          <h3 className="mb-2 font-semibold">Thông số trong trận</h3>
          <dl className="grid gap-2 sm:grid-cols-2">{overrides.filter(entry => visibleLabels.has(entry.key)).map((entry) => <div className="flex justify-between gap-2 text-sm" key={entry.key}>
            <dt className="muted">{gameplayLabel(visibleLabels.get(entry.key)!)}
              {retiredLabels[entry.key] && <span className="ml-2 text-xs">· Tùy chỉnh cũ</span>}</dt><dd>{entry.value}</dd>
          </div>)}</dl>
        </div>}
        <details className="mt-4 text-sm"><summary className="cursor-pointer text-red-300">Chi tiết kỹ thuật</summary>
          <p className="muted mt-2 break-all">Mã cấu hình · {detail.version}</p>
          <p className="muted mt-2">Định dạng cấu hình · {snapshot?.schemaVersion ?? "—"}</p>
          <pre className="mt-3 overflow-auto whitespace-pre-wrap break-all rounded bg-black/20 p-4 text-xs">{detail.snapshotJson}</pre>
          <p className="code mt-2 break-all">{detail.contentHash}</p>
        </details>
      </Panel>
      {snapshot && <FixedImpact mapId={detail.mapId} difficulty={detail.difficulty} build={content?.gameVersion}
        defaults={defaults} enabled={status.remoteFixedEnabled} fields={[
          ...groups.flatMap(group => group.fields.map(([key, label]) => ({
            key, label, value: (snapshot?.[group.key] as Record<string, number> | undefined)?.[key],
          }))),
          ...overrides.map(item => ({ ...item, label: gameplayLabel(visibleLabels.get(item.key) ?? item.key) })),
        ]} />}
      <Panel><h2 className="admin-section-title mb-2">Áp dụng cấu hình</h2>
        {active && <div className="mb-4 border-b border-[var(--line)] pb-4 text-sm">
          <h3 className="font-semibold">So với bản đang kích hoạt</h3>
          <p className="muted mt-1">{configurationLabel(active.version)}</p>
          {oldBuild !== content?.gameVersion && <p className="mt-2">Bản game · {oldBuild ?? "Mọi bản tương thích"} → {content?.gameVersion ?? "Mọi bản tương thích"}</p>}
          {!previous || !snapshot ? <p className="muted mt-2">Không đọc được dữ liệu để so sánh.</p> : changes.length ? <dl className="mt-2 space-y-1">
            {changes.map(({ label, before, after }) => <div key={label} className="flex flex-wrap justify-between gap-2"><dt>{label}</dt><dd>{before ?? "Mặc định"} → {after ?? "Mặc định"}</dd></div>)}
          </dl> : <p className="muted mt-2">Các thông số hiển thị có cùng giá trị.</p>}
        </div>}
        <RemoteFixedActivation version={detail.version} activeVersion={activeVersion} isActive={detail.isActive} activationBlocked={activationBlocked}
          scope={scopeLabel} gameVersion={content?.gameVersion} lifecycle={detail} /></Panel>
    </div>
    <Panel className="mt-5"><h2 className="admin-section-title mb-4">Lịch sử thay đổi trong phạm vi</h2>
      {history.items.length === 0 ? <p className="muted text-sm">Chưa có thao tác.</p> : <TableRegion label="Lịch sử thay đổi cấu hình trận"><table aria-label="Lịch sử thay đổi cấu hình trận"><thead><tr><th scope="col">Thao tác</th><th scope="col">Trước đó</th><th scope="col">Áp dụng</th><th scope="col">Người thực hiện</th><th scope="col">Lý do</th><th scope="col">Thời gian</th></tr></thead><tbody>
        {history.items.map((item) => <tr key={item.id} className={item.targetVersion === detail.version || item.previousVersion === detail.version ? "bg-white/5" : undefined}><td>{auditLabels[item.action] ?? "Cập nhật cấu hình"}</td><td>{configurationLabel(item.previousVersion)}</td><td>{configurationLabel(item.targetVersion)}</td><td><Link className="admin-link" href={"/admin/users/" + item.adminUserId}>Xem tài khoản</Link></td><td>{item.reason && !automaticReasons.has(item.reason) ? item.reason : "—"}</td><td>{formatDate(item.createdAtUtc)}</td></tr>)}
      </tbody></table></TableRegion>}
    </Panel>
  </>;
}
