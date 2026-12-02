"use client";

import { useState, type FormEvent } from "react";
import { useRouter } from "next/navigation";
import type { SalvageRules } from "@/lib/types/admin";

const products = ["Máy tạo tiếng động", "Hộp cứu thương nhỏ", "Thiết bị chặn cửa", "Hộp cứu thương lớn", "Xe đẩy"];

export function SalvageRulesForm({ initial, formId }: { initial: SalvageRules; formId?: string }) {
  const router = useRouter();
  const [rules, setRules] = useState(initial);
  const [day, setDay] = useState(1);
  const [message, setMessage] = useState("");
  const [saving, setSaving] = useState(false);

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const version = String(new FormData(event.currentTarget).get("version") ?? "").trim();
    setSaving(true);
    setMessage("");
    try {
      const response = await fetch("/api/bff/admin/remote-fixed/versions", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ version, mapId: "Salvage_SciFi",
          difficulty: "NORMAL", snapshotJson: JSON.stringify({ ...rules, fixedProgression: true }) }),
      });
      const result = await response.json();
      if (!response.ok || !result.success) throw new Error(result.message || "Không lưu được bản nháp.");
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
  const rulesDay = Math.min(30, Math.max(1, day));
  const progress = (rulesDay - 1) / 29;
  const [initialDamage, secondStageDamage, thirdStageDamage, damagePerDay] = rules.mainDamage;
  const previewDamage = rulesDay < rules.mainSecondDay ? initialDamage : rulesDay < rules.mainThirdDay ? secondStageDamage
    : thirdStageDamage + (rulesDay - rules.mainThirdDay) * damagePerDay;

  return <form id={formId} onSubmit={save} className="space-y-5">
    {!formId && <label className="admin-field">Mã cấu hình mới
      <input className="input" name="version" required maxLength={80} pattern="[A-Za-z0-9][A-Za-z0-9._\-]*" />
    </label>}
    <fieldset className="grid gap-3 sm:grid-cols-2">
      <legend className="mb-3 font-semibold">Thời lượng và chỉ tiêu bán hàng</legend>
      {field("daySeconds", "Thời lượng một ngày (giây)", 120, 1800)}
      {field("lootBudgetPercent", "Giá trị kho hàng mục tiêu (% chỉ tiêu bán)", 110, 250)}
      <p className="muted text-sm sm:col-span-2">Ví dụ, 160% với chỉ tiêu $1.100 nghĩa là map nhắm tới $1.760 giá trị hàng. Chỉ tiêu tăng đến ngày 30 rồi giữ nguyên.</p>
      {numeric("Xem trước chỉ tiêu và sát thương ở ngày", day, setDay, 1, 10000)}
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
      <p className="muted text-sm">Giới hạn mua tính chung cho cả đội. Giới hạn theo ngày làm mới mỗi ngày, còn giới hạn cả chuyến tính dồn từ ngày đầu.</p>
      {products.map((product, i) => <fieldset key={product} className="grid gap-2 sm:grid-cols-3">
        <legend className="mb-2 text-sm font-medium">{product}</legend>
        {arrayField("prices", i, "Giá", 1, 100000)}
        {arrayField("dailyStock", i, "Tối đa mỗi ngày", 0, i === 4 ? 1 : 4)}
        {arrayField("runLimits", i, "Tối đa cả chuyến", 0, 10000)}
      </fieldset>)}
    </fieldset>
    <fieldset className="grid gap-3 sm:grid-cols-2">
      <legend className="mb-3 font-semibold">Số lượng và sát thương của quái</legend>
      <p className="muted text-sm sm:col-span-2">Số lượng thực tế còn phụ thuộc vào số người và số phòng. Bậc mới áp dụng ngay trong ngày đã nhập. Các mốc sau ngày 30 sẽ không kích hoạt.</p>
      {field("mainLimit", "Số quái chính tối đa", 0, 3)}
      {field("minionLimit", "Số minion tối đa", 0, 6)}
      {field("minionDamagePercent", "Sát thương minion (% mức gốc)", 0, 200)}
      {field("mainSecondDay", "Ngày quái chính lên bậc 2", 2, 99)}
      {field("mainThirdDay", "Ngày quái chính lên bậc 3", rules.mainSecondDay + 1, 100)}
      {rules.minionIncreaseDays.map((_, i) => arrayField("minionIncreaseDays", i, `Ngày giới hạn minion lên bậc ${i + 2}`,
        i === 0 ? 2 : rules.minionIncreaseDays[i - 1] + 1, 100))}
      {["Sát thương trước bậc 2 (HP mỗi đòn)", `Sát thương từ ngày ${rules.mainSecondDay || "—"}, bậc 2 (HP mỗi đòn)`, `Sát thương tại ngày ${rules.mainThirdDay || "—"}, bậc 3 (HP mỗi đòn)`, "HP cộng thêm mỗi ngày kể từ ngày sau khi lên bậc 3"]
        .map((label, i) => arrayField("mainDamage", i, label, 0, 100))}
      <p className="muted text-sm sm:col-span-2">Quái chính ở ngày {day || "—"} gây {Number.isFinite(previewDamage) ? previewDamage : "—"} HP mỗi đòn.</p>
    </fieldset>
    <button className="button" type="submit" disabled={saving}>{saving ? "Đang lưu…" : "Lưu bản nháp"}</button>
    {message && <p role="status" className="text-sm">{message}</p>}
  </form>;
}
