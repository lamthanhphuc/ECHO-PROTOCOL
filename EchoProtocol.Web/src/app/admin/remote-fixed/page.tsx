import Link from "next/link";
import { FixedDefaults, SalvageRuleSummary } from "@/components/admin/configuration-defaults";
import { RemoteFixedActivation } from "@/components/admin/remote-fixed-activation";
import { RemoteFixedCreateForm } from "@/components/admin/remote-fixed-create-form";
import { SalvageRulesPanel } from "@/components/admin/salvage-rules-panel";
import { EmptyState } from "@/components/ui/empty-state";
import { PageHeader, Panel } from "@/components/ui/panel";
import { Pagination } from "@/components/ui/pagination";
import { RecordCell, RecordTable } from "@/components/ui/record-table";
import { StatusBadge } from "@/components/ui/status-badge";
import { adminApi } from "@/lib/api/server-api";
import type { SearchParams } from "@/lib/types/common";
import { formatAdminDate, param, queryString } from "@/lib/utils/format";
import { difficultyLabel, mapLabel, modeLabel } from "@/lib/utils/game-labels";
import { configurationLabel, configurationTabs, fixedMatchSource, salvageMap } from "@/lib/utils/match-configuration";

const path = "/admin/remote-fixed";
const levels = ["EASY", "NORMAL", "HARD"];

