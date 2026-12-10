import { RecordCell, RecordTable } from "@/components/ui/record-table";
import { EmptyState } from "@/components/ui/empty-state";
import type { SalvageRules, UnityBalanceDefaults } from "@/lib/types/admin";
import { difficultyLabel } from "@/lib/utils/game-labels";

type Profile = NonNullable<UnityBalanceDefaults["profiles"]>[number];

const groups: { name: string; fields: [keyof Profile, string][] }[] = [
  { name: "Người chơi", fields: [
    ["maxHealth", "Máu tối đa"], ["maxStamina", "Thể lực tối đa"],
    ["walkSpeed", "Tốc độ đi (m/s)"], ["sprintSpeed", "Tốc độ chạy (m/s)"],
  ] },
  { name: "Quái", fields: [
    ["patrolSpeed", "Tuần tra (m/s)"], ["chaseSpeed", "Truy đuổi (m/s)"],
    ["detectionSeconds", "Phát hiện (giây)"], ["searchSeconds", "Tìm kiếm (giây)"],
    ["hearingMultiplier", "Hệ số tầm nghe (×)"], ["specialCooldownSeconds", "Hồi chiêu (giây)"],
  ] },
  { name: "Quái phụ", fields: [
    ["roamSpeed", "Đi tuần (m/s)"], ["trackSpeed", "Theo dấu (m/s)"],
    ["zone1Minions", "Số lượng khu 1"], ["zone2Minions", "Số lượng khu 2"], ["zone3Minions", "Số lượng khu 3"],
  ] },
  { name: "Công cụ và cứu hộ", fields: [
    ["toolsPerZone", "Công cụ mỗi khu"], ["revivesPerZone", "Lượt cứu mỗi khu"],
  ] },
];
const levels = ["EASY", "NORMAL", "HARD"];
const products = ["Máy tạo tiếng động", "Hộp cứu thương nhỏ", "Thiết bị chặn cửa", "Hộp cứu thương lớn", "Xe đẩy"];

export function FixedDefaults({ defaults, gameVersion, mapId }: {
  defaults: UnityBalanceDefaults; gameVersion: string; mapId: string;
}) {
  const profiles = defaults.available && (!gameVersion || gameVersion === defaults.gameVersion)
    ? defaults.profiles?.filter(profile => profile.mapId === mapId) : undefined;
  if (!profiles?.length) return <EmptyState title="Chưa có thông số mặc định cho phạm vi này" />;
  const byLevel = new Map(profiles.map(profile => [profile.difficulty, profile]));
  return <div className="space-y-5">
    {groups.map(group => ({ ...group, fields: group.fields.filter(([key]) => profiles.some(profile => profile[key] != null)) }))
      .filter(group => group.fields.length).map(({ name, fields }) => <section key={name}>
      <h3 className="mb-2 font-semibold">{name}</h3>
      <RecordTable label={name} headings={["Thông số", ...levels.map(difficultyLabel)]}>
        {fields.map(([key, label]) =>
          <tr role="row" key={key}>
            <RecordCell label="Thông số">{label}</RecordCell>
            {levels.map(level => <RecordCell key={level} label={difficultyLabel(level)}>
              {byLevel.get(level)?.[key] ?? "—"}
            </RecordCell>)}
          </tr>)}
      </RecordTable>
    </section>)}
  </div>;
}

export function SalvageRuleSummary({ rules }: { rules: SalvageRules }) {
  const stages = [
    ["Sát thương ban đầu (HP/đòn)", rules.mainDamage[0]],
    [`Từ ngày ${rules.mainSecondDay} (HP/đòn)`, rules.mainDamage[1]],
    [`Tại ngày ${rules.mainThirdDay} (HP/đòn)`, rules.mainDamage[2]],
    [`Tăng mỗi ngày từ ngày ${rules.mainThirdDay + 1} (HP/đòn)`, rules.mainDamage[3]],
  ];
  return <div className="space-y-5">
    <SummaryGroup title="Thời lượng và hàng hóa" items={[
      ["Thời lượng một ngày (giây)", rules.daySeconds],
      ["Giá trị hàng mục tiêu (% chỉ tiêu)", rules.lootBudgetPercent],
    ]} />
    <section>
      <h3 className="mb-2 font-semibold">Cửa hàng của đội</h3>
      <RecordTable label="Cửa hàng của đội" headings={["Vật phẩm", "Giá ($)", "Mỗi ngày", "Cả chuyến"]}>
        {products.map((name, i) => <tr role="row" key={name}>
          <RecordCell label="Vật phẩm">{name}</RecordCell>
          <RecordCell label="Giá ($)">{rules.prices[i]}</RecordCell>
          <RecordCell label="Mỗi ngày">{rules.dailyStock[i]}</RecordCell>
          <RecordCell label="Cả chuyến">{rules.runLimits[i]}</RecordCell>
        </tr>)}
      </RecordTable>
    </section>
    <SummaryGroup title="Quái" items={[
      ["Quái chính tối đa", rules.mainLimit],
      ["Quái phụ tối đa", rules.minionLimit],
      ["Sát thương quái phụ (% mức gốc)", rules.minionDamagePercent],
      ["Ngày tăng giới hạn quái phụ", rules.minionIncreaseDays.join(", ")],
      ...stages,
    ]} />
  </div>;
}

function SummaryGroup({ title, items }: { title: string; items: (string | number)[][] }) {
  return <section>
    <h3 className="mb-2 font-semibold">{title}</h3>
    <dl className="grid gap-x-6 sm:grid-cols-2">
      {items.map(([label, value]) => <div key={label} className="flex justify-between gap-3 border-b border-[var(--line)] py-2 text-sm">
        <dt className="muted">{label}</dt><dd>{value}</dd>
      </div>)}
    </dl>
  </section>;
}
