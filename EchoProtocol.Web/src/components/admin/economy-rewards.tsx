"use client";

import { useEffect, useState, type FormEvent } from "react";
import { useRouter } from "next/navigation";
import type { EconomyData } from "@/lib/types/operations";
import { formatAdminDate } from "@/lib/utils/format";
import { useAdminConfirmation } from "./confirm-admin-action";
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
  const { confirm, confirmation } = useAdminConfirmation();
  const [policy, setPolicy] = useState<Policy>(settings.policyKey);
  const [saved, setSaved] = useState<Settings>();
  const [draft, setDraft] = useState<Partial<Record<Amount, string>>>({});
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  const [reason, setReason] = useState("");
  const current = saved && Date.parse(saved.effectiveAtUtc) >= Date.parse(settings.effectiveAtUtc) ? saved : settings;
  const v1 = policy === "REWARD_V1";
  const v3 = policy === "REWARD_V3";
  const baseline = { ...current, policyKey: policy, ...(v3 ? v3Fixed : !v1 ? {
    participation: 0, disconnected: 0, ...(current.policyKey === "REWARD_V1" ?
      { maximum: 320, win: 150, objective: 70, contribution: 70, survival: 10 } : {}),
  } : {}) };
  const entries = Object.entries(draft) as [Amount, string][];
  const changedAmounts = entries.filter(([key, value]) => value === "" || Number(value) !== baseline[key]).length;
  const changes = Number(policy !== current.policyKey) + changedAmounts;
  const effective = current.effectiveAtUtc && !current.effectiveAtUtc.startsWith("0001-01-01") ? formatAdminDate(current.effectiveAtUtc) : "";

  useEffect(() => {
    if (!changes) return;
    const warn = (event: BeforeUnloadEvent) => { event.preventDefault(); event.returnValue = ""; };
    window.addEventListener("beforeunload", warn);
    return () => window.removeEventListener("beforeunload", warn);
  }, [changes]);

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!changes || busy) return;
    const values = { ...baseline, ...Object.fromEntries(entries.map(([key, value]) => [key, Number(value)])) };
    const payload = {
      ...Object.fromEntries(storedAmounts.map(key => [key, values[key]])),
      policyKey: policy, effectiveAtUtc: current.effectiveAtUtc, auditReason: reason.trim() || null,
    };
    if (policy === "REWARD_V2" && (values.oneActionTeamPercent > values.twoActionTeamPercent || values.twoActionTeamPercent > values.fullTeamPercent)) {
      setMessage("Hệ số đội phải tăng dần hoặc bằng nhau theo số hành động.");
      return;
    }
    const scope = "Áp dụng cho trận Khám phá và Thanh trừng bắt đầu sau khi lưu.";
    if (!await confirm("Áp dụng mức thưởng", rewardPolicies[policy], scope, reason.trim())) return;
    setBusy(true);
    setMessage("");
    try {
      const response = await fetch("/api/bff/admin/economy/rewards", {
        method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(payload),
      });
      const body = await response.json();
      if (!response.ok || !body.success) throw new Error("Không lưu được cấu hình. Tải lại để kiểm tra cấu hình mới nhất.");
      setSaved(body.data);
      setDraft({});
      setReason("");
      setMessage("Đã áp dụng cấu hình thưởng.");
      router.refresh();
    } catch (error) {
      setMessage(error instanceof Error ? error.message : "Không kết nối được máy chủ.");
    } finally { setBusy(false); }
  }

  function amount(key: Amount, label: string, min = 0, max = 10000, step = "1", fixed = false) {
    if (fixed) return <span className="tabular-nums">{baseline[key]}</span>;
    return <input className="input w-full max-w-[8rem] px-2 tabular-nums" aria-label={label} name={key}
      type="number" min={min} max={max} step={step} required disabled={busy} value={draft[key] ?? baseline[key]}
      onChange={event => setDraft({ ...draft, [key]: event.target.value })} />;
  }

  return <form className="grid gap-5" onSubmit={save} onInvalidCapture={event => {
    const details = (event.target as HTMLElement).closest("details");
    if (details) details.open = true;
  }}>
    <div>
      <h2 className="admin-section-title">Đang áp dụng · {rewardPolicies[current.policyKey]}</h2>
      <p className="muted mt-1 text-sm">{effective ? "Hiệu lực từ " + effective : "Cấu hình mặc định"}</p>
    </div>
    <label className="admin-field max-w-md">Cách tính thưởng<select className="input" name="policyKey" value={policy} disabled={busy}
      onChange={async event => {
        const next = event.currentTarget.value as Policy;
        if ((changedAmounts || reason.trim()) && !await confirm("Đổi quy tắc thưởng", rewardPolicies[next], "Các chỉnh sửa chưa lưu sẽ bị bỏ.")) return;
        setPolicy(next);
        setDraft({});
        setReason("");
        setMessage("");
      }}>
      {Object.entries(rewardPolicies).map(([key, label]) => <option value={key} key={key}>{label}</option>)}
    </select></label>
    <table className="economy-reward-table table-fixed text-left text-sm" aria-label="Các khoản thưởng">
      <thead><tr><th scope="col" className="w-1/2">Điều kiện</th><th scope="col">Credits</th><th scope="col">XP</th></tr></thead>
      <tbody>{conditions.filter(([key]) => v1 ? key !== "rescueBonusCredits" : key !== "participation" && key !== "disconnected")
        .map(([key, label, xp]) => <tr className="border-t border-[var(--line)]" key={key}>
          <th scope="row" className="py-2 pr-2 font-medium">{label}</th>
          <td className="py-2 pr-2">{amount(key, label + " (Credits)", 0, 10000, "1", v3)}</td>
          <td className="py-2">{xp && !v1 ? amount(xp, label + " (XP)", 0, 10000, "1", v3) : "—"}</td>
        </tr>)}</tbody>
    </table>
    <div className="flex flex-wrap items-center gap-3 text-sm">
      <label className="flex flex-wrap items-center gap-3">{v3 ? "Credits tối đa trước khi tính theo bản đồ và độ khó" : "Trần Credits mỗi trận"} {amount("maximum", "Trần Credits mỗi trận", v1 ? 0 : 1, 10000, "1", v3)}</label>
    </div>
    {!v1 && <fieldset className="grid gap-3 sm:grid-cols-2">
      <legend className="mb-2 font-semibold">Giới hạn thưởng khi thua</legend>
      <label className="admin-field">Credits tối đa/phút{amount(v3 ? "v3LossCreditsPerMinute" : "lossCapCreditsPerMinute",
        "Credits tối đa/phút", v3 ? 0 : 0.01, v3 ? 10 : 100, "0.01")}</label>
      <label className="admin-field">XP tối đa/phút{amount(v3 ? "v3LossExperiencePerMinute" : "lossExperiencePerMinute",
        "XP tối đa/phút", 0, v3 ? 10 : 100, v3 ? "0.01" : "1")}</label>
    </fieldset>}
    {!v1 && <details className="border-t border-[var(--line)] pt-3">
      <summary className="font-semibold">Thông số nâng cao</summary>
      <div className="mt-3 grid gap-4 sm:grid-cols-2">
        {[...actions, ...(v3 ? scaling : [])].map(([key, label, min, max, step]) => <label className="admin-field" key={key}>{label}
          {amount(key, label, min, max, step, v3 && key in v3Fixed)}</label>)}
      </div>
      {v3 && <details className="muted mt-3 text-sm"><summary>Hướng dẫn thông số</summary>
        <p>Hệ số thời lượng bằng thời lượng tham chiếu chia thời lượng chuẩn, giới hạn từ 0,75 đến 1,50. Thời gian tính thưởng khi thua tối đa 30 phút, còn phụ thuộc thời gian tham gia và thời lượng tham chiếu.</p>
      </details>}
    </details>}
    {changes > 0 && <label className="admin-field max-w-xl">Lý do thay đổi (không bắt buộc)
      <textarea className="input" maxLength={500} rows={2} disabled={busy} value={reason} onChange={event => setReason(event.target.value)} />
    </label>}
    <div className="flex flex-wrap items-center gap-2">
      <button type="submit" className="button" disabled={busy || !changes}>{busy ? "Đang lưu…" : "Lưu mức thưởng"}</button>
      {changes > 0 && <><button type="button" className="button button-secondary" disabled={busy}
        onClick={() => { setDraft({}); setPolicy(current.policyKey); setReason(""); setMessage(""); }}>Hủy thay đổi</button>
        <span className="muted text-sm">{changes} thay đổi chưa lưu</span></>}
    </div>
    <p className="muted text-sm">Áp dụng cho trận Khám phá và Thanh trừng bắt đầu sau khi lưu.</p>
    {message && <p role="status" className="text-sm">{message}</p>}
    {confirmation}
  </form>;
}