export default async function RemoteFixedPage({ searchParams }: { searchParams: Promise<SearchParams> }) {
  const raw = await searchParams;
  const selected = param(raw.version);
  const requestedTab = param(raw.tab);
  const tab = selected || requestedTab === "versions" ? "versions" : requestedTab === "defaults" ? "defaults" : "current";
  const mapId = param(raw.mapId);
  const isSalvage = mapId === salvageMap;
  const difficulty = isSalvage ? "" : param(raw.difficulty);
  const gameVersion = isSalvage ? "" : param(raw.gameVersion);
  const page = Math.min(100000, Math.max(1, parseInt(param(raw.page), 10) || 1));
  const includeArchived = param(raw.includeArchived) === "true" ? "true" : "";
  const creating = param(raw.create) === "1";
  const editVersion = param(raw.edit);
  const publishVersion = param(raw.publish);
  if (creating || editVersion || publishVersion) {
    const copyVersion = publishVersion || editVersion || param(raw.copy);
    const [gameplayFields, content, salvageDefaults, copy, unityDefaults, previewStatus] = await Promise.all([
      adminApi.remoteGameplayFields(), adminApi.matchContent(), adminApi.salvageDefaultRules(),
      copyVersion ? adminApi.remoteFixedVersion(copyVersion) : null, adminApi.unityBalanceDefaults(), adminApi.remoteFixedStatus(),
    ]);
    const draft = !publishVersion && editVersion ? copy : null;
    const publishing = publishVersion ? copy : null;
    const blocked = draft && (draft.isActive || draft.hasBeenActivated || draft.isArchived);
    const salvageRules = copy?.mapId === salvageMap ? JSON.parse(copy.snapshotJson) : salvageDefaults;
    const scope = { mapId: copy?.mapId ?? mapId, difficulty: copy?.difficulty ?? difficulty, gameVersion };
    return <>
      <Link href={path + queryString({ tab: "versions", ...scope, includeArchived })} className="admin-link mb-4 inline-block text-sm">← Phiên bản cấu hình</Link>
      <PageHeader title={publishVersion ? "Chỉnh cấu hình đang áp dụng" : editVersion ? "Sửa bản nháp" : "Tạo cấu hình trận"} />
      <Panel>{publishVersion && !publishing?.isActive ? <p role="alert">Bản đang áp dụng đã thay đổi. Hãy mở lại cấu hình từ danh sách.</p>
        : blocked ? <p role="alert">Chỉ có thể sửa bản nháp chưa từng áp dụng.</p>
        : <RemoteFixedCreateForm key={copyVersion} gameplayFields={gameplayFields} content={content} salvageDefaults={salvageRules}
          initialScope={scope} enabled={previewStatus.remoteFixedEnabled} unityDefaults={unityDefaults} copySnapshot={copy?.snapshotJson}
          draft={draft ?? undefined} publishing={publishing ?? undefined} />}</Panel>
    </>;
  }

  const [status, content] = await Promise.all([adminApi.remoteFixedStatus(), adminApi.matchContent()]);
  const entries = content.entries.filter(entry => status.supportedMaps.includes(entry.map));
  const selectedMap = tab === "defaults" ? (mapId || entries[0]?.map || salvageMap) : mapId;
  const visibility = { mapId, difficulty, includeArchived };
  const versionHref = (version: string) => `${path}/${encodeURIComponent(version)}${queryString({ includeArchived, page: page > 1 ? page : undefined, fromMap: mapId || undefined, fromDifficulty: difficulty || undefined, fromList: 1 })}`;
  const filters = <Panel className="mt-4">
    <form action={path} className="grid items-end gap-3 sm:grid-cols-2 xl:grid-cols-[minmax(12rem,1fr)_repeat(2,minmax(8rem,1fr))_auto]">
      {tab !== "current" && <input type="hidden" name="tab" value={tab} />}
      <label className="admin-field">Bản đồ và chế độ
        <select className="input" name="mapId" defaultValue={selectedMap}>
          {tab !== "defaults" && <option value="">{tab === "versions" ? "Khám phá và Thanh trừng" : "Tất cả bản đồ"}</option>}
          {["EXPEDITION", "PURGE"].map(mode => <optgroup key={mode} label={modeLabel(mode)}>
            {entries.filter(entry => entry.mode === mode).map(entry => <option key={entry.map} value={entry.map}>{mapLabel(entry.map)}</option>)}
          </optgroup>)}
          <optgroup label="Thu hồi"><option value={salvageMap}>Cơ sở nghiên cứu · Thu hồi</option></optgroup>
        </select>
      </label>
      {tab !== "defaults" && !isSalvage && <label className="admin-field">Độ khó
        <select className="input" name="difficulty" defaultValue={difficulty}>
          <option value="">Tất cả độ khó</option>
          {levels.map(level => <option key={level} value={level}>{difficultyLabel(level)}</option>)}
        </select>
      </label>}
      {tab !== "versions" && !isSalvage && <label className="admin-field">Phiên bản game
        <select className="input" name="gameVersion" defaultValue={gameVersion}>
          <option value="">{tab === "defaults" ? "Bản có dữ liệu mặc định" : "Chọn để đối chiếu"}</option>
          {gameVersion && !content.gameVersions.includes(gameVersion) && <option value={gameVersion}>{gameVersion} · Chưa hỗ trợ</option>}
          {content.gameVersions.map(build => <option key={build}>{build}</option>)}
        </select>
      </label>}
      {tab === "versions" && <label className="flex min-h-10 items-center gap-2 text-sm">
        <input name="includeArchived" type="checkbox" value="true" defaultChecked={!!includeArchived} /> Hiện bản đã ẩn
      </label>}
      <button className="button justify-self-start">{tab === "defaults" ? "Xem mặc định" : "Lọc cấu hình"}</button>
    </form>
  </Panel>;

  return <>
    <div className="flex flex-wrap items-start justify-between gap-3">
      <PageHeader title="Cấu hình trận" />
      <Link className="button" href={path + queryString({ mapId: tab === "defaults" ? selectedMap : mapId, difficulty, gameVersion, create: 1 })}>Tạo cấu hình</Link>
    </div>
    <nav aria-label="Mục cấu hình trận" className="operation-tabs">
      {configurationTabs.map(([key, label]) => <Link key={key} className="portal-nav-link text-sm"
        aria-current={tab === key ? "page" : undefined}
        href={path + queryString({ tab: key === "current" ? undefined : key, mapId,
          difficulty: key === "defaults" ? undefined : difficulty, gameVersion: key === "versions" ? undefined : gameVersion,
          includeArchived: key === "versions" ? includeArchived : undefined })}>{label}</Link>)}
    </nav>
    {filters}
    {tab === "versions" ? <>
      <VersionList {...visibility} page={page} versionHref={versionHref}
        mapModes={new Map(entries.map(entry => [entry.map, modeLabel(entry.mode)]))} />
      {isSalvage && selected && <SalvageRulesPanel version={selected} includeArchived={includeArchived} />}
    </> : tab === "defaults" ?
      <Panel className="mt-4"><DefaultsView mapId={selectedMap} gameVersion={gameVersion} /></Panel>
      : <CurrentView mapId={mapId} difficulty={difficulty} gameVersion={gameVersion} status={status} content={content} />}
  </>;
}

