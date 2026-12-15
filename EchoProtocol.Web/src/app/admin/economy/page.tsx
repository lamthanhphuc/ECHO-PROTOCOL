import Link from "next/link";
import { EconomyAuditHistory } from "@/components/admin/economy-audit-history";
import { FinanceTotals } from "@/components/admin/finance-totals";
import { EconomyPanel, type EconomyTab } from "@/components/admin/economy-panel";
import { PageHeader, Panel } from "@/components/ui/panel";
import { adminApi } from "@/lib/api/server-api";
import type { SearchParams } from "@/lib/types/common";
import { BackendApiError } from "@/lib/errors";
import { param, queryString } from "@/lib/utils/format";

export default async function EconomyPage({ searchParams }: { searchParams: Promise<SearchParams> }) {
  const query = await searchParams;
  const requested = param(query.tab);
  const tab: EconomyTab = requested === "items" || requested === "analytics" || requested === "history" ? requested : "rewards";
  const action = param(query.historyAction);
  const historyAction = ["REWARD_SAVE", "SHOP_SALE_BATCH_NEW", "SHOP_SALE_BATCH_END"].includes(action) ? action : "";
  const batchItemId = param(query.batchItemId);
  const page = Math.max(1, Math.min(100000, parseInt(param(query.page), 10) || 1));
  const [data, report, history] = await Promise.all([
    adminApi.economy(queryString({
      rewardAudit: tab === "analytics" ? "true" : undefined,
      itemUsage: tab === "items" ? "true" : undefined,
      batchPage: tab === "items" && page > 1 ? page : undefined,
      batchItemId: tab === "items" && /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(batchItemId) ? batchItemId : undefined,
    })),
    tab === "analytics" ? adminApi.finance("?days=30").catch((error: unknown) => {
      if (error instanceof BackendApiError) return null;
      throw error;
    }) : null,
    tab === "history" ? adminApi.economyHistory(queryString({ page, action: historyAction })).catch((error: unknown) => {
      if (error instanceof BackendApiError) return null;
      throw error;
    }) : null,
  ]);
  const actorIds = tab === "history" ? [...new Set([
    ...data.proposals.flatMap(entry => [entry.proposedByUserId, entry.reviewedByUserId]),
    ...(data.availabilityHistory ?? []).map(entry => entry.adminUserId),
  ].filter((id): id is string => Boolean(id)))] : [];
  const actorNames = Object.fromEntries(await Promise.all(actorIds.map(async id => {
    try {
      const user = await adminApi.user(id);
      return [id, user.displayName || user.username];
    } catch (error) {
      if (error instanceof BackendApiError) return [id, ""];
      throw error;
    }
  })));
  const financeSummary = tab === "analytics" && <section aria-labelledby="economy-finance-title">
    <div className="mb-3 flex flex-wrap items-center justify-between gap-2">
      <h2 id="economy-finance-title" className="admin-section-title">Nạp và chi tiêu · 30 ngày (từ 0 giờ ngày đầu, UTC+7)</h2>
      <Link href="/admin/finance?days=30" className="admin-link py-2 text-sm">Xem báo cáo nạp và chi tiêu</Link>
    </div>
    {report ? <div className="grid gap-3 md:grid-cols-3"><FinanceTotals report={report} /></div>
      : <Panel><p role="status" className="muted">Chưa tải được số liệu nạp và chi tiêu. Tải lại trang để thử lại.</p></Panel>}
  </section>;
  return <>
    <PageHeader title="Giá và phần thưởng" />
    <EconomyPanel data={data} tab={tab} financeSummary={financeSummary} actorNames={actorNames}
      auditHistory={tab === "history" ? <EconomyAuditHistory data={history} action={historyAction} /> : null} />
  </>;
}
