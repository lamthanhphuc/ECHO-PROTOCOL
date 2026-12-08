import Link from "next/link";
import { notFound } from "next/navigation";
import { RemoteFixedActivation } from "@/components/admin/remote-fixed-activation";
import { SalvageRulesForm } from "@/components/admin/salvage-rules-form";
import { Panel } from "@/components/ui/panel";
import { adminApi } from "@/lib/api/server-api";
import type { SalvageRules } from "@/lib/types/admin";
import type { SearchParams } from "@/lib/types/common";
import { param } from "@/lib/utils/format";

const path = "/admin/remote-fixed?mapId=Salvage_SciFi";

export async function SalvageRulesPanel({ query }: { query: SearchParams }) {
  const version = param(query.version);
  const page = Math.max(1, Math.floor(Number(param(query.page))) || 1);
  const archived = param(query.includeArchived) === "true" ? "&includeArchived=true" : "";
  const scope = "mapId=Salvage_SciFi&pageSize=20";
  const [defaults, versions, active, selected] = await Promise.all([
    adminApi.salvageDefaultRules(),
    adminApi.remoteFixedVersions(`?${scope}&page=${page}${archived}`),
    adminApi.remoteFixedVersions(`?${scope}&activeOnly=true`),
    version ? adminApi.remoteFixedVersion(version) : null,
  ]);
  if (selected && selected.mapId !== "Salvage_SciFi") notFound();
  const activeVersion = active.items[0]?.version ?? null;
  const initial = selected ?? (activeVersion ? await adminApi.remoteFixedVersion(activeVersion) : null);
  const rules: SalvageRules = initial ? JSON.parse(initial.snapshotJson) : defaults;
  return <>
    <div className="grid gap-4 lg:grid-cols-[minmax(0,2fr)_minmax(0,1fr)]">
      <Panel><SalvageRulesForm key={initial?.version ?? "default"} initial={rules} /></Panel>
      <div className="grid content-start gap-4">
        <Panel>
          <h2 className="mb-3 font-semibold">Đang áp dụng cho chuyến mới</h2>
          <p className="mb-3">{activeVersion ?? "Mặc định trong game"}</p>
          {initial && <RemoteFixedActivation key={initial.version} version={initial.version}
            activeVersion={activeVersion} isActive={initial.version === activeVersion}
            activationBlocked={initial.isArchived ? "Cấu hình đã lưu trữ." : null}
            scope="Thu hồi · Cơ sở nghiên cứu" lifecycle={initial} useDefault />}
        </Panel>
        <Panel>
          <h2 className="mb-3 font-semibold">Các phiên bản đã lưu</h2>
          {versions.items.length === 0 && <p className="muted text-sm">Chưa có phiên bản riêng.</p>}
          <ul className="space-y-2">
            {versions.items.map(item => <li key={item.version}>
              <Link className="underline" href={`${path}&version=${encodeURIComponent(item.version)}&page=${page}${archived}`}>
                {item.version}
              </Link>
              {item.isActive && <span className="muted text-sm"> · Đang áp dụng</span>}
              {item.isArchived && <span className="muted text-sm"> · Đã lưu trữ</span>}
            </li>)}
          </ul>
          <div className="mt-3 flex gap-4">
            {page > 1 && <Link className="underline" href={`${path}&page=${page - 1}${archived}`}>Trang trước</Link>}
            {page < versions.totalPages && <Link className="underline" href={`${path}&page=${page + 1}${archived}`}>Trang sau</Link>}
          </div>
        </Panel>
      </div>
    </div>
  </>;
}