async function CurrentView({ mapId, difficulty, gameVersion, status, content }: {
  mapId: string; difficulty: string; gameVersion: string;
  status: Awaited<ReturnType<typeof adminApi.remoteFixedStatus>>;
  content: Awaited<ReturnType<typeof adminApi.matchContent>>;
}) {
  const showFixed = mapId !== salvageMap;
  const [fixed, salvage] = await Promise.all([
    showFixed ? adminApi.remoteFixedVersions(queryString({ mapId, difficulty, activeOnly: "true", pageSize: 100 })) : null,
    !showFixed || (!mapId && !difficulty) ? adminApi.remoteFixedVersions(`?mapId=${salvageMap}&activeOnly=true&pageSize=20`) : null,
  ]);
  const active = (fixed?.items ?? []).filter(item => item.protocolVersion === status.protocolVersion);
  const details = await Promise.all(active.map(item => adminApi.remoteFixedVersion(item.version)));
  const snapshots = new Map(details.map(item => [item.version, item.snapshotJson]));
  const activeByScope = new Map(active.map(item => [item.mapId + "/" + item.difficulty, item]));
  const rows = content.entries.filter(entry => showFixed && (!mapId || entry.map === mapId) && status.supportedMaps.includes(entry.map))
    .flatMap(entry => content.difficulties.filter(level => !difficulty || level === difficulty).map(level => ({
      map: entry.map, mode: modeLabel(entry.mode), level,
      active: activeByScope.get(entry.map + "/" + level),
    })));
  const salvageActive = salvage?.items.find(item => item.protocolVersion === "SALVAGE-1");
  if (salvage) rows.push({ map: salvageMap, mode: "Thu hồi", level: "", active: salvageActive });
  return <Panel className="mt-4">
    <h2 className="admin-section-title mb-2">Cấu hình hiện hành</h2>
    {showFixed && <p className="mb-4 text-sm">Nguồn Web cho Khám phá và Thanh trừng · <strong>{status.remoteFixedEnabled ? "Đang bật" : "Đang tắt"}</strong></p>}
    {rows.length === 0 ? <EmptyState title="Chưa có cấu hình phù hợp" /> :
      <RecordTable label="Cấu hình hiện hành" headings={["Bản đồ và chế độ", "Độ khó", "Trận mới dùng", "Bản đã chọn trên Web", "Thao tác"]}>
        {rows.map(({ map, mode, level, active }) => {
          const salvageMode = map === salvageMap;
          const scope = [salvageMode ? mapLabel("SciFi") : mapLabel(map), mode, level && difficultyLabel(level)].filter(Boolean).join(" · ");
          const snapshotJson = active ? snapshots.get(active.version) : undefined;
          const source = salvageMode ? {
            label: active ? "Dùng cấu hình Web" : "Mặc định trong game",
            detail: active ? "Game chưa hỗ trợ luật Thu hồi từ Web sẽ dùng mặc định." : undefined,
          } : fixedMatchSource({ enabled: status.remoteFixedEnabled, activeVersion: active?.version,
            snapshotJson, build: gameVersion, supportedBuilds: content.gameVersions });
          const build = configurationBuild(snapshotJson);
          const activeHref = active ? path + "/" + encodeURIComponent(active.version) : "";
          return <tr role="row" key={map + "/" + level}>
            <RecordCell label="Bản đồ và chế độ">
              <strong>{salvageMode ? mapLabel("SciFi") : mapLabel(map)}</strong>
              <p className="muted text-sm">{mode}</p>
            </RecordCell>
            <RecordCell label="Độ khó">{level ? difficultyLabel(level) : "Theo chuyến"}</RecordCell>
            <RecordCell label="Trận mới dùng">
              <span className="font-semibold">{source.label}</span>
              {source.detail && <p className="muted mt-1 text-xs">{source.detail}</p>}
              {map === "SciFi" && level === "NORMAL" && <Link className="admin-link mt-1 inline-block text-xs" href="/admin/adaptive">Có thể điều chỉnh độ khó tự động</Link>}
            </RecordCell>
            <RecordCell label="Bản đã chọn trên Web">
              <span className="break-words">{configurationLabel(active?.version)}</span>
            </RecordCell>
            <RecordCell label="Thao tác">
              {active ? <details>
                <summary className="admin-link cursor-pointer">Thao tác<span className="sr-only"> · {scope}</span></summary>
                <div className="mt-2 flex flex-col items-start gap-2">
                  <Link className="admin-link" href={activeHref}>Xem cấu hình</Link>
                  <Link className="admin-link" href={path + queryString({ publish: active.version })}>Chỉnh sửa</Link>
                  <RemoteFixedActivation version={active.version} activeVersion={active.version} scope={scope}
                    gameVersion={build} isActive activationBlocked={null} useDefault lifecycle={active} />
                </div>
              </details> : <Link className="admin-link" href={path + queryString({ tab: "defaults", mapId: map, gameVersion: salvageMode ? undefined : gameVersion })}>Xem mặc định</Link>}
            </RecordCell>
          </tr>;
        })}
      </RecordTable>}
    {showFixed && <details className="mt-4 text-sm">
      <summary className="muted cursor-pointer">Chi tiết kỹ thuật</summary>
      <p className="muted mt-2">Giao thức cấu hình · {status.protocolVersion}</p>
    </details>}
  </Panel>;
}

