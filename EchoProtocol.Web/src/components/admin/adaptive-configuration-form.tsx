"use client";

import { useAdminConfirmation } from "./confirm-admin-action";

import { useRouter } from "next/navigation";
import Link from "next/link";
import { formatAdminDate, formatNumber } from "@/lib/utils/format";
import { useState } from "react";
import { Panel } from "@/components/ui/panel";
import { adaptiveParameterLabels, adaptiveReasons } from "@/lib/types/adaptive";
import type { AdaptiveAdminData, AdaptiveConfigRef, AdaptiveConfiguration, AdaptivePreview } from "@/lib/types/adaptive";

const preMatchFields = [
  ["survivalLow", "Ngưỡng sinh tồn thấp", 0.01, 99.99, .01],
  ["survivalHigh", "Ngưỡng sinh tồn cao", 0.01, 99.99, .01],
  ["noiseLow", "Ngưỡng tiếng ồn thấp", 0.01, 99.99, .01],
  ["noiseHigh", "Ngưỡng tiếng ồn cao", 0.01, 99.99, .01],
  ["minimumSurvivalSamples", "Mẫu sinh tồn tối thiểu / người", 1, 1000, 1],
  ["minimumNoiseSamples", "Mẫu tiếng ồn tối thiểu / người", 1, 1000, 1],
] as const;

const scenarioFields = [["fixed", "Cấu hình dự phòng"], ["relief", "Cấu hình giảm áp lực"], ["increase", "Cấu hình tăng áp lực"]] as const;

const pilotFields = [
  ["observationSeconds", "Quan sát tối thiểu (giây)", 30, 115, 1],
  ["windowSeconds", "Khoảng thời gian tính áp lực (giây)", 35, 120, 1],
  ["evidenceMaxAgeSeconds", "Độ trễ dữ liệu tối đa (giây)", 5, 10, 1],
  ["reliefThreshold", "Ngưỡng giảm áp lực", .45, .65, .01],
  ["increasePressureCeiling", "Trần áp lực để được tăng", .10, .25, .01],
  ["downRecoverySeconds", "Bảo vệ sau khi gục hoặc được cứu (giây)", 20, 60, 1],
  ["reliefCooldownSeconds", "Giữ mức trước khi giảm tiếp (giây)", 90, 600, 1],
  ["increaseCooldownSeconds", "Giữ mức trước khi tăng tiếp (giây)", 180, 900, 1],
  ["ordinarySupportQuota", "Số lượt hỗ trợ thường tối đa", 0, 2, 1],
  ["emergencySupportQuota", "Số lượt hỗ trợ khẩn cấp tối đa", 0, 1, 1],
  ["supportCooldownSeconds", "Thời gian chờ hỗ trợ tiếp (giây)", 90, 600, 1],
  ["tierDwellSeconds", "Thời gian chờ hạ mức áp lực (giây)", 12, 30, 1],
  ["protectionSeconds", "Bảo vệ trong tủ (giây)", 10, 15, 1],
  ["protectionCooldownSeconds", "Thời gian chờ bảo vệ lại trong tủ (giây)", 120, 300, 1],
  ["protectionQuota", "Số lượt bảo vệ trong tủ tối đa mỗi người", 0, 2, 1],
] as const;

const safetyLabels: Record<string, string> = {
  tierHysteresis: "Khoảng chênh để đổi mức áp lực",
  protectionGraceSeconds: "Bảo vệ khi ra tủ (giây)",
  seekRecoverySeconds: "Phục hồi trước khi Stalker tìm lại (giây)",
  ambushCooldownSeconds: "Thời gian chờ phục kích tủ lần nữa (giây)",
  sharedSpecialSeparationSeconds: "Khoảng cách giữa các chiêu đặc biệt (giây)",
};

const sample = { survival: 25 as number | null, noise: 50 as number | null, survivalSamples: 3, noiseSamples: 3 };
const sampleFields = [["survival", "Sinh tồn"], ["noise", "Tiếng ồn"],
  ["survivalSamples", "Mẫu sinh tồn"], ["noiseSamples", "Mẫu tiếng ồn"]] as const;

