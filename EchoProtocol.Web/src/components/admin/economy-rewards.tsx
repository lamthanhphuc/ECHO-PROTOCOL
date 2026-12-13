"use client";

import { useEffect, useRef, useState, type FormEvent } from "react";
import { useRouter } from "next/navigation";
import { AdminDialog } from "@/components/ui/admin-dialog";
import type { EconomyData } from "@/lib/types/operations";
import { formatAdminDate, formatNumber } from "@/lib/utils/format";
import { useAdminConfirmation } from "./confirm-admin-action";
import { RewardSimulator } from "./reward-simulator";
import { rewardPolicies } from "./economy-labels";

type Settings = NonNullable<EconomyData["rewards"]>;
type Policy = Settings["policyKey"];
type Amount = Exclude<keyof Settings, "policyKey" | "effectiveAtUtc">;
type Field = readonly [key: Amount, label: string, min: number, max: number, step?: string];

const conditions = [
  ["win", "Thắng trận", "winExperience"], ["objective", "Hoàn thành mục tiêu", "objectiveExperience"],
  ["contribution", "Đóng góp mục tiêu", "contributionExperience"], ["survival", "Sống sót", "survivalExperience"],
  ["rescueBonusCredits", "Mỗi lần cứu đồng đội", null],
  ["participation", "Tham gia", null], ["disconnected", "Mất kết nối", null],
] as const;

const v3Fixed = {
  participation: 0, disconnected: 0, maximum: 320, win: 150, objective: 70, contribution: 70, survival: 10,
  rescueBonusCredits: 10, winExperience: 75, objectiveExperience: 50, contributionExperience: 25, survivalExperience: 25,
  objectiveActionCap: 4, rescueActionCap: 2, oneActionTeamPercent: 50, twoActionTeamPercent: 75, fullTeamPercent: 100,
};

const actions: Field[] = [
  ["objectiveActionCap", "Số hành động mục tiêu tối đa", 1, 100], ["rescueActionCap", "Số lần cứu tối đa", 1, 100],
  ["oneActionTeamPercent", "Đội có 1 hành động (%)", 0, 100], ["twoActionTeamPercent", "Đội có 2 hành động (%)", 0, 100],
  ["fullTeamPercent", "Đội có từ 3 hành động (%)", 0, 100],
];

const scaling: Field[] = [
  ["baseMinutes", "Thời lượng chuẩn (phút)", 1, 120, "0.01"],
  ["sciFiReferenceMinutes", "Cơ sở nghiên cứu (phút)", 1, 120, "0.01"],
  ["floodedReferenceMinutes", "Vùng ngập (phút)", 1, 120, "0.01"],
  ["purgeReferenceMinutes", "Vùng ngập · Săn alien (phút)", 1, 120, "0.01"],
  ["easyMultiplier", "Hệ số độ khó Dễ", 0.5, 1, "0.01"], ["hardMultiplier", "Hệ số độ khó Khó", 1, 1.15, "0.01"],
];

const storedAmounts: Amount[] = [
  ...conditions.flatMap(([credits, , xp]) => xp ? [credits, xp] : [credits]),
  ...actions.map(([key]) => key), ...scaling.map(([key]) => key), "maximum",
  "lossCapCreditsPerMinute", "lossExperiencePerMinute", "v3LossCreditsPerMinute", "v3LossExperiencePerMinute",
];

