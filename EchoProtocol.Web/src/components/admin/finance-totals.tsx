import { StatCard } from "@/components/ui/panel";
import type { AdminFinanceReport } from "@/lib/types/admin";
import { formatMoney, formatNumber, queryString } from "@/lib/utils/format";

export function FinanceSummaryCards({ report, dashboardDays }: { report: AdminFinanceReport; dashboardDays?: number }) {
  const range = { fromUtc: report.fromUtc, toUtc: report.toUtc };
  const links = dashboardDays === undefined ? undefined : {
    paid: "/admin/payments" + queryString({ ...range, dateBy: "paid" }),
    credited: "/admin/wallet-transactions" + queryString({ ...range, type: "PAYMENT_FULFILLMENT" }),
    spent: "/admin/purchases" + queryString(range),
  };
  return <div className="grid gap-3 sm:grid-cols-2 xl:grid-cols-4">
    <FinanceTotals report={report} links={links} />
    <StatCard label="Người chơi đã nạp, chưa mua" value={formatNumber(report.withoutPurchaseCount) + " người"}
      detail="Đã nạp trong kỳ và chưa từng mua vật phẩm bằng Credits"
      href={links && "/admin/finance" + queryString({ days: dashboardDays }) + "#nguoi-choi-chua-mua"} />
  </div>;
}

export function FinanceTotals({ report, links }: {
  report: Pick<AdminFinanceReport, "paidTotals" | "creditsAdded" | "creditsSpent" | "purchaseCount">;
  links?: { paid: string; credited: string; spent: string };
}) {
  return <>
    <StatCard label="Tiền nạp đã xác nhận"
      value={report.paidTotals.length ? report.paidTotals.map(row => formatMoney(row.amount, row.currency)).join(" · ") : formatMoney(0, "VND")}
      detail={formatNumber(report.paidTotals.reduce((count, row) => count + row.orders, 0)) + " lượt nạp"} href={links?.paid} />
    <StatCard label="Credits đã cộng từ nạp" value={formatNumber(report.creditsAdded) + " Credits"} href={links?.credited} />
    <StatCard label="Credits đã chi mua vật phẩm" value={formatNumber(report.creditsSpent) + " Credits"}
      detail={formatNumber(report.purchaseCount) + " lượt mua"} href={links?.spent} />
  </>;
}
