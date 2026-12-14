import Link from "next/link";
import { Panel, StatCard } from "@/components/ui/panel";
import type { AdminFinanceReport } from "@/lib/types/admin";
import { formatMoney, formatNumber, queryString } from "@/lib/utils/format";
import { financeCopy, financeFormat } from "./finance-copy";

export function paidOrdersHref(report: AdminFinanceReport, userId?: string) {
  return "/admin/payments" + queryString({ userId, fromUtc: report.fromUtc, toUtc: report.toUtc, dateBy: "paid" });
}

export function FinanceSummaryCards({ report, userId, detailed = false }: {
  report: AdminFinanceReport; userId?: string; detailed?: boolean;
}) {
  const copy = financeCopy;
  const { number, money } = financeFormat();
  const filters = { userId, fromUtc: report.fromUtc, toUtc: report.toUtc };
  const paid = paidOrdersHref(report, userId);
  const topItem = report.topItems[0];
  const tied = topItem && report.topItems[1]?.purchases === topItem.purchases;
  const Heading = detailed ? "h2" : "h3";
  const columns = [
    {
      title: copy.cash,
      value: report.paidTotals.map(row => money(row.amount, row.currency)).join(" · ") || money(0, "VND"),
      rows: [
        [copy.topUps, number(report.paidTotals.reduce((count, row) => count + row.orders, 0))],
        [copy.topUpCredits, number(report.creditsAdded)],
        ...(detailed ? [[copy.averageCash, report.paidTotals
          .filter(row => row.orders > 0).map(row => money(row.amount / row.orders, row.currency)).join(" · ") || "—"]] : []),
      ],
      label: copy.cashLink, href: paid,
    },
    {
      title: copy.spent,
      value: number(report.creditsSpent) + " Credits",
      rows: [
        [copy.purchases, number(report.purchaseCount)],
        ...(detailed && report.rentalCreditsSpent != null
          ? [[copy.rentalSpend, number(report.rentalCreditsSpent) + " Credits"]] : []),
        ...(topItem?.name?.trim() ? [[copy.bestSeller, topItem.name + (tied ? " · Đồng hạng theo lượt mua" : "")]] : []),
        ...(detailed ? [[copy.averageSpent, report.purchaseCount > 0 ? number(report.creditsSpent / report.purchaseCount) : "—"]] : []),
      ],
      label: copy.purchaseLink, href: "/admin/purchases" + queryString(filters),
    },
  ];
  return <div className="space-y-3">
    <div className="grid gap-3 sm:grid-cols-2">
      {columns.map(card => <Panel key={card.href} className="operation-finance-card flex min-w-0 flex-col">
        <Heading className="muted text-sm font-semibold">{card.title}</Heading>
        <p className="operation-finance-value mt-2 break-words font-semibold tabular-nums">{card.value}</p>
        <dl className="mt-3 flex-1 space-y-2 border-t border-[var(--line)] pt-3 text-sm">
          {card.rows.map(([label, value]) => <div key={label} className="flex justify-between gap-3">
            <dt className="muted" title={label === copy.bestSeller ? "Theo lượt mua, sau đó theo Credits đã chi và mã vật phẩm" : undefined}>{label}</dt>
            <dd className="min-w-0 break-words text-right font-semibold tabular-nums">{value}</dd>
          </div>)}
        </dl>
        <Link className="admin-link mt-3 self-start text-sm" href={card.href}>{card.label}<span aria-hidden="true"> ↗</span></Link>
      </Panel>)}
    </div>
    {detailed && <Link className="panel operation-attention"
      href={paid + "&status=PAID"}>
      <span>
        <span className="block text-sm font-semibold">{copy.attention}</span>
        <span className="muted mt-1 block text-xs">{copy.attentionDetail}</span>
      </span>
      <span className={(report.awaitingCreditsCount > 0 ? "operation-warning " : "") + "flex shrink-0 items-center gap-3 tabular-nums"}>
        {number(report.awaitingCreditsCount)} <span className="admin-link" aria-hidden="true">›</span>
      </span>
    </Link>}
  </div>;
}

export function FinanceTotals({ report }: {
  report: Pick<AdminFinanceReport, "paidTotals" | "creditsAdded" | "creditsSpent" | "purchaseCount">;
}) {
  return <>
    <StatCard label="Tiền nạp đã xác nhận"
      value={report.paidTotals.length ? report.paidTotals.map(row => formatMoney(row.amount, row.currency)).join(" · ") : formatMoney(0, "VND")}
      detail={formatNumber(report.paidTotals.reduce((count, row) => count + row.orders, 0)) + " lượt nạp"} />
    <StatCard label="Credits đã cộng từ nạp" value={formatNumber(report.creditsAdded) + " Credits"} />
    <StatCard label="Credits đã chi mua vật phẩm" value={formatNumber(report.creditsSpent) + " Credits"}
      detail={formatNumber(report.purchaseCount) + " lượt mua"} />
  </>;
}