export function EconomyRewards({ settings }: { settings: Settings }) {
  const router = useRouter();
  const [saved, setSaved] = useState<Settings>();
  const [choosingPolicy, setChoosingPolicy] = useState(false);
  const [candidate, setCandidate] = useState<Policy>();
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  const candidateTitle = useRef<HTMLParagraphElement>(null);
  const current = saved && Date.parse(saved.effectiveAtUtc) >= Date.parse(settings.effectiveAtUtc) ? saved : settings;
  const effective = current.effectiveAtUtc && !current.effectiveAtUtc.startsWith("0001-01-01") ? formatAdminDate(current.effectiveAtUtc) : "";
  useEffect(() => {
    if (candidate) candidateTitle.current?.focus();
  }, [candidate]);

  function closePolicyPicker() {
    setCandidate(undefined);
    setChoosingPolicy(false);
  }

  function onSaved(next: Settings) {
    setSaved(next);
    closePolicyPicker();
    setMessage("Đã áp dụng cấu hình thưởng.");
    router.refresh();
  }

  function onBusyChange(value: boolean) {
    setBusy(value);
    if (value) setMessage("");
  }

  return <div className="grid gap-5">
    <div className="flex flex-wrap items-start justify-between gap-3">
      <div className="min-w-0">
        <h2 className="admin-section-title">Đang áp dụng · {rewardPolicies[current.policyKey]}</h2>
        <p className="muted mt-1 text-sm">{effective ? "Hiệu lực từ " + effective : "Cấu hình mặc định"}</p>
      </div>
      <button type="button" className="button button-secondary" disabled={busy} onClick={() => setChoosingPolicy(true)}>
        Đổi cách tính thưởng
      </button>
    </div>
    <RewardSettingsForm key={current.policyKey} current={current} policy={current.policyKey}
      busy={busy} onBusyChange={onBusyChange} onSaved={onSaved} />
    {message && <p role="status" className="text-sm">{message}</p>}
    {choosingPolicy && <AdminDialog title="Đổi cách tính thưởng" busy={busy} onDismiss={closePolicyPicker}>
      {candidate ? <>
        <p ref={candidateTitle} tabIndex={-1} className="mb-2 font-semibold">{rewardPolicies[candidate]}</p>
        <p className="muted mb-4 text-sm">Công thức mới có hiệu lực sau khi lưu và xác nhận.</p>
        <RewardSettingsForm key={candidate} current={current} policy={candidate} busy={busy}
          onBusyChange={onBusyChange} onSaved={onSaved} onCancel={closePolicyPicker} />
      </> : <div className="grid gap-2">
        {(Object.keys(rewardPolicies) as Policy[]).map(option =>
          option === current.policyKey
            ? <div key={option} className="panel flex flex-wrap items-center justify-between gap-2 rounded-lg p-3 text-sm">
              <span>{rewardPolicies[option]}</span><span className="muted">Đang áp dụng</span>
            </div>
            : <button key={option} type="button" className="button button-secondary text-left" onClick={() => setCandidate(option)}>
              {rewardPolicies[option]}
            </button>)}
      </div>}
    </AdminDialog>}
  </div>;
}