const relativeFields: Record<string, { min: number; max: number; baseline: number; neutral: number; adverse: number; unit: string }> = {
  DetectionAcquireSeconds: { min: .25, max: 8, baseline: 1.25, neutral: 1.25, adverse: -1, unit: "giây" },
  PostChaseCooldownSeconds: { min: 12, max: 28, baseline: 18, neutral: 18, adverse: -1, unit: "giây" },
  HearingMultiplier: { min: .25, max: 2, baseline: 1, neutral: 1, adverse: 1, unit: "" },
  SearchSeconds: { min: .25, max: 30, baseline: 2.25, neutral: 2.25, adverse: 1, unit: "giây" },
  ChaseSpeed: { min: .5, max: 25, baseline: 10, neutral: 7.5, adverse: 1, unit: "m/s" },
  SpecialCooldownSeconds: { min: 30, max: 900, baseline: 420, neutral: 420, adverse: -1, unit: "giây" },
  Zone1MinionCap: { min: 0, max: 3, baseline: 3, neutral: 1, adverse: 1, unit: "quái phụ" },
  Zone2MinionCap: { min: 0, max: 5, baseline: 5, neutral: 2, adverse: 1, unit: "quái phụ" },
  Zone3AdaptiveMinionCap: { min: 0, max: 4, baseline: 0, neutral: 0, adverse: 1, unit: "quái phụ" },
};
const contextualRules: Record<string, string> = {
  OptionalToolBudget: "Điều chỉnh một suất tùy chọn quanh phân bổ đã khóa. Hệ thống xét từ Khu vực 3 về Khu vực 1 và giữ nguyên nếu khu vực được chọn đã phát vật phẩm hoặc thiếu điểm đặt.",
  ResourceGrade: "Thay đổi cấp bố trí cho vật phẩm chưa phát. Mỗi lần đổi một nấc và cần dữ liệu nhu cầu hoặc lịch sử sử dụng phù hợp.",
  CabinetAmbushEnabled: "Cho phép hoặc khóa phục kích tủ trong Khu vực 1 và 2. Game vẫn kiểm tra dữ liệu, khoảng cách, thời gian chờ và giới hạn áp lực trước khi phục kích.",
};

function optionKey(reference: AdaptiveConfigRef | null) {
  return reference ? JSON.stringify([reference.id, reference.version]) : "";
}

function scenarioOptionLabel(option: AdaptiveAdminData["options"][number]) {
  return [
    option.source === "Fixed" ? (option.isFixedFallback ? "Dự phòng mặc định" : "Cố định") : "Điều chỉnh",
    Number.isFinite(option.chaseSpeed) && `${formatNumber(option.chaseSpeed)} m/s`,
    Number.isFinite(option.supportItemBudget) && `${formatNumber(option.supportItemBudget)} suất hỗ trợ`,
  ].filter(Boolean).join(" · ");
}

