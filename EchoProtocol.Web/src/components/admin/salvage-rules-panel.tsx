import Link from "next/link";
import { notFound } from "next/navigation";
import { SalvageRuleSummary } from "@/components/admin/configuration-defaults";
import { RemoteFixedActivation } from "@/components/admin/remote-fixed-activation";
import { Panel } from "@/components/ui/panel";
import { adminApi } from "@/lib/api/server-api";
import type { SalvageRules } from "@/lib/types/admin";
import { queryString } from "@/lib/utils/format";
import { configurationLabel, salvageMap } from "@/lib/utils/match-configuration";

export async function SalvageRulesPanel({ version, includeArchived }: { version: string; includeArchived: string }) {
  const selected = await adminApi.remoteFixedVersion(version);
  if (selected.mapId !== salvageMap) notFound();

  let rules: SalvageRules | null = null;
  try { rules = JSON.parse(selected.snapshotJson); } catch { /* Keep version actions available. */ }
  const status = selected.isActive ? "Đang kích hoạt"
    : selected.isArchived ? "Đã ẩn" : selected.hasBeenActivated ? "Ngừng áp dụng" : "Bản nháp";
  return <Panel className="mt-4">
    <h2 className="admin-section-title break-words">Thông số {configurationLabel(selected.version)}</h2>
    <p className="muted mb-4 mt-1 text-sm">{status}</p>
    <div className="mb-5 flex flex-wrap items-start gap-3">
      {!selected.isActive && <Link className="button button-secondary" href={"/admin/remote-fixed" +
        queryString({ create: 1, mapId: salvageMap, copy: selected.version, includeArchived })}>Sao chép thành bản mới</Link>}
      <RemoteFixedActivation key={selected.version} version={selected.version} activeVersion={selected.activeVersion}
        isActive={selected.isActive} activationBlocked={rules ? null : "Không đọc được cấu hình này."}
        scope="Cơ sở nghiên cứu · Thu hồi" lifecycle={selected} />
    </div>
    {rules ? <SalvageRuleSummary rules={rules} /> : <p role="alert" className="text-rose-300">Không đọc được thông số cấu hình.</p>}
    <details className="mt-4 text-sm">
      <summary className="muted cursor-pointer">Chi tiết kỹ thuật</summary>
      <p className="muted mt-2 break-all">Mã cấu hình · {selected.version}</p>
      <pre className="mt-3 overflow-auto whitespace-pre-wrap break-all p-3 text-xs">{selected.snapshotJson}</pre>
      <p className="code mt-2 break-all">{selected.contentHash}</p>
    </details>
  </Panel>;
}