function RewardSettingsForm({ current, policy, busy, onBusyChange, onSaved, onCancel }: {
  current: Settings; policy: Policy; busy: boolean; onBusyChange: (busy: boolean) => void;
  onSaved: (settings: Settings) => void; onCancel?: () => void;
}) {
  const { confirm, confirmation } = useAdminConfirmation();
  const [draft, setDraft] = useState<Partial<Record<Amount, string>>>({});
  const [message, setMessage] = useState("");
  const [reason, setReason] = useState("");
  const v1 = policy === "REWARD_V1";
  const v3 = policy === "REWARD_V3";
  const baseline = { ...current, policyKey: policy, ...(v3 ? v3Fixed : !v1 ? {
    participation: 0, disconnected: 0, ...(current.policyKey === "REWARD_V1" ?
      { maximum: 320, win: 150, objective: 70, contribution: 70, survival: 10 } : {}),
  } : {}) };
  const entries = Object.entries(draft) as [Amount, string][];
  const changedAmounts = entries.filter(([key, value]) => value === "" || Number(value) !== baseline[key]).length;
  const changes = Number(policy !== current.policyKey) + changedAmounts;
  const scalingValues = scaling.map(([key, , min, max]) => {
    const value = Number(draft[key] ?? baseline[key]);
    return value >= min && value <= max ? value : NaN;
  });
  const [baseMinutes, sciFiMinutes, floodedMinutes, purgeMinutes, , hardMultiplier] = scalingValues;
  const maxMapMultiplier = Math.min(1.5, Math.max(0.75, Math.max(sciFiMinutes, floodedMinutes, purgeMinutes) / baseMinutes));
  const maxWinCredits = Math.round(v3Fixed.maximum * maxMapMultiplier * hardMultiplier + 1e-9);

  useEffect(() => {
    if (!changes) return;
    const warn = (event: BeforeUnloadEvent) => { event.preventDefault(); event.returnValue = ""; };
    window.addEventListener("beforeunload", warn);
    return () => window.removeEventListener("beforeunload", warn);
  }, [changes]);

  const values = { ...baseline, ...Object.fromEntries(entries.map(([key, value]) => [key, Number(value)])) };
  function snapshot(settings: Settings) {
    return { ...Object.fromEntries(storedAmounts.map(key => [key, settings[key]])), policyKey: settings.policyKey };
  }

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!changes || busy) return;
    const payload = {
      ...snapshot(values), effectiveAtUtc: current.effectiveAtUtc, auditReason: reason.trim() || null,
    };
    if (policy === "REWARD_V2" && (values.oneActionTeamPercent > values.twoActionTeamPercent || values.twoActionTeamPercent > values.fullTeamPercent)) {
      setMessage("Hệ số đội phải tăng dần hoặc bằng nhau theo số hành động.");
      return;
    }
    const scope = "Áp dụng cho trận Khám phá và Thanh trừng bắt đầu sau khi lưu."
      + (onCancel ? " Bản nháp của công thức trước sẽ được thay thế." : "");
    if (!await confirm("Áp dụng mức thưởng", rewardPolicies[policy], scope, reason.trim())) return;
    onBusyChange(true);
    setMessage("");
    try {
      const response = await fetch("/api/bff/admin/economy/rewards", {
        method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(payload),
      });
      const body = await response.json();
      if (!response.ok || !body.success) throw new Error("Không lưu được cấu hình. Tải lại để kiểm tra cấu hình mới nhất.");
      setDraft({});
      setReason("");
      onSaved(body.data);
    } catch (error) {
      setMessage(error instanceof Error ? error.message : "Không kết nối được máy chủ.");
    } finally { onBusyChange(false); }
  }

  function amount(key: Amount, label: string, min = 0, max = 10000, step = "1", fixed = false) {
    if (fixed) return <span className="tabular-nums">{baseline[key]}</span>;
    return <input className="input w-full max-w-[8rem] px-2 tabular-nums" aria-label={label} name={key}
      type="number" min={min} max={max} step={step} required disabled={busy} value={draft[key] ?? baseline[key]}
      onChange={event => setDraft({ ...draft, [key]: event.target.value })} />;
  }

  return <>
  <form className="grid gap-5" onSubmit={save} onInvalidCapture={event => {
    const details = (event.target as HTMLElement).closest("details");
    if (details) details.open = true;
  }}>
    <section aria-label="Mức thưởng tối đa" className="rounded-lg border border-[#695254] bg-white/5 p-4 sm:p-5">
      <h3 className="admin-section-title mb-3">Mức thưởng tối đa</h3>
      {v3 ? <dl className="grid gap-4 sm:grid-cols-2">
        <div>
          <dt className="muted text-sm">Trần Credits gốc · Cố định</dt>
          <dd>
            <p className="mt-1 text-3xl font-semibold tabular-nums text-white">{formatNumber(v3Fixed.maximum)} Credits</p>
            <p className="muted mt-1 text-sm">Áp dụng trước hệ số bản đồ và độ khó.</p>
          </dd>
        </div>
        <div>
          <dt className="muted text-sm">Trần Credits sau hệ số · Theo cấu hình đang xem</dt>
          <dd>
            <p className="mt-1 text-3xl font-semibold tabular-nums text-white">
              {Number.isFinite(maxWinCredits) ? formatNumber(maxWinCredits) + " Credits" : "—"}
            </p>
            <p className="muted mt-1 text-sm">Mức cao nhất mỗi người khi thắng và đạt đủ điều kiện.</p>
          </dd>
        </div>
      </dl> : <label className="admin-field max-w-xs">
        Trần Credits mỗi trận
        {amount("maximum", "Trần Credits mỗi trận", v1 ? 0 : 1)}
        <span className="muted text-sm">Giới hạn cho mỗi người chơi: {v1 ? "0" : "1"}–10.000 Credits.</span>
      </label>}
    </section>
    <p className="muted -mb-2 text-sm">
      {v1 ? "Thưởng cơ bản dùng mức XP cố định của game, tối đa 225 XP mỗi người mỗi trận."
        : v3 ? "Các khoản XP trong bảng là mức gốc cố định. Có thể chỉnh giới hạn XP mỗi phút khi thua."
          : "Có thể chỉnh XP theo từng điều kiện trong bảng."}
    </p>
    <table className="economy-reward-table table-fixed text-left text-sm" aria-label="Các khoản thưởng">
      <thead><tr><th scope="col" className="w-1/2">Điều kiện</th><th scope="col">Credits</th>{!v1 && <th scope="col">XP</th>}</tr></thead>
      <tbody>{conditions.filter(([key]) => v1 ? key !== "rescueBonusCredits" : key !== "participation" && key !== "disconnected")
        .map(([key, label, xp]) => <tr className="border-t border-[var(--line)]" key={key}>
          <th scope="row" className="py-2 pr-2 font-medium">{label}</th>
          <td className="py-2 pr-2">{amount(key, label + " (Credits)", 0, 10000, "1", v3)}</td>
          {!v1 && <td className="py-2">{xp ? amount(xp, label + " (XP)", 0, 10000, "1", v3)
            : <span className="muted text-xs">Không cộng riêng</span>}</td>}
        </tr>)}</tbody>
    </table>
    {!v1 && <fieldset className="grid gap-3 sm:grid-cols-2">
      <legend className="mb-2 font-semibold">Giới hạn thưởng khi thua</legend>
      {v3 && <p className="muted text-sm sm:col-span-2">
        Thời gian tính thưởng lấy mức thấp nhất giữa số phút đã chơi, thời lượng tham chiếu của bản đồ và 30 phút.
      </p>}
      <label className="admin-field">Credits tối đa/phút{amount(v3 ? "v3LossCreditsPerMinute" : "lossCapCreditsPerMinute",
        "Credits tối đa/phút", v3 ? 0 : 0.01, v3 ? 10 : 100, "0.01")}</label>
      <label className="admin-field">XP tối đa/phút{amount(v3 ? "v3LossExperiencePerMinute" : "lossExperiencePerMinute",
        "XP tối đa/phút", 0, v3 ? 10 : 100, v3 ? "0.01" : "1")}</label>
    </fieldset>}
    {v3 && <details className="border-t border-[var(--line)] pt-3">
      <summary className="font-semibold">Hệ số bản đồ và độ khó</summary>
      <p className="muted mt-2 text-sm">
        Thời lượng tham chiếu là mốc để quy đổi thưởng cho từng bản đồ. Chia mốc này cho thời lượng chuẩn, giữ hệ số trong khoảng 0,75–1,50, rồi nhân với hệ số độ khó. Độ khó Thường dùng hệ số 1.
      </p>
      <div className="mt-3 grid gap-4 sm:grid-cols-2">
        {scaling.map(([key, label, min, max, step]) => <label className="admin-field" key={key}>{label}
          {amount(key, label, min, max, step)}</label>)}
      </div>
    </details>}
    {!v1 && <details className="border-t border-[var(--line)] pt-3">
      <summary className="font-semibold">{v3 ? "Mốc đóng góp cố định" : "Điều kiện đóng góp"}</summary>
      <div className="mt-3 grid gap-4 sm:grid-cols-2">
        {actions.map(([key, label, min, max, step]) => <label className="admin-field" key={key}>{label}
          {amount(key, label, min, max, step, v3)}</label>)}
      </div>
    </details>}
    {changes > 0 && <label className="admin-field max-w-xl">Lý do thay đổi (không bắt buộc)
      <textarea className="input" maxLength={500} rows={2} disabled={busy} value={reason} onChange={event => setReason(event.target.value)} />
    </label>}
    <div className="flex flex-wrap items-center gap-2">
      <button type="submit" className="button" disabled={busy || !changes}>{busy ? "Đang lưu…" : "Lưu mức thưởng"}</button>
      {changes > 0 && <><button type="button" className="button button-secondary" disabled={busy}
        onClick={onCancel ?? (() => { setDraft({}); setReason(""); setMessage(""); })}>Hủy thay đổi</button>
        <span className="muted text-sm">{changes} thay đổi chưa lưu</span></>}
    </div>
    <p className="muted text-sm">Áp dụng cho trận Khám phá và Thanh trừng bắt đầu sau khi lưu.</p>
    {message && <p role="status" className="text-sm">{message}</p>}
    {confirmation}
  </form>
  <RewardSimulator current={snapshot(current)} draft={snapshot(values)} invalid={entries.some(([, value]) => value === "" || !Number.isFinite(Number(value)))} />
  </>;
}
