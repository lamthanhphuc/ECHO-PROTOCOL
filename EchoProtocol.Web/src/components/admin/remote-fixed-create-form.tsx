"use client";

import { useId, useState } from "react";
import { useRouter } from "next/navigation";
import type { RemoteGameplayField } from "@/lib/types/profile-tuning";
import type { MatchContent } from "@/lib/types/operations";
import type { RemoteFixedVersion, SalvageRules, UnityBalanceDefaults } from "@/lib/types/admin";
import { FixedImpact } from "./fixed-impact";
import { SalvageRulesForm } from "./salvage-rules-form";
import { difficultyLabel, gameplayGroupLabel, gameplayLabel, mapLabel, minionAttackDamage, modeLabel, monsterLabel } from "@/lib/utils/game-labels";

import { salvageMap } from "@/lib/utils/match-configuration";

const initial = {
  maxHealth: 100, walkSpeed: 4, sprintSpeed: 7, maxStamina: 100,
  patrolSpeed: 3, chaseSpeed: 6, roamSpeed: 3, trackSpeed: 5,
};
const fields = [
  ["maxHealth", "Máu tối đa", 1, 500], ["walkSpeed", "Tốc độ đi (m/s)", .5, 15],
  ["sprintSpeed", "Tốc độ chạy (m/s)", .5, 25], ["maxStamina", "Thể lực tối đa", 1, 500],
  ["patrolSpeed", "Tốc độ tuần tra (m/s)", .5, 20], ["chaseSpeed", "Tốc độ truy đuổi (m/s)", .5, 25],
  ["roamSpeed", "Tốc độ đi tuần (m/s)", .5, 20], ["trackSpeed", "Tốc độ theo dấu (m/s)", .5, 25],
] as const;