export function AdaptiveConfigurationForm({ data, compatibility }: { data: AdaptiveAdminData; compatibility: string }) {
  const router = useRouter();
  const { confirm, confirmation } = useAdminConfirmation();
  const [configuration, setConfiguration] = useState(data.configuration);
  const [players, setPlayers] = useState([{ ...sample }]);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  const [preview, setPreview] = useState<AdaptivePreview | null>(null);
  const [relativeKey, setRelativeKey] = useState("ChaseSpeed");
  const [relativeBasis, setRelativeBasis] = useState(10);
  const [patrolBasis, setPatrolBasis] = useState(6.5);
  const [relativeCurrent, setRelativeCurrent] = useState(9);
  const [optionalZones, setOptionalZones] = useState([false, false, false]);
  const [spawnedZones, setSpawnedZones] = useState([true, false, false]);
  const field = relativeFields[relativeKey];
  const speed = relativeKey === "ChaseSpeed";
  const min = speed ? patrolBasis : field?.min ?? 0;
  const validPreview = field && [relativeBasis, relativeCurrent, min].every(Number.isFinite) &&
    relativeBasis >= min && relativeBasis <= field.max && relativeCurrent >= min && relativeCurrent <= field.max &&
    (!speed || patrolBasis >= .5 && patrolBasis <= 20) &&
    (!relativeKey.startsWith("Zone") || Number.isInteger(relativeBasis) && Number.isInteger(relativeCurrent));
  const currentPublication = data.history?.find(entry => entry.version === data.version);
  const fixed = data.options.find((option) => optionKey(option) === optionKey(configuration.fixed));
  const namesByKey = new Map(data.options.map(option => [optionKey(option), scenarioOptionLabel(option)]));
  const nameCounts = new Map<string, number>();
  for (const name of namesByKey.values()) nameCounts.set(name, (nameCounts.get(name) ?? 0) + 1);
  const nameOccurrences = new Map<string, number>();
  for (const [key, name] of namesByKey) {
    if ((nameCounts.get(name) ?? 0) < 2) continue;
    const occurrence = (nameOccurrences.get(name) ?? 0) + 1;
    nameOccurrences.set(name, occurrence);
    namesByKey.set(key, `${name} · Bản ${occurrence}`);
  }

  function update(next: AdaptiveConfiguration) {
    setConfiguration(next);
    setPreview(null);
  }

  function loadSample(kind: "complete" | "missing" | "hold") {
    const counts = {
      survivalSamples: configuration.minimumSurvivalSamples,
      noiseSamples: configuration.minimumNoiseSamples,
    };
    setPlayers([kind === "missing"
      ? { survival: null, noise: null, survivalSamples: 0, noiseSamples: 0 }
      : { ...counts, survival: kind === "hold" ? configuration.survivalLow : 100, noise: 100 }]);
    setPreview(null);
    setMessage("");
  }

  async function submit(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const submitter = (event.nativeEvent as SubmitEvent).submitter;
    const publish = submitter?.getAttribute("value") === "publish";
    if (publish && !preview) return;
    if (publish && !await confirm("Áp dụng quy tắc độ khó", "Bản game " + compatibility, "Các trận mới dùng bản game này sẽ nhận quy tắc vừa duyệt.")) return;
    setBusy(true);
    setMessage("");
    setPreview(null);
    try {
      const response = await fetch(publish ? "/api/bff/admin/adaptive" : "/api/bff/admin/adaptive/preview", {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ compatibility, configuration, ...(publish ? { expectedVersion: data.version, previewFingerprint: preview?.previewFingerprint } : { players }) }),
      });
      const payload = await response.json();
      if (!response.ok || !payload.success) throw new Error(payload.message || "Không lưu được kết quả.");
      if (publish) {
        setMessage("Đã xuất bản quy tắc cho trận mới.");
        router.refresh();
      }
      else setPreview(payload.data);
    } catch (error) {
      const reason = error instanceof Error ? error.message : "";
      setMessage(reason === "ADAPTIVE_PREVIEW_REQUIRED"
        ? "Cấu hình hoặc phiên bản đã thay đổi. Hãy tải lại trang và chạy thử lại."
        : reason === "ADAPTIVE_CONFIGURATION_STALE"
          ? "Có phiên bản mới hơn. Hãy tải lại trang trước khi xuất bản."
          : adaptiveReasons[reason] ?? "Chưa thể xử lý quy tắc. Hãy kiểm tra thông số và thử lại.");
    } finally {
      setBusy(false);
    }
  }

  function options(field: "fixed" | "relief" | "increase") {
    if (field === "fixed") return data.options.filter((option) => option.source === "Fixed");
    if (!fixed) return [];
    return data.options.filter((option) => option.source === "Adaptive" && option.fallbackConfigId === fixed.id &&
      option.fallbackConfigVersion === fixed.version && (field === "relief"
        ? option.supportItemBudget === fixed.supportItemBudget + 1 && option.chaseSpeed === fixed.chaseSpeed
        : option.supportItemBudget === fixed.supportItemBudget &&
          (fixed.chaseSpeed === 9 && option.chaseSpeed === 10 || fixed.chaseSpeed === 7.5 && option.chaseSpeed === 8)));
  }

  return <form className="grid gap-4" onSubmit={submit} onInvalidCapture={(event) => {
    let section = (event.target as HTMLElement).closest("details");
    while (section) {
      section.open = true;
      section = section.parentElement?.closest("details") ?? null;
    }
  }}>
    <Panel>
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div>
          <h2 className="font-semibold">Quy tắc cho trận mới</h2>
          <p className="muted mt-1 text-sm">Cơ sở nghiên cứu · Khám phá · Thường · Bản game {compatibility}</p>
        </div>
        <p className="text-sm">{currentPublication ? "Lần xuất bản " + currentPublication.revision
          : data.version ? "Đã xuất bản" : "Quy tắc mặc định"}</p>
      </div>
      <p className="muted mt-3 text-sm">Trước trận · {data.configuration.enabled ? "Đang bật" : "Đang tắt"}
        {" · "}Cho phép điều chỉnh giữa trận · {data.pilotEnabled ? "Có" : "Không"}</p>
      {data.publishedAtUtc && <p className="muted mt-1 text-xs">Xuất bản lúc {formatAdminDate(data.publishedAtUtc)}</p>}
      {data.version && <details className="muted mt-2 text-xs"><summary>Chi tiết kỹ thuật</summary><p>Mã phiên bản · <code className="code break-all">{data.version}</code></p></details>}
    </Panel>
    <nav aria-label="Mục điều chỉnh độ khó" className="flex flex-wrap gap-2 rounded-lg border border-[var(--line)] bg-white/5 p-2">
      {[["adaptive-before", "Trước trận"], ["adaptive-during", "Giữa trận"], ["adaptive-safety", "Giới hạn"],
        ["adaptive-sample", "Chạy thử"], ["adaptive-history", "Lịch sử"]].map(([id, label]) => <a key={id} className="portal-nav-link text-sm"
        href={"#" + id} onClick={() => { const panel = document.getElementById(id); if (panel instanceof HTMLDetailsElement) panel.open = true; }}>
        {label}
      </a>)}
    </nav>
    <details id="adaptive-before" className="panel rounded-lg p-4 sm:p-5"><summary className="admin-section-title">Quy tắc trước trận</summary><div className="mt-3">
      <fieldset disabled={busy} className="grid gap-4">
        <label className="flex items-center gap-2"><input type="checkbox" checked={configuration.enabled} onChange={(e) => update({ ...configuration, enabled: e.target.checked })} /> Bật điều chỉnh trước trận</label>
        <label className="flex items-center gap-2"><input type="checkbox" checked={configuration.requireFullRoster} onChange={(e) => update({ ...configuration, requireFullRoster: e.target.checked })} /> Yêu cầu hồ sơ đủ điều kiện của toàn đội</label>
        <p className="muted text-sm">Khi thiếu hồ sơ, chỉ được xét giảm áp lực nếu tắt yêu cầu đủ đội. Tăng áp lực luôn cần đủ đội.</p>
        <div className="grid gap-3 sm:grid-cols-2 xl:grid-cols-3">
          {preMatchFields.map(([key, label, min, max, step]) => <label className="admin-field" key={key}>{label}
            <input className="input" type="number" required min={min} max={max} step={step} value={configuration[key]}
              onChange={(e) => update({ ...configuration, [key]: e.target.valueAsNumber })} />
          </label>)}
        </div>
        <div className="grid gap-3 sm:grid-cols-3">
          {scenarioFields.map(([field, label]) =>
            <label className="admin-field" key={field}>{label}
              <select className="input" required={field === "fixed"} value={optionKey(configuration[field])} onChange={(e) => {
                const selected = data.options.find((option) => optionKey(option) === e.target.value);
                const reference = selected ? { id: selected.id, version: selected.version } : null;
                update(field === "fixed" ? { ...configuration, fixed: reference, relief: null, increase: null }
                  : { ...configuration, [field]: reference });
              }}>
                <option value="">{field === "fixed" ? "Chọn cấu hình đã duyệt" : "Dùng cấu hình cố định"}</option>
                {options(field).map((option) => <option key={optionKey(option)} value={optionKey(option)}>{namesByKey.get(optionKey(option))}</option>)}
              </select>
            </label>)}
        </div>
        {scenarioFields.some(([field]) => configuration[field]) && <details className="muted text-xs">
          <summary>Chi tiết kỹ thuật</summary>
          <ul className="mt-2 space-y-1">
            {scenarioFields.map(([field, label]) => {
              const reference = configuration[field];
              return reference ? <li key={field}>{label} · <code className="break-all">{reference.id} · {reference.version}</code></li> : null;
            })}
          </ul>
        </details>}
      </fieldset>
    </div></details>
    <details id="adaptive-during" className="panel rounded-lg p-4 sm:p-5"><summary className="admin-section-title">Quy tắc giữa trận</summary><div className="mt-3">
      <p className="muted mb-2 text-sm">Máy chủ {data.pilotEnabled ? "cho phép" : "chưa cho phép"} điều chỉnh trong trận.</p>
      <div className="mb-4 text-sm">
        <label className="flex items-center gap-2 font-medium">
          <input type="checkbox" disabled={busy} checked={configuration.pilot.allowGodMode ?? false} aria-describedby="adaptive-god-mode-help"
            onChange={(e) => update({ ...configuration, pilot: { ...configuration.pilot, allowGodMode: e.target.checked } })} />
          Cho phép AI điều chỉnh khi bật God Mode
        </label>
        <p id="adaptive-god-mode-help" className="muted mt-1">Sau khi bật và xuất bản, mọi người chơi trong trận Khám phá ở Cơ sở nghiên cứu, độ khó Thường, có bật AI điều chỉnh độ khó đều có thể dùng God Mode. Trận vẫn ghi nhận phần thưởng và tiến trình. AI vẫn kiểm tra dữ liệu trận đấu và tuân theo giới hạn an toàn.</p>
      </div>
      <div className="mb-4 space-y-3 rounded border border-[var(--line)] p-3 text-sm">
        <h3 className="font-medium">Xem thử điều chỉnh · Cơ sở nghiên cứu / Thường</h3>
        <p className="muted">Mức điều chỉnh được tính từ giá trị đầu trận. Nếu AI giữ nguyên, trận tiếp tục dùng giá trị đang áp dụng.</p>
        <label className="admin-field">Thông số
          <select className="input" value={relativeKey} onChange={(event) => {
            const key = event.target.value;
            const baseline = relativeFields[key]?.baseline ?? 0;
            setRelativeKey(key);
            setRelativeBasis(baseline);
            setRelativeCurrent(baseline);
          }}>
            {[...Object.keys(relativeFields), ...Object.keys(contextualRules)].map((key) =>
              <option key={key} value={key}>{adaptiveParameterLabels[key] ?? "Thông số khác"}</option>)}
          </select>
        </label>
        {field ? <>
          <div className="grid gap-3 sm:grid-cols-3">
            {speed && <label className="admin-field">Tốc độ tuần tra nền (m/s)<input className="input" type="number" step="any" value={Number.isNaN(patrolBasis) ? "" : patrolBasis} onChange={(e) => setPatrolBasis(e.target.valueAsNumber)} /></label>}
            <label className="admin-field">Giá trị nền {field.unit && `(${field.unit})`}<input className="input" type="number" step="any" value={Number.isNaN(relativeBasis) ? "" : relativeBasis} onChange={(e) => setRelativeBasis(e.target.valueAsNumber)} /></label>
            <label className="admin-field">Đang áp dụng {field.unit && `(${field.unit})`}<input className="input" type="number" step="any" value={Number.isNaN(relativeCurrent) ? "" : relativeCurrent} onChange={(e) => setRelativeCurrent(e.target.valueAsNumber)} /></label>
          </div>
          {validPreview ? <ul className="list-disc pl-5">{(data.catalog[relativeKey]?.tiers ?? []).map((tier) => {
            const direction = Math.sign(tier - field.neutral);
            const projected = direction === 0 ? relativeBasis : relativeKey.startsWith("Zone")
              ? relativeBasis + direction : Math.round(Math.fround(relativeBasis) * (1 + direction / 10) * 100) / 100;
            const reason = speed && direction !== 0 && !data.chaseSpeedAdminVerified ? "bản game chưa xác nhận mức thay đổi này" :
              !configuration.parameters[relativeKey]?.tiers.includes(tier) ? "nấc đang tắt" :
              projected < min || projected > field.max || direction !== 0 && projected === relativeBasis ? "chạm giới hạn an toàn" : "";
            const action = direction === 0 ? "Về nền" : direction === field.adverse ? "Tăng áp lực" : "Giảm áp lực";
            return <li key={tier}>{action} · {relativeBasis} → {projected} → <strong>{reason ? relativeCurrent : projected} {field.unit}</strong>{reason && ` · Giữ nguyên, ${reason}`}</li>;
          })}<li>Giữ nguyên → <strong>{relativeCurrent} {field.unit}</strong></li></ul>
            : <p className="muted">Nhập giá trị hợp lệ trong khoảng {min}–{field.max} {field.unit}.</p>}
        </> : <>
          <p className="muted">{contextualRules[relativeKey]}</p>
          {relativeKey === "OptionalToolBudget" && <>
            <div className="grid gap-2 sm:grid-cols-3">
              {optionalZones.map((optional, index) => <fieldset key={index} className="rounded border border-[var(--line)] p-2">
                <legend>Khu vực {index + 1}</legend>
                <label className="flex gap-2"><input type="checkbox" checked={optional} onChange={(e) =>
                  setOptionalZones((zones) => zones.map((value, zone) => zone === index ? e.target.checked : value))
                } />Có suất tùy chọn ở nền</label>
                <label className="flex gap-2"><input type="checkbox" checked={spawnedZones[index]} onChange={(e) =>
                  setSpawnedZones((zones) => zones.map((value, zone) => zone === index ? e.target.checked : value))
                } />Đã phát công cụ</label>
              </fieldset>)}
            </div>
            <ul className="list-disc pl-5">{([-1, 1] as const).map((step) => {
              const zone = optionalZones.lastIndexOf(step === -1);
              const action = step < 0 ? "Bớt một suất" : "Thêm một suất";
              return <li key={step}>{action} · {zone < 0 ? "Giữ nguyên, chạm giới hạn" :
                spawnedZones[zone] ? `Giữ nguyên, Khu vực ${zone + 1} đã phát công cụ` :
                `Khu vực ${zone + 1} có ${step < 0 ? 5 : 6} công cụ nếu vị trí và bằng chứng hợp lệ`}</li>;
            })}</ul>
          </>}
          {relativeKey === "ResourceGrade" && <p>Các cấp từ thấp đến cao: phòng phụ ưu tiên → bố trí nền → ưu tiên tuyến chính → bố trí hỗ trợ → hỗ trợ khẩn cấp.</p>}
          {relativeKey === "CabinetAmbushEnabled" && <p>Tắt → không tạo phục kích mới. Bật → đủ điều kiện để game xét phục kích khi điều kiện trong trận cho phép.</p>}
        </>}
      </div>
      <p className="muted mb-4 text-sm">Chọn các mức AI được phép dùng. Trạm tiếp sóng và xe hộ tống luôn dùng giá trị đầu trận.</p>
      <fieldset disabled={busy} className="grid gap-4 sm:grid-cols-2 xl:grid-cols-3">
        {Object.entries(data.catalog).map(([key, approved]) => {
          const value = configuration.parameters[key];
          const speedLocked = key === "ChaseSpeed" && !data.chaseSpeedAdminVerified;
          const setParameter = (next: typeof value) => update({ ...configuration, parameters: { ...configuration.parameters, [key]: next } });
          return <fieldset key={key} className="rounded border border-[var(--line)] px-3 pb-3">
            <legend className="px-1 text-sm font-medium">{adaptiveParameterLabels[key] ?? "Thông số khác"}</legend>
            <label className="admin-field">Giá trị gốc
              <select className="input" disabled={approved.baselineLocked} value={value.baseline}
                onChange={(e) => setParameter({ ...value, baseline: Number(e.target.value) })}>
                {value.tiers.filter((tier) =>
                  (key !== "Zone1MinionCap" && key !== "Zone2MinionCap") || tier <= approved.baseline
                ).map((tier) => <option key={tier} value={tier}>{tier}</option>)}
              </select>
            </label>
            <div className="mt-2 flex flex-wrap gap-3">
              {approved.tiers.map((tier) => <label className="flex items-center gap-1 text-sm" key={tier}>
                <input type="checkbox" checked={value.tiers.includes(tier)} disabled={speedLocked || tier === approved.baseline || tier === value.baseline}
                  onChange={(e) => setParameter({ ...value, tiers: approved.tiers.filter((item) =>
                    item === tier ? e.target.checked : value.tiers.includes(item)) })} /> {tier}
              </label>)}
            </div>
            {approved.baselineLocked && <p className="muted mt-2 text-xs">{speedLocked
              ? "Chờ xác nhận bản game đã dùng tốc độ truy đuổi được duyệt."
              : "Giá trị gốc do quy tắc khởi tạo hoặc bằng chứng trong trận quyết định."}</p>}
          </fieldset>;
        })}
      </fieldset>
    </div></details>
    <details id="adaptive-safety" className="panel rounded-lg p-4 sm:p-5"><summary className="admin-section-title">Giới hạn an toàn</summary><div className="mt-3">
      <fieldset disabled={busy} className="grid gap-3 sm:grid-cols-2 xl:grid-cols-3">
        {pilotFields.map(([key, label, min, max, step]) => <label className="admin-field" key={key}>{label}
          <input className="input" type="number" required min={min} max={max} step={step} value={configuration.pilot[key]}
            onChange={(e) => update({ ...configuration, pilot: { ...configuration.pilot, [key]: e.target.valueAsNumber } })} />
        </label>)}
      </fieldset>
      <fieldset disabled={busy} className="mt-4 grid gap-3 sm:grid-cols-3 xl:grid-cols-5">
        <legend className="mb-2 text-sm">Trọng số áp lực · tổng bằng 1</legend>
        {["Stalker", "Quái phụ", "Người chơi gục", "Tài nguyên", "Mục tiêu"].map((label, index) => <label className="admin-field" key={label}>{label}
          <input className="input" type="number" required min={.05} max={.5} step={.01} value={configuration.pilot.pressureWeights[index]}
            onChange={(e) => update({ ...configuration, pilot: { ...configuration.pilot,
              pressureWeights: configuration.pilot.pressureWeights.map((value, i) => i === index ? e.target.valueAsNumber : value) } })} />
        </label>)}
      </fieldset>
      <details className="mt-5 text-sm">
        <summary className="cursor-pointer font-semibold">Điều kiện hệ thống giữ nguyên</summary>
        <dl className="my-3 grid gap-2 sm:grid-cols-2">
          {Object.entries(data.safety).map(([key, value]) => <div key={key}><dt className="muted">{safetyLabels[key] ?? "Giới hạn khác"}</dt><dd>{value}</dd></div>)}
        </dl>
        <ul className="list-disc space-y-1 pl-5">
          <li>Giai đoạn cuối trận khóa mọi thay đổi tăng áp lực. Một lần đổi giữa trận chỉ được đổi một thông số và đi một nấc.</li>
          <li>Mỗi kế hoạch có tối đa một thay đổi tăng áp lực. Khi chuyển nguồn gây áp lực, hệ thống kiểm tra hiệu ứng cũ đã được gỡ.</li>
          <li>Quyết định chờ áp dụng có thể hủy. Nếu Chủ phòng đã ghi nhận thay đổi nhưng hiệu ứng lỗi, hệ thống lưu phiên bản điều chỉnh để đối soát và chỉ hoàn tác khi điều kiện trong trận cho phép.</li>
          {Object.entries(adaptiveReasons).filter(([code]) => code.startsWith("HOLD_")).map(([code, label]) =>
            <li key={code}>{label}</li>)}
        </ul>
      </details>
    </div></details>
    <Panel>
      <h2 id="adaptive-sample" className="mb-3 text-lg font-semibold">Chạy thử với hồ sơ mẫu</h2>
      <p className="muted mb-3 text-sm">Bỏ trống điểm để mô phỏng thiếu hồ sơ. Chạy thử dùng nội dung đang nhập và không lưu trận. Các điều kiện giữa trận được kiểm tra khi trận chạy.</p>
      <fieldset disabled={busy} className="grid gap-3">
        <div className="flex flex-wrap gap-2">
          <button className="button button-secondary" type="button" onClick={() => loadSample("complete")}>Đủ dữ liệu</button>
          <button className="button button-secondary" type="button" onClick={() => loadSample("missing")}>Thiếu dữ liệu</button>
          <button className="button button-secondary" type="button" onClick={() => loadSample("hold")}>Giữ nguyên</button>
        </div>
        {players.map((player, index) => <div key={index} className="grid gap-2 rounded border border-[var(--line)] p-3 sm:grid-cols-4">
          <p className="sm:col-span-4">Người chơi {index + 1}</p>
          {sampleFields.map(([key, label]) => <label className="admin-field" key={key}>{label}
            <input className="input" type="number" min={0} max={key.endsWith("Samples") ? 2147483647 : 100}
              required={key.endsWith("Samples")} step={key.endsWith("Samples") ? 1 : .01} value={player[key] ?? ""}
              onChange={(e) => {
                const value = e.target.value === "" ? null : e.target.valueAsNumber;
                setPlayers(players.map((item, i) => i === index ? { ...item, [key]: value } : item));
                setPreview(null);
              }} />
          </label>)}
        </div>)}
        <div className="flex flex-wrap gap-3">
          <button className="button button-secondary" type="button" disabled={players.length === 4}
            onClick={() => { setPlayers([...players, { ...sample }]); setPreview(null); }}>Thêm người</button>
          <button className="button button-secondary" type="button" disabled={players.length === 1}
            onClick={() => { setPlayers(players.slice(0, -1)); setPreview(null); }}>Bớt người</button>
          <button className="button button-secondary" type="submit" value="preview">Chạy thử</button>
        </div>
      {preview && <div role="status" className="space-y-1 rounded border border-[var(--line)] p-3 text-sm">
        <p className="font-semibold">{preview.usedFixedFallback ? "Dùng cấu hình dự phòng" : "Đã chọn cấu hình theo hồ sơ mẫu"}</p>
        <p>{namesByKey.get(optionKey(preview.selected)) ?? "Cấu hình đã chọn"}</p>
        <details className="muted text-xs"><summary>Chi tiết kỹ thuật</summary>
          <p className="break-all">Mã cấu hình · <code>{preview.selected.id} · {preview.selected.version}</code></p>
          {preview.rule && <p>Quy tắc · <code className="break-all">{preview.rule}</code></p>}
        </details>
        {preview.reliefChaseFactor === 0.9 && <p>Dự kiến giảm tốc độ truy đuổi 10% nếu giá trị nền cho phép.</p>}
        {preview.reliefChaseFactor === 1 && <p>Dự kiến giữ tốc độ nền theo nấc được phép và giới hạn của Stalker.</p>}
        {preview.reason && <p>{adaptiveReasons[preview.reason] ?? "Chưa có diễn giải cho kết quả này."}</p>}
      </div>}
      </fieldset>
    </Panel>
    <div>
      <button className="button" type="submit" value="publish" disabled={busy || !preview}>{busy ? "Đang xử lý…" : "Xuất bản cho trận mới"}</button>
      {!preview && <p className="muted mt-2 text-sm">Chạy thử nội dung đang nhập để mở nút xuất bản.</p>}
      {message && <p role="alert" className="mt-3 text-sm text-red-300">{message}</p>}
    </div>
    <details id="adaptive-history" className="panel rounded-lg p-4 sm:p-5">
      <summary className="admin-section-title">Lịch sử xuất bản</summary>
      <p className="muted mt-3 text-sm">{data.history?.length ? "Tối đa 10 lần xuất bản gần nhất." : "Chưa có lần xuất bản."}</p>
      {!!data.history?.length && <ul className="mt-3 space-y-2 text-sm">
        {data.history.map((entry) => <li key={entry.version}><details>
          <summary>Lần xuất bản {entry.revision} · {formatAdminDate(entry.publishedAtUtc)}{entry.version === data.version ? " · Đang dùng cho trận mới" : ""}</summary>
          <code className="code">{entry.version}</code>
        </details></li>)}
      </ul>}
      {data.version && !data.history?.length && <details className="mt-2 text-sm"><summary>Mã phiên bản đang dùng</summary><code className="code">{data.version}</code></details>}
    </details>
    <div className="flex flex-wrap gap-4 text-sm">
      <Link className="admin-link" href="/admin/remote-fixed">Cấu hình trận</Link>
      <Link className="admin-link" href="/admin/balance-analytics">Báo cáo trận đấu</Link>
    </div>
    {confirmation}
  </form>;
}
