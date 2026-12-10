import { Panel } from "@/components/ui/panel";
import { Pagination } from "@/components/ui/pagination";
import { RecordCell, RecordTable } from "@/components/ui/record-table";
import type { EconomyAuditPage, EconomyHistoryAction, EconomySnapshot } from "@/lib/types/operations";
import { formatAdminDate } from "@/lib/utils/format";
import { rewardPolicyLabel } from "./economy-labels";

const path = "/admin/economy";
const actions: Record<EconomyHistoryAction, string> = {
  REWARD_SAVE: "Cập nhật quy tắc thưởng", SHOP_SALE_BATCH_NEW: "Tạo đợt bán", SHOP_SALE_BATCH_END: "Kết thúc sớm",
};
const fields: Record<string, string> = {
  policyKey: "Phiên bản", participation: "Tham gia (Credits)", objective: "Mục tiêu (Credits)",
  win: "Thắng (Credits)", survival: "Sống sót (Credits)", contribution: "Đóng góp (Credits)",
  disconnected: "Mất kết nối (Credits)", maximum: "Trần Credits", rescueBonusCredits: "Cứu đồng đội (Credits)",
  winExperience: "Thắng (XP)", objectiveExperience: "Mục tiêu (XP)", contributionExperience: "Đóng góp (XP)",
  survivalExperience: "Sống sót (XP)", baseMinutes: "Thời lượng chuẩn (phút)",
  sciFiReferenceMinutes: "Tham chiếu Cơ sở nghiên cứu (phút)", floodedReferenceMinutes: "Tham chiếu Vùng ngập (phút)",
  purgeReferenceMinutes: "Tham chiếu Thanh trừng (phút)", easyMultiplier: "Hệ số Dễ", hardMultiplier: "Hệ số Khó",
  objectiveActionCap: "Trần số hành động mục tiêu", rescueActionCap: "Trần số lượt cứu",
  oneActionTeamPercent: "Đội có 1 hành động (%)", twoActionTeamPercent: "Đội có 2 hành động (%)",
  fullTeamPercent: "Đội có từ 3 hành động (%)", lossCapCreditsPerMinute: "Credits tối đa/phút khi thua · Theo đóng góp",
  lossExperiencePerMinute: "XP tối đa/phút khi thua · Theo đóng góp", v3LossCreditsPerMinute: "Credits tối đa/phút khi thua · Theo bản đồ và độ khó",
  v3LossExperiencePerMinute: "XP tối đa/phút khi thua · Theo bản đồ và độ khó",
  quantity: "Tổng suất", soldCount: "Đã bán", startsAtUtc: "Bắt đầu", endsAtUtc: "Kết thúc dự kiến",
  endedEarlyAtUtc: "Kết thúc sớm lúc", returnToRegularSale: "Sau đợt bán",
};
const number = new Intl.NumberFormat("vi-VN", { maximumFractionDigits: 12 });

function valueLabel(key: string, value: EconomySnapshot[string] | undefined) {
  if (value == null) return "—";
  if (key === "policyKey" && typeof value === "string") return rewardPolicyLabel(value);
  if (key.endsWith("Utc") && typeof value === "string") return formatAdminDate(value);
  if (typeof value === "boolean") return value ? "Trở lại bán thường" : "Đóng bán";
  return typeof value === "number" ? number.format(value) : value;
}

function Changes({ entry }: { entry: EconomyAuditPage["items"][number] }) {
  const { action, before, after } = entry;
  const changed = Object.keys(fields).filter(key => (Object.hasOwn(before ?? {}, key) || Object.hasOwn(after ?? {}, key))
    && (!before || !after || before[key] !== after[key]));
  if (!before && !after) return <span className="muted">Chưa ghi nhận giá trị.</span>;
  if (changed.length === 0) return <span className="muted">Không đổi giá trị cấu hình.</span>;

  function changes(keys: string[]) {
    return <ul className="grid gap-1">{keys.map(key => <li key={key}>
      <span className="muted">{fields[key]} · </span>
      {before && <>{valueLabel(key, before[key])} → </>}{valueLabel(key, after?.[key])}
    </li>)}</ul>;
  }
  return <div className="grid gap-1">
    {!before && <p className="muted">{action === "SHOP_SALE_BATCH_NEW" ? "Chưa tạo đợt bán →" : "Giá trị trước chưa được ghi nhận →"}</p>}
    {changes(changed.slice(0, 3))}
    {changed.length > 3 && <details>
      <summary className="admin-link">Xem thêm {changed.length - 3} mục</summary>
      {changes(changed.slice(3))}
    </details>}
  </div>;
}

export function EconomyAuditHistory({ data, action }: { data: EconomyAuditPage | null; action: string }) {
  return <Panel>
    <h2 className="admin-section-title mb-3">Quy tắc thưởng và đợt bán giới hạn</h2>
    <form action={path} className="mb-4 flex flex-wrap items-end gap-2">
      <input type="hidden" name="tab" value="history" />
      <label className="admin-field">Thao tác<select className="input" name="historyAction" defaultValue={action}>
        <option value="">Tất cả</option>
        {Object.entries(actions).map(([key, label]) => <option value={key} key={key}>{label}</option>)}
      </select></label>
      <button className="button button-secondary">Lọc lịch sử</button>
    </form>
    {!data ? <p className="muted" role="status">Chưa tải được lịch sử quy tắc thưởng và đợt bán. Tải lại trang để thử lại.</p>
      : data.items.length === 0 ? <p className="muted">Chưa có thay đổi phù hợp.</p> : <>
      <RecordTable label="Lịch sử quy tắc thưởng và đợt bán" headings={["Thao tác", "Trước → Sau", "Người thực hiện", "Thời gian", "Lý do"]}>
        {data.items.map(entry => <tr role="row" key={entry.id}>
          <RecordCell label="Thao tác">{actions[entry.action]}
            {entry.action !== "REWARD_SAVE" && <small className="muted block">{entry.itemName ?? "Vật phẩm chưa xác định"}</small>}
          </RecordCell>
          <RecordCell label="Trước → Sau"><Changes entry={entry} /></RecordCell>
          <RecordCell label="Người thực hiện">{entry.adminName ?? "Chưa xác định"}</RecordCell>
          <RecordCell label="Thời gian">{formatAdminDate(entry.createdAtUtc)}</RecordCell>
          <RecordCell label="Lý do">{entry.reason ?? "—"}</RecordCell>
        </tr>)}
      </RecordTable>
      <Pagination page={data.page} totalPages={data.totalPages} pathname={path} params={{ tab: "history", historyAction: action }} />
    </>}
  </Panel>;
}