export function RemoteFixedCreateForm({ gameplayFields, content, initialScope, copySnapshot, salvageDefaults, unityDefaults, draft, publishing, enabled }: {
  enabled: boolean;
  gameplayFields: RemoteGameplayField[]; content: MatchContent;
  initialScope?: { mapId: string; difficulty: string; gameVersion: string };
  copySnapshot?: string; salvageDefaults: SalvageRules; unityDefaults: UnityBalanceDefaults;
  draft?: RemoteFixedVersion; publishing?: RemoteFixedVersion;
}) {
  const router = useRouter();
  const formId = useId();
  const salvageFormId = `${formId}-salvage`;
  const [copy] = useState(() => {
    if (!copySnapshot) return null;
    try {
      return JSON.parse(copySnapshot) as {
        schemaVersion?: string;
        content?: { gameVersion: string };
        player?: Partial<typeof initial>;
        stalker?: Partial<typeof initial>;
        minion?: Partial<typeof initial>;
        gameplay?: { key: string; value: number }[];
      };
    } catch {
      return null;
    }
  });
  const source = publishing ?? draft;
  const legacyDraft = !!source && copy?.schemaVersion === "RFB-1";
  const initialBuild = copy?.content?.gameVersion || initialScope?.gameVersion || unityDefaults.gameVersion;
  const [version, setVersion] = useState(source?.version ?? "");
  const [isSalvage, setIsSalvage] = useState(initialScope?.mapId === salvageMap);
  const [variantIndex, setVariantIndex] = useState(Math.max(0, content.entries.findIndex((entry) => entry.map === initialScope?.mapId)));
  const variant = content.entries[variantIndex];
  const mapId = variant?.map;
  const [gameVersion, setGameVersion] = useState(initialBuild && content.gameVersions.includes(initialBuild)
    ? initialBuild : content.gameVersions[0] ?? "");
  const [difficulty, setDifficulty] = useState(initialScope?.difficulty && content.difficulties.includes(initialScope.difficulty)
    ? initialScope.difficulty : "NORMAL");
  function profileFor(map: string | undefined, level: string, build: string) {
    return unityDefaults.available && unityDefaults.gameVersion === build
      ? unityDefaults.profiles?.find((profile) => profile.mapId === map && profile.difficulty === level) : undefined;
  }
  function starterValues(map: string | undefined, level: string, build: string) {
    const profile = profileFor(map, level, build);
    return Object.fromEntries(fields.map(([key]) =>
      [key, copy?.player?.[key] ?? copy?.stalker?.[key] ?? copy?.minion?.[key] ?? profile?.[key] ?? initial[key]],
    )) as typeof initial;
  }
  const [values, setValues] = useState(() => starterValues(mapId, difficulty, gameVersion));
  const defaultProfile = copy ? undefined : profileFor(mapId, difficulty, gameVersion);
  const defaultFields = fields.filter(([key]) => Number.isFinite(defaultProfile?.[key])).length;
  const [overrides, setOverrides] = useState<Record<string, string>>(() => Object.fromEntries((copy?.gameplay ?? []).map(({ key, value }) => [key, String(value)])));
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  const visibleFields = gameplayFields.filter((field) => !field.map || field.map === mapId);
  const terminalSeconds = Number(overrides.terminalHoldSeconds?.trim() || 60);
  const minimumRelaySeconds = terminalSeconds + 15;
  const relayError = mapId === "SciFi" &&
    Number(overrides.relayRepairWindowSeconds?.trim() || 300) < minimumRelaySeconds
    ? `Với terminal ${terminalSeconds} giây, thời hạn Relay phải ít nhất ${minimumRelaySeconds} giây.`
    : "";

  const gameplay = visibleFields.filter((field) => overrides[field.key]?.trim()).map((field) =>
    ({ key: field.key, value: Number(overrides[field.key]) }));

  async function submit(event: React.FormEvent) {
    event.preventDefault(); setMessage("");
    if (!variant || (!legacyDraft && !content.gameVersions.includes(gameVersion)) || !content.difficulties.includes(difficulty))
      return setMessage("Hãy chọn bản đồ và bản game tương thích.");
    if (Object.values(values).some((value) => !Number.isFinite(value))) return setMessage("Mọi thông số phải là số hợp lệ.");
    if (values.sprintSpeed < values.walkSpeed) return setMessage("Tốc độ chạy phải lớn hơn hoặc bằng tốc độ đi.");
    if (values.chaseSpeed < values.patrolSpeed) return setMessage("Tốc độ truy đuổi phải lớn hơn hoặc bằng tốc độ tuần tra.");
    if (!legacyDraft && relayError) return setMessage(relayError);
    const snapshotJson = JSON.stringify({
      schemaVersion: legacyDraft ? "RFB-1" : "RFB-2",
      player: { maxHealth: values.maxHealth, walkSpeed: values.walkSpeed, sprintSpeed: values.sprintSpeed, maxStamina: values.maxStamina },
      stalker: { patrolSpeed: values.patrolSpeed, chaseSpeed: values.chaseSpeed },
      minion: { roamSpeed: values.roamSpeed, trackSpeed: values.trackSpeed, attackDamage: minionAttackDamage },
      ...(legacyDraft ? {} : { gameplay, content: { gameVersion, mode: variant.mode, monster: variant.monster, route: variant.route } }),
    });
    setBusy(true);
    try {
      const url = "/api/bff/admin/remote-fixed/versions"
        + (source ? `/${encodeURIComponent(source.version)}/${publishing ? "publish" : "edit"}` : "");
      const response = await fetch(url, {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify(source ? { expectedContentHash: source.contentHash, snapshotJson } : { version, mapId, difficulty, snapshotJson }),
      });
      const payload = await response.json();
      if (!response.ok || !payload.success) {
        setMessage(response.status === 409 ? "Mã cấu hình đã tồn tại hoặc bản đang sửa đã thay đổi." : "Không lưu được cấu hình. Hãy kiểm tra các thông số.");
        return;
      }
      router.push(`/admin/remote-fixed/${encodeURIComponent(payload.data.version)}`);
      router.refresh();
    } catch { setMessage("Không lưu được cấu hình. Hãy thử lại."); }
    finally { setBusy(false); }
  }

  return <div className="grid gap-5">
    {publishing && <p className="muted text-sm">Áp dụng cho trận mới chưa khóa cấu hình.</p>}
    {!copy && !isSalvage && defaultFields < fields.length &&
      <p className="muted text-sm">{defaultFields > 0
        ? "Một số thông số chưa có dữ liệu mặc định. Hãy kiểm tra các giá trị gợi ý."
        : "Chưa có dữ liệu mặc định cho phạm vi này. Hãy kiểm tra các giá trị gợi ý."}</p>}
    <div className="grid gap-3 md:grid-cols-3">
      {!publishing && <label className="admin-field">Mã cấu hình<input className="input" name="version" form={isSalvage ? salvageFormId : formId}
        required readOnly={!!source} maxLength={80} pattern="[A-Za-z0-9][A-Za-z0-9._\-]*" value={version} onChange={(e) => setVersion(e.target.value)} /></label>}
      <label className="admin-field">Bản đồ<select className="input" disabled={!!source} value={isSalvage ? salvageMap : variantIndex}
        onChange={(e) => {
          const next = e.target.value;
          setIsSalvage(next === salvageMap);
          if (next !== salvageMap && Number(next) !== variantIndex) {
            setVariantIndex(Number(next));
            setOverrides({});
            if (!copy) setValues(starterValues(content.entries[Number(next)]?.map, difficulty, gameVersion));
          }
        }}>
        {content.entries.map((entry, index) => <option key={entry.map} value={index}>{mapLabel(entry.map)} · {modeLabel(entry.mode)}</option>)}
        <option value={salvageMap}>Cơ sở nghiên cứu · Thu hồi</option>
      </select></label>
      {!isSalvage && <label className="admin-field">Độ khó<select className="input" disabled={isSalvage || !!source} value={isSalvage ? "NORMAL" : difficulty} onChange={(e) => {
        setDifficulty(e.target.value);
        if (!copy) setValues(starterValues(mapId, e.target.value, gameVersion));
      }}>
        {content.difficulties.map((level) => <option key={level} value={level}>{difficultyLabel(level)}</option>)}
      </select></label>}
      {!isSalvage && !legacyDraft && <label className="admin-field">Phiên bản game tương thích<select form={formId} required className="input" value={gameVersion} onChange={(e) => {
        setGameVersion(e.target.value);
        if (!copy) setValues(starterValues(mapId, difficulty, e.target.value));
      }}>
        {content.gameVersions.map((build) => <option key={build}>{build}</option>)}
      </select></label>}
    </div>
    <div hidden={!isSalvage}>
      <SalvageRulesForm initial={salvageDefaults} formId={salvageFormId}
        draft={draft?.mapId === salvageMap ? draft : undefined} publishing={publishing?.mapId === salvageMap ? publishing : undefined} />
    </div>
    <form id={formId} onSubmit={submit} className={isSalvage ? "hidden" : "grid gap-5"} onInvalidCapture={(event) => {
      const section = event.target instanceof HTMLElement ? event.target.closest("details") : null;
      if (section) section.open = true;
    }}>
    {variant?.monster && <p className="muted text-sm">Quái chính · {monsterLabel(variant.monster)}</p>}
    {[{ title: "Người chơi", start: 0, end: 4 }, { title: "Kẻ săn đuổi", start: 4, end: 6 }, { title: "Quái phụ", start: 6, end: 8 }].map((group) =>
      <fieldset key={group.title} className="rounded border border-[var(--line)] p-4"><legend className="px-2 font-semibold">{group.title}</legend><div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-3">
        {fields.slice(group.start, group.end).map(([key, label, min, max]) => <label className="admin-field" key={key}>{label}<input className="input" type="number" required step="any" min={min} max={max} value={values[key]} onChange={(e) => setValues({ ...values, [key]: e.target.valueAsNumber })} /></label>)}
      </div>{group.start === 6 && <p className="muted mt-3 text-sm">Sát thương quái phụ cố định {minionAttackDamage} HP mỗi đòn.</p>}</fieldset>)}
    {!legacyDraft && <details className="rounded border border-[var(--line)] p-4">
      <summary className="cursor-pointer font-semibold">Thông số nâng cao</summary>
      <p className="muted my-3 text-sm">Ô trống dùng mặc định trong game.</p>
      {[...new Set(visibleFields.map((field) => field.group))].map((group) => <fieldset key={group} className="mt-3 rounded border border-[var(--line)] p-3">
        <legend className="px-2">{gameplayGroupLabel(group)}</legend>
        <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-3">
          {visibleFields.filter((field) => field.group === group).map((field) => <label className="admin-field" key={field.key}>{gameplayLabel(field.label)}
            <input className="input" type="number" min={field.min} max={field.max} step={field.integral ? 1 : "any"}
              aria-invalid={field.key === "relayRepairWindowSeconds" && !!relayError}
              aria-describedby={field.key === "relayRepairWindowSeconds" && relayError ? "relay-window-error" : undefined}
              value={overrides[field.key] ?? ""}
              onChange={(e) => setOverrides({ ...overrides, [field.key]: e.target.value })} />
            <span className="muted text-xs">Khoảng cho phép {field.min}–{field.max}{field.integral ? " · Số nguyên" : ""}</span>
            {field.key === "relayRepairWindowSeconds" && relayError &&
              <span id="relay-window-error" role="alert" className="text-sm text-rose-300">{relayError}</span>}
          </label>)}
        </div>
      </fieldset>)}
    </details>}
    {mapId && <FixedImpact mapId={mapId} difficulty={difficulty} build={legacyDraft ? undefined : gameVersion}
      defaults={unityDefaults} enabled={enabled} fields={[
        ...fields.map(([key, label]) => ({ key, label, value: values[key] })),
        ...(!legacyDraft ? gameplay.map(item => ({ ...item,
          label: gameplayLabel(visibleFields.find(field => field.key === item.key)?.label ?? item.key) })) : []),
      ]} />}
    <div><button className="button" disabled={busy || (!legacyDraft && !!relayError)}>{busy ? "Đang lưu…" : publishing ? "Lưu và áp dụng cho trận mới" : draft ? "Lưu thay đổi" : "Tạo cấu hình"}</button>{message && <p role="status" className="mt-3 text-sm">{message}</p>}</div>
    </form>
  </div>;
}
