import { MatchComparison } from "./match-comparison";
import { RecordCell, RecordTable } from "@/components/ui/record-table";
import { Panel } from "@/components/ui/panel";
import type { EconomyData } from "@/lib/types/operations";
import { formatAdminDate } from "@/lib/utils/format";
import { economyCategories } from "./economy-labels";

const flowNames: Record<string, string> = {
  MATCH_REWARD: "Thưởng trận", PAYMENT_FULFILLMENT: "Nạp tiền", ADMIN_GRANT: "Quản trị cấp",
  PURCHASE: "Mua vật phẩm", EVENT_GIFT: "Quà sự kiện",
};
const numeric = new Intl.NumberFormat("vi-VN", { maximumFractionDigits: 2 });
const amount = (value: number | null) => value == null ? "—" : numeric.format(value);

export function EconomyWalletTelemetry({ data, showSampledExperience }: {
  data: EconomyData["walletTelemetry"]; showSampledExperience: boolean;
}) {
  if (!data) return null;
  const truncated = data.playersTruncated || data.ledgerTruncated || data.grantsTruncated || data.unlockEventsTruncated || data.experienceSources.adminTruncated;
  const cohorts = [...data.cohorts].sort((a, b) => parseInt(a.matchesInWindow, 10) - parseInt(b.matchesInWindow, 10));
  const unlocks = data.unlocks.slice(0, 50);
  return <Panel>
    <h2 className="admin-section-title">Hoạt động ví · {data.days} ngày</h2>
    {data.fromUtc && data.throughUtc && <p className="muted mt-1 text-sm">
      {formatAdminDate(data.fromUtc)} – {formatAdminDate(data.throughUtc)} (UTC+7)
    </p>}
    <p className="muted mb-3 mt-1 text-sm">{amount(data.players)} ví trong mẫu. Số dư là giá trị hiện tại.</p>
    {truncated && <p role="status" className="mb-3 text-sm text-amber-200">Dữ liệu đã chạm giới hạn mẫu.</p>}
    {data.players === 0 ? <p className="muted">Chưa có ví trong mẫu.</p> : <>
    <dl className="mb-4 grid gap-3 sm:grid-cols-3">
      <div><dt className="muted text-sm">Số dư trung vị</dt><dd className="font-semibold">{amount(data.walletP50)} Credits</dd></div>
      {showSampledExperience && <>
        <div><dt className="muted text-sm">XP từ trận</dt><dd className="font-semibold">{amount(data.experienceSources.gameplay)}</dd></div>
        <div><dt className="muted text-sm">XP quản trị cấp</dt><dd className="font-semibold">{amount(data.experienceSources.admin)}</dd></div>
      </>}
    </dl>
    <div className="grid min-w-0 gap-4 xl:grid-cols-2">
      {data.flows.length > 0 && <div className="min-w-0">
        <h3 className="mb-2 font-semibold">Nguồn biến động</h3>
        <MatchComparison title="Nguồn biến động số dư" labels={data.flows.map(row => flowNames[row.source] ?? "Nguồn khác")}
          series={[
            { label: "Credits ròng", values: data.flows.map(row => row.credits),
              formatted: data.flows.map(row => (row.credits > 0 ? "+" : "") + amount(row.credits)) },
            { label: "Lượt", values: data.flows.map(row => row.transactions) },
          ]}>
          <RecordTable label="Nguồn biến động số dư" headings={["Nguồn", "Credits ròng", "Lượt"]}>
            {data.flows.map(row => <tr role="row" key={row.source}>
              <RecordCell label="Nguồn">{flowNames[row.source] ?? "Nguồn khác"}</RecordCell>
              <RecordCell label="Credits ròng"><span className={row.credits > 0 ? "text-emerald-300" : row.credits < 0 ? "text-rose-300" : "muted"}>
                {row.credits > 0 ? "+" : ""}{amount(row.credits)}</span></RecordCell>
              <RecordCell label="Lượt">{amount(row.transactions)}</RecordCell>
            </tr>)}
          </RecordTable>
        </MatchComparison>
      </div>}
      {data.purchasesByCategory.length > 0 && <div className="min-w-0">
        <h3 className="mb-2 font-semibold">Chi tiêu theo danh mục</h3>
        <MatchComparison title="Chi tiêu theo danh mục"
          labels={data.purchasesByCategory.map(row => economyCategories[row.category] ?? "Danh mục khác")}
          series={[
            { label: "Credits đã chi", values: data.purchasesByCategory.map(row => row.creditsSpent) },
            { label: "Lượt mua", values: data.purchasesByCategory.map(row => row.purchases) },
          ]}>
          <RecordTable label="Chi tiêu theo danh mục" headings={["Danh mục", "Credits đã chi", "Lượt mua"]}>
            {data.purchasesByCategory.map(row => <tr role="row" key={row.category}>
              <RecordCell label="Danh mục">{economyCategories[row.category] ?? "Danh mục khác"}</RecordCell>
              <RecordCell label="Credits đã chi">{amount(row.creditsSpent)}</RecordCell>
              <RecordCell label="Lượt mua">{amount(row.purchases)}</RecordCell>
            </tr>)}
          </RecordTable>
        </MatchComparison>
      </div>}
    </div>
    <details className="mt-4 border-t border-[var(--line)] pt-3">
      <summary className="font-semibold">Chi tiết kỹ thuật</summary>
      <p className="muted mt-3 text-sm">Phân vị 90 của số dư mẫu · {amount(data.walletP90)} Credits</p>
      {data.cohorts.length > 0 && <div className="mt-4">
        <h3 className="mb-2 font-semibold">Nhóm theo số trận có thưởng</h3>
        <MatchComparison title="Số dư theo số trận" labels={cohorts.map(row => row.matchesInWindow + " trận")}
          series={[
            { label: "Số ví", values: cohorts.map(row => row.players) },
            { label: "Số dư trung vị", values: cohorts.map(row => row.walletP50) },
            { label: "Tổng Credits từ trận", values: cohorts.map(row => row.gameplayCredits) },
            { label: "Tổng lượt mua", values: cohorts.map(row => row.purchases) },
            { label: "Phân vị 90", values: cohorts.map(row => row.walletP90) },
          ].map(item => ({ ...item, formatted: item.values.map(amount) }))}>
          <RecordTable label="Số dư theo số trận" headings={["Số trận", "Số ví", "Số dư trung vị", "Tổng Credits từ trận", "Tổng lượt mua", "Phân vị 90"]}>
            {cohorts.map(row => <tr role="row" key={row.matchesInWindow}>
              <RecordCell label="Số trận">{row.matchesInWindow}</RecordCell><RecordCell label="Số ví">{amount(row.players)}</RecordCell>
              <RecordCell label="Số dư trung vị">{amount(row.walletP50)}</RecordCell><RecordCell label="Tổng Credits từ trận">{amount(row.gameplayCredits)}</RecordCell>
              <RecordCell label="Tổng lượt mua">{amount(row.purchases)}</RecordCell><RecordCell label="Phân vị 90">{amount(row.walletP90)}</RecordCell>
            </tr>)}
          </RecordTable>
        </MatchComparison>
      </div>}
      {data.unlocks.length > 0 && <div className="mt-4">
        <h3 className="mb-2 font-semibold">Khả năng mua khi mở khóa</h3>
        <p className="muted mb-2 text-sm">Dấu * chỉ giá hiện tại được dùng khi thiếu giá tại lúc mở khóa. Hiện tối đa 50 bản ghi.</p>
        <MatchComparison title="Khả năng mua khi mở khóa"
          labels={unlocks.map(row => row.itemName + " · Cấp " + row.requiredLevel + (row.priceWasSnapshotted ? "" : " *"))}
          series={[
            { label: "Số dư / giá", values: unlocks.map(row => row.affordabilityRatio),
              formatted: unlocks.map(row => amount(row.affordabilityRatio) + "×") },
            { label: "Giá (Credits)", values: unlocks.map(row => row.price) },
            { label: "Số dư (Credits)", values: unlocks.map(row => row.walletAtUnlock) },
          ]}>
          <RecordTable label="Khả năng mua khi mở khóa" headings={["Vật phẩm", "Cấp mua", "Giá (Credits)", "Số dư (Credits)", "Số dư / giá", "Chi tiết"]}>
            {unlocks.map((row, index) => <tr role="row" key={row.userId + row.itemId + row.unlockedAtUtc + index}>
              <RecordCell label="Vật phẩm">{row.itemName}</RecordCell><RecordCell label="Cấp mua">{row.requiredLevel}</RecordCell>
              <RecordCell label="Giá (Credits)">{amount(row.price)}{row.priceWasSnapshotted ? "" : "*"}</RecordCell>
              <RecordCell label="Số dư (Credits)">{amount(row.walletAtUnlock)}</RecordCell>
              <RecordCell label="Số dư / giá">{row.affordabilityRatio == null ? "—" : amount(row.affordabilityRatio) + "×"}</RecordCell>
              <RecordCell label="Chi tiết"><details><summary>Thông tin mẫu</summary>
                <p>Phút trong trận đến mốc · {amount(row.minutesToUnlock)}</p>
                <p>Phút thực từ khi đủ tiền · {amount(row.unlockGapWallMinutes)}</p>
                {row.adminExperienceBeforeUnlock && <p>Có XP do quản trị cấp.</p>}
                {row.externalFundsBeforeUnlock && <p>Có nạp tiền, Credits được cấp hoặc quà sự kiện.</p>}
                {!row.historyComplete && <p>Lịch sử chưa đầy đủ.</p>}
              </details></RecordCell>
            </tr>)}
          </RecordTable>
        </MatchComparison>
      </div>}
    </details>
    </>}
  </Panel>;
}
