import Link from "next/link";
import type { ReactNode } from "react";
import { Panel } from "@/components/ui/panel";
import { EconomyRewards } from "./economy-rewards";
import { EconomyItemPrices } from "./economy-item-prices";
import { EconomyHistory } from "./economy-history";
import { EconomyWalletTelemetry } from "./economy-wallet-telemetry";
import { EconomyRewardTelemetry } from "./economy-reward-telemetry";
import { EconomyRewardAudit } from "./economy-reward-audit";
import { EconomyProgressionReport } from "./economy-progression-report";
import { ToolRentalsPanel } from "./tool-rentals-panel";
import { SaleBatchesPanel } from "./sale-batches-panel";
import type { EconomyData } from "@/lib/types/operations";

const tabs = { rewards: "Quy tắc thưởng", items: "Giá và lịch bán", analytics: "Phân tích", history: "Lịch sử" } as const;
export type EconomyTab = keyof typeof tabs;

export function EconomyPanel({ data, tab, financeSummary, actorNames, auditHistory }: {
  data: EconomyData; tab: EconomyTab; financeSummary: ReactNode; actorNames: Record<string, string>; auditHistory: ReactNode;
}) {
  return <div className="grid gap-4">
    <nav aria-label="Mục kinh tế" className="grid grid-cols-2 gap-1 rounded-lg border border-[var(--line)] bg-white/5 p-1 sm:grid-cols-4">
      {Object.entries(tabs).map(([key, label]) => <Link key={key}
        href={key === "rewards" ? "/admin/economy" : "/admin/economy?tab=" + key}
        aria-current={tab === key ? "page" : undefined} className="portal-nav-link text-sm">{label}</Link>)}
    </nav>
    <div hidden={tab !== "rewards"}>
      <Panel>
        {data.rewards ? <EconomyRewards settings={data.rewards} />
          : <p className="muted">Chưa tải được cấu hình thưởng.</p>}
      </Panel>
    </div>
    {tab === "items" && <>
      <EconomyItemPrices items={data.items} usage={data.itemUsage} />
      <ToolRentalsPanel data={data} />
      <SaleBatchesPanel items={data.items} batches={data.saleBatches ?? []} />
    </>}
    {tab === "analytics" && <>
      {financeSummary}
      {data.rewardAudit && <EconomyRewardAudit data={data.rewardAudit} />}
      {data.rewardAudit?.progression && <EconomyProgressionReport data={data.rewardAudit.progression} days={data.rewardAudit.days} />}
      <EconomyWalletTelemetry data={data.walletTelemetry} showSampledExperience={!data.rewardAudit?.progression?.experienceTotals} />
      {data.rewardTelemetry && <Panel>
        <details>
          <summary className="font-semibold">Cân bằng phần thưởng</summary>
          <EconomyRewardTelemetry data={data.rewardTelemetry} activePolicy={data.rewardPolicy} />
        </details>
      </Panel>}
    </>}
    {tab === "history" && <>
      {auditHistory}
      <EconomyHistory data={data} actorNames={actorNames} />
    </>}
  </div>;
}
