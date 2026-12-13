"use client";

import { useState, type FormEvent } from "react";
import { rewardPolicies } from "./economy-labels";
import { difficultyLabel, mapLabel } from "@/lib/utils/game-labels";

type Snapshot = Record<string, number | string> & { policyKey: keyof typeof rewardPolicies };
type Result = { credits: number; experience: number; eligibility: string; multiplier?: number; creditedMinutes?: number };
const inputs = [
  ["duration", "Thời lượng trận (phút)", 20, 1, 1440],
  ["participation", "Thời gian tham gia (phút)", 20, 0, 1440],
  ["completion", "Mục tiêu hoàn thành (%)", 100, 0, 100],
  ["objectiveActions", "Hành động mục tiêu", 4, 0, 10000],
  ["rescueActions", "Lần cứu đồng đội", 2, 0, 10000],
  ["objectiveContribution", "Điểm đóng góp (V1)", 1, 0, 10000],
] as const;

export function RewardSimulator({ current, draft, invalid }: { current: Snapshot; draft: Snapshot; invalid: boolean }) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [result, setResult] = useState<{ key: string; rows: Result[] }>();
  const key = JSON.stringify([current, draft, invalid]);
  const rows = result?.key === key ? result.rows : undefined;

  async function run(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy) return;
    setResult(undefined);
    setError("");
    if (invalid) return setError("Điền đủ các thông số thưởng trước khi mô phỏng.");
    const data = new FormData(event.currentTarget);
    const durationSeconds = Number(data.get("duration")) * 60;
    const participationSeconds = Number(data.get("participation")) * 60;
    if (participationSeconds > durationSeconds) return setError("Thời gian tham gia vượt quá thời lượng trận.");
    const scenario = {
      mapId: data.get("mapId"), difficulty: data.get("difficulty"), mode: data.get("mode"),
      outcome: data.get("outcome"), survived: data.has("survived"), disconnected: data.has("disconnected"),
      objectiveCompletion: Number(data.get("completion")) / 100, objectiveActions: Number(data.get("objectiveActions")),
      rescueActions: Number(data.get("rescueActions")), objectiveContribution: Number(data.get("objectiveContribution")),
      durationSeconds, participationSeconds,
    };
    setBusy(true);
    try {
      const snapshots = JSON.stringify(current) === JSON.stringify(draft) ? [current] : [current, draft];
      const results = await Promise.all(snapshots.map(async settings => {
        const response = await fetch("/api/bff/admin/economy/rewards/preview", {
          method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ ...scenario, settings }),
        });
        const body = await response.json();
        if (!response.ok || !body.success || !Number.isFinite(body.data?.credits) || !Number.isFinite(body.data?.experience))
          throw new Error();
        return body.data as Result;
      }));
      setResult({ key, rows: results });
    } catch {
      setError("Không tính được thưởng. Kiểm tra cấu hình và thử lại.");
    } finally {
      setBusy(false);
    }
  }

  return <details className="panel p-4">
    <summary className="cursor-pointer font-semibold">Mô phỏng thưởng theo trận</summary>
    <p className="muted my-3 text-sm">Tính cho một người chơi có đủ dữ liệu hành động. Không lưu cấu hình, cộng Credits hay XP.</p>
    <form aria-label="Mô phỏng thưởng" onSubmit={run} onChange={() => { setResult(undefined); setError(""); }}>
      <fieldset disabled={busy} className="grid min-w-0 gap-3 sm:grid-cols-2 lg:grid-cols-3">
        <label className="admin-field">Bản đồ<select className="input" name="mapId">
          {["SciFi", "Scene_A", "Scene_B"].map(id => <option key={id} value={id}>{mapLabel(id)}</option>)}
        </select></label>
        <label className="admin-field">Độ khó<select className="input" name="difficulty" defaultValue="NORMAL">
          {["EASY", "NORMAL", "HARD"].map(id => <option key={id} value={id}>{difficultyLabel(id)}</option>)}
        </select></label>
        <label className="admin-field">Kết quả<select className="input" name="outcome">
          <option value="WIN">Thắng</option><option value="LOSE">Thua</option>
        </select></label>
        <label className="admin-field">Loại trận<select name="mode" className="input">
          <option value="STANDARD">Thông thường</option><option value="DEMO">Demo được phép nhận thưởng</option>
          <option value="DEBUG">Có hỗ trợ, không thưởng</option><option value="PRACTICE">Luyện tập</option><option value="QA">Kiểm thử</option>
        </select></label>
        {inputs.map(([name, label, initial, min, max]) => <label key={name} className="admin-field">{label}
          <input name={name} type="number" className="input" defaultValue={initial} required min={min} max={max} />
        </label>)}
        <label><input type="checkbox" name="survived" defaultChecked /> Sống sót</label>
        <label><input type="checkbox" name="disconnected" /> Mất kết nối</label>
      </fieldset>
      <button className="button button-secondary mt-3" disabled={busy}>{busy ? "Đang tính…" : "Tính thử"}</button>
      {error && <p role="alert" className="mt-3 text-rose-200">{error}</p>}
      <div role="status" className="mt-3 grid gap-3 sm:grid-cols-2">
        {rows?.map((row, i) => <div key={i} className="rounded-lg bg-white/5 p-3">
          <p className="muted text-sm">{i ? "Bản nháp" : "Đang áp dụng"} · {rewardPolicies[i ? draft.policyKey : current.policyKey]}</p>
          <strong className="text-xl tabular-nums">{row.credits} Credits · {row.experience} XP</strong>
          {row.multiplier != null && <p>Hệ số bản đồ và độ khó ×{row.multiplier.toLocaleString("vi-VN")}</p>}
          {row.creditedMinutes != null && <p>Thời gian tính trần khi thua hoặc mất kết nối · {row.creditedMinutes} phút</p>}
          {row.eligibility === "DEMO_REWARDED_V1" && <p>Demo có thưởng theo cấu hình giả lập.</p>}
          {row.eligibility !== "ELIGIBLE_V1" && row.eligibility !== "DEMO_REWARDED_V1" && <p>Loại trận này không nhận thưởng.</p>}
        </div>)}
      </div>
    </form>
  </details>;
}