function configurationBuild(snapshotJson: string | undefined): string | undefined {
  try { return snapshotJson ? JSON.parse(snapshotJson)?.content?.gameVersion : undefined; }
  catch { return undefined; }
}

async function VersionList({ mapId, difficulty, includeArchived, page, versionHref, mapModes }: {
  mapId: string; difficulty: string; includeArchived: string; page: number;
  versionHref: (version: string) => string; mapModes: Map<string, string>;
}) {
  const filters = { mapId, difficulty, includeArchived };
  const result = await adminApi.remoteFixedVersions(queryString({ ...filters, page, pageSize: 20 }));
  return <Panel className="mt-4">
    <h2 className="admin-section-title mb-3">Phiên bản cấu hình</h2>
    {result.items.length === 0 ? <EmptyState title="Chưa có cấu hình phù hợp" /> :
      <RecordTable label="Phiên bản cấu hình" headings={["Cấu hình", "Phạm vi", "Trạng thái", "Ngày tạo"]}>
        {result.items.map(item => <tr role="row" key={item.version}>
          <RecordCell label="Cấu hình"><Link className="admin-link break-words" href={versionHref(item.version)}>{configurationLabel(item.version)}</Link></RecordCell>
          <RecordCell label="Phạm vi">{item.mapId === salvageMap ? "Cơ sở nghiên cứu · Thu hồi" : <>
            {mapLabel(item.mapId)}
            <p className="muted text-sm">{[mapModes.get(item.mapId), difficultyLabel(item.difficulty)].filter(Boolean).join(" · ")}</p>
          </>}</RecordCell>
          <RecordCell label="Trạng thái"><StatusBadge status={item.isActive ? "ACTIVE" : item.isArchived ? "ARCHIVED" : item.hasBeenActivated ? "RETIRED" : "DRAFT"}
            label={item.isActive ? "Đang kích hoạt" : undefined} /></RecordCell>
          <RecordCell label="Ngày tạo">{formatAdminDate(item.createdAtUtc)}</RecordCell>
        </tr>)}
      </RecordTable>}
    <Pagination page={result.page} totalPages={result.totalPages} pathname={path} params={{ tab: "versions", ...filters }} />
  </Panel>;
}

async function DefaultsView({ mapId, gameVersion }: { mapId: string; gameVersion: string }) {
  if (mapId === salvageMap) {
    const rules = await adminApi.salvageDefaultRules();
    return <>
      <h2 className="admin-section-title mb-4">Mặc định trong game · Thu hồi</h2>
      <SalvageRuleSummary rules={rules} />
    </>;
  }
  const defaults = await adminApi.unityBalanceDefaults();
  return <>
    <h2 className="admin-section-title mb-4">Mặc định trong game{(gameVersion || defaults.gameVersion) && ` · ${gameVersion || defaults.gameVersion}`}</h2>
    <FixedDefaults defaults={defaults} gameVersion={gameVersion} mapId={mapId} />
  </>;
}
