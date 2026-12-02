"use client";

import { useState, type FormEvent } from "react";
import { useRouter } from "next/navigation";
import type { SalvageRules } from "@/lib/types/admin";

const products = ["Máy tạo tiếng động", "Hộp cứu thương nhỏ", "Thiết bị chặn cửa", "Hộp cứu thương lớn", "Xe đẩy"];

export function SalvageRulesForm({ initial }: { initial: SalvageRules }) {
  const router = useRouter();
  const [rules, setRules] = useState(initial);
  const [version, setVersion] = useState("");
  const [day, setDay] = useState(1);
  const [message, setMessage] = useState("");
  const [saving, setSaving] = useState(false);

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setSaving(true);
    setMessage("");
    try {
      const response = await fetch("/api/bff/admin/remote-fixed/versions", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ version: version.trim(), mapId: "Salvage_SciFi",
          difficulty: "NORMAL", snapshotJson: JSON.stringify({ ...rules, fixedProgression: true }) }),
      });
      const result = await response.json();
      if (!response.ok || !result.success) throw new Error(result.message || "Không lưu được bản nháp.");
      setVersion("");
      setMessage("Đã lưu bản nháp.");
      router.push(`/admin/remote-fixed?mapId=Salvage_SciFi&version=${encodeURIComponent(result.data.version)}`);
      router.refresh();
    } catch (error) {
      setMessage(error instanceof Error ? error.message : "Không kết nối được máy chủ.");
    } finally {
      setSaving(false);
    }
  }

  function numeric(label: string, value: number, onChange: (value: number) => void, min: number, max: number) {
    return <label key={label} className="admin-field">{label}
      <input className="input" type="number" required min={min} max={max} value={Number.isNaN(value) ? "" : value}
        onChange={event => onChange(event.target.valueAsNumber)} />
    </label>;
  }

  function field(key: keyof Pick<SalvageRules, "daySeconds"
    | "lootBudgetPercent" | "mainLimit" | "minionLimit" | "mainSecondDay" | "mainThirdDay" | "minionDamagePercent">,
  label: string, min: number, max: number) {
    return numeric(label, rules[key], value => setRules(previous => ({ ...previous, [key]: value })), min, max);
  }

  function arrayField(key: "prices" | "dailyStock" | "runLimits" | "minionIncreaseDays" | "mainDamage",
    index: number, label: string, min: number, max: number) {
    return numeric(label, rules[key][index], value =>
      setRules(previous => ({ ...previous, [key]: previous[key].map((item, i) => i === index ? value : item) })), min, max);
  }

  const starts = [190, 250, 320, 380];
  const progress = (Math.min(30, Math.max(1, day)) - 1) / 29;

  return <form onSubmit={save} className="space-y-5">
    <label className="admin-field">Tên phiên bản mới
      <input className="input" required maxLength={80} pattern="[A-Za-z0-9][A-Za-z0-9._\-]*"
        value={version} onChange={event => setVersion(event.target.value)} />
    </label>
    <fieldset className="grid gap-3 sm:grid-cols-2">
      <legend className="mb-3 font-semibold">Thời lượng, chỉ tiêu và hàng thu hồi</legend>
      {field("daySeconds", "Thời lượng một ngày (giây)", 120, 1800)}
      {field("lootBudgetPercent", "Giá trị hàng mục tiêu (% chỉ tiêu)", 110, 250)}
      {numeric("Xem trước ngày", day, setDay, 1, 10000)}
      <ul className="muted grid grid-cols-2 gap-2 text-sm sm:col-span-2">
        {starts.map((start, index) => {
          const crew = index + 1;
          const quota = Math.round((start + (300 + 400 * crew - start) * progress) / 10) * 10;
          return <li key={crew}>{crew} người · ${quota || "—"}</li>;
        })}
      </ul>
    </fieldset>
    <fieldset className="space-y-3">
      <legend className="mb-3 font-semibold">Cửa hàng</legend>
      {products.map((product, i) => <fieldset key={product} className="grid gap-2 sm:grid-cols-3">
        <legend className="mb-2 text-sm font-medium">{product}</legend>
        {arrayField("prices", i, "Giá", 1, 100000)}
        {arrayField("dailyStock", i, "Tối đa mỗi ngày", 0, i === 4 ? 1 : 4)}
        {arrayField("runLimits", i, "Tối đa cả chuyến", 0, 10000)}
      </fieldset>)}
    </fieldset>
    <fieldset className="grid gap-3 sm:grid-cols-2">
      <legend className="mb-3 font-semibold">Quái</legend>
      {field("mainLimit", "Số quái chính tối đa", 0, 3)}
      {field("minionLimit", "Số minion tối đa", 0, 6)}
      {field("minionDamagePercent", "Sát thương minion (% mức gốc)", 0, 200)}
      {field("mainSecondDay", "Ngày tăng quái chính lần 1", 2, 99)}
      {field("mainThirdDay", "Ngày tăng quái chính lần 2", rules.mainSecondDay + 1, 100)}
      {rules.minionIncreaseDays.map((_, i) => arrayField("minionIncreaseDays", i, `Ngày tăng minion lần ${i + 1}`,
        i === 0 ? 2 : rules.minionIncreaseDays[i - 1] + 1, 100))}
      {["Sát thương quái chính ban đầu", "Sát thương sau mốc 1", "Sát thương sau mốc 2", "Tăng sát thương mỗi ngày sau mốc 2"]
        .map((label, i) => arrayField("mainDamage", i, label, 0, 100))}
    </fieldset>
    <button className="button" type="submit" disabled={saving}>{saving ? "Đang lưu…" : "Lưu bản nháp"}</button>
    {message && <p role="status" className="text-sm">{message}</p>}
  </form>;
}
