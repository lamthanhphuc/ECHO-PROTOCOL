import { MatchComparison } from "@/components/admin/match-comparison";
import { CountReport } from "@/components/admin/match-bars";
import Link from "next/link";
import { Suspense } from "react";
import { FinanceChart } from "@/components/admin/finance-chart";
import { financeCopy, financeFormat, financeOptions } from "@/components/admin/finance-copy";
import { FinancePeriod } from "@/components/admin/finance-period";
import { FinanceSummaryCards } from "@/components/admin/finance-totals";
import { PageHeader, Panel } from "@/components/ui/panel";
import { ShopItemImage } from "@/components/ui/shop-item-image";
import { statusLabel } from "@/components/ui/status-badge";
import { adminApi } from "@/lib/api/server-api";
import { BackendApiError } from "@/lib/errors";
import type { AdminFinanceReport } from "@/lib/types/admin";
import type { SearchParams } from "@/lib/types/common";
import { formatAdminDate, param, paymentProductCredits, queryString } from "@/lib/utils/format";

const reference = /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i;
function label(value: string | undefined) {
  return value ? statusLabel(value) : "—";
}

function WalletSummary({ report, detail, walletHref }: {
  report: AdminFinanceReport; detail: NonNullable<AdminFinanceReport["detail"]>;
  walletHref: string;
}) {
  const copy = financeCopy;
  const { number } = financeFormat();
  const byType = new Map<string, [number, number]>();
  const byDay = new Map<string, [number, number]>();
  let inflow = 0;
  let outflow = 0;
  for (const entry of detail.walletByDay) {
    const [typeIn, typeOut] = byType.get(entry.type) ?? [0, 0];
    const [dayIn, dayOut] = byDay.get(entry.day) ?? [0, 0];
    byType.set(entry.type, [typeIn + entry.inflow, typeOut + entry.outflow]);
    byDay.set(entry.day, [dayIn + entry.inflow, dayOut + entry.outflow]);
    inflow += entry.inflow;
    outflow += entry.outflow;
  }
  const metrics = [[copy.inflow, inflow], [copy.outflow, outflow], [copy.net, inflow - outflow], [copy.balance, detail.walletBalance]] as const;
  const sources = [...byType].sort(([a], [b]) => label(a).localeCompare(label(b), "vi"));
  return <Panel>
    <div className="flex flex-wrap items-center justify-between gap-2">
      <h2 className="admin-section-title">{copy.wallet}</h2>
      <Link className="admin-link text-sm" href={walletHref}>{copy.walletLink}</Link>
    </div>
    <dl className="my-4 grid grid-cols-2 gap-3 xl:grid-cols-4">
      {metrics.map(([name, value]) => <div key={name}>
        <dt className="muted text-sm">{name}</dt><dd className="mt-1 break-words font-semibold tabular-nums">{number(value)} Credits</dd>
      </div>)}
    </dl>
    <div className="grid gap-5 xl:grid-cols-2">
      <div className="min-w-0">
        <h3 className="text-sm font-semibold">{copy.movement}</h3>
        {sources.length ? <MatchComparison title={copy.movement} labels={sources.map(([type]) => label(type))}
          series={[
            { label: copy.inflow, values: sources.map(([, [added]]) => added) },
            { label: copy.outflow, values: sources.map(([, [, spent]]) => spent) },
          ]}>
          <table aria-label={copy.movement} className="finance-table w-full self-start text-sm">
            <thead><tr className="border-b border-[var(--line)]">
              <th scope="col" className="py-2 text-left">{copy.movement}</th>
              <th scope="col" className="py-2 text-right">{copy.inflow}</th>
              <th scope="col" className="py-2 text-right">{copy.outflow}</th>
            </tr></thead>
            <tbody>
              {sources.map(([type, [added, spent]]) =>
                <tr key={type} className="border-b border-[var(--line)]">
                  <th scope="row" className="py-2 text-left font-normal">{label(type)}</th>
                  <td className="py-2 text-right tabular-nums">{number(added)}</td>
                  <td className="py-2 text-right tabular-nums">{number(spent)}</td>
                </tr>)}
            </tbody>
          </table>
        </MatchComparison> : <p className="muted mt-2 text-sm">{copy.noActivity}</p>}
      </div>
      <div className="min-w-0">
        <h3 className="font-semibold">{copy.walletTrend}</h3>
        <FinanceChart title={copy.walletTrend} rows={[...byDay].map(([day, values]) => ({ day, values }))}
          fromUtc={report.fromUtc} toUtc={report.toUtc} labels={[copy.inflow, copy.outflow]} format={number} />
      </div>
    </div>
  </Panel>;
}

async function FinanceReport({ days, userId }: { days: number; userId: string }) {
  const copy = financeCopy;
  const report = await adminApi.finance(queryString({ days, userId, details: "true" })).catch((error: unknown) => {
    if (error instanceof BackendApiError && error.status !== 403) return null;
    throw error;
  });
  if (!report) return <Panel><p role="status">{copy.unavailable}</p></Panel>;

  const { number, money, duration, percent } = financeFormat();
  const filters = { userId, fromUtc: report.fromUtc, toUtc: report.toUtc };
  const detail = report.detail;
  const paymentSuccess = detail?.paymentSuccess;
  const topUpActivity = detail?.topUpActivity;
  const firstTopUpTime = topUpActivity?.firstTopUpTime;
  const repeatTopUpTime = topUpActivity?.repeatTopUpTime;
  const payerTopUps = topUpActivity?.payerTopUps;
  const payerTotals = report.paidTotals.flatMap(({ currency, amount, payers }) =>
    payers ? [{ currency, average: amount / payers, payers }] : []);
  const itemSpending = report.itemSpending ?? report.topItems;
  const itemLink = (item: typeof itemSpending[number]) =>
    <Link className="admin-link break-words font-medium"
        href={"/admin/purchases" + queryString({ ...filters, shopItemId: item.itemId })}>{item.name || "—"}</Link>;
  const playerLink = (player: { userId: string; username: string }) => userId ? player.username :
    <Link className="admin-link break-words" href={"/admin/finance" + queryString({ days, userId: player.userId })}>{player.username}</Link>;
  return <div className="space-y-4">
    <FinanceSummaryCards report={report} userId={userId} detailed />
    <details className="muted text-xs">
      <summary>{formatAdminDate(report.fromUtc)} – {formatAdminDate(report.toUtc)}</summary>
      <p className="pb-2">{copy.timeframe}</p>
    </details>
    {topUpActivity && <Panel>
      <h2 className="admin-section-title">{copy.topUpActivity}</h2>
      <dl className="mt-3 grid gap-x-6 gap-y-3 sm:grid-cols-[2fr_1fr_1fr]">
        <div>
          <dt className="muted text-sm">{copy.topPackage}
            {topUpActivity.topPackages.length > 1 && <span className="ml-2 text-xs">{copy.packageTie}</span>}
          </dt>
          <dd className="mt-1">
            {topUpActivity.topPackages.length ? <ul className="space-y-1">
              {topUpActivity.topPackages.map(pack => {
                const credits = paymentProductCredits(pack.productReference, pack.minCredits);
                const quantity = credits == null ? null
                  : pack.maxCredits != null && pack.maxCredits !== credits
                    ? number(credits) + "–" + number(pack.maxCredits) : number(credits);
                return <li key={pack.productReference} className="flex flex-wrap items-baseline gap-x-2">
                  <span className="text-lg font-semibold">{quantity == null ? copy.legacyPackage : copy.packageLabel(quantity)}</span>
                  <span className="muted text-xs">{copy.confirmedPackageOrders(pack.orders, number(pack.orders))}</span>
                </li>;
              })}
            </ul> : "—"}
          </dd>
        </div>
        <div>
          <dt className="muted text-sm">{copy.firstTimePayers}</dt>
          <dd className="mt-1 text-xl font-semibold tabular-nums">{number(topUpActivity.firstTime)}</dd>
        </div>
        <div>
          <dt className="muted text-sm">{copy.repeatPayers}</dt>
          <dd className="mt-1 text-xl font-semibold tabular-nums">{number(topUpActivity.repeat)}</dd>
        </div>
      </dl>
      {firstTopUpTime && <dl className="mt-4 grid gap-3 border-t border-[var(--line)] pt-3 sm:grid-cols-2 lg:grid-cols-3">
        <div>
          <dt className="muted text-sm">{copy.averagePerPayer}</dt>
          {payerTotals.length ? payerTotals.map(({ currency, average, payers }) => <dd key={currency}
            className="mt-1 flex flex-wrap items-baseline gap-x-2 tabular-nums">
            <span className="text-xl font-semibold">{money(average, currency)}</span>
            <span className="muted text-xs">{copy.payerSamples(number(payers))}</span>
          </dd>) : <dd className="mt-1">—</dd>}
        </div>
        <div>
          <dt className="muted text-sm">{copy.firstTopUpTime}</dt>
          <dd className="mt-1 text-xl font-semibold tabular-nums">{firstTopUpTime.averageSeconds == null
            ? "—" : duration(firstTopUpTime.averageSeconds)}</dd>
          <dd className="muted mt-1 text-xs">{firstTopUpTime.samples
            ? copy.firstTopUpSamples(number(firstTopUpTime.samples)) : copy.noFirstTopUpSamples}</dd>
        </div>
        {repeatTopUpTime && <div>
          <dt className="muted text-sm">{copy.repeatTopUpTime}</dt>
          <dd className="mt-1 text-xl font-semibold tabular-nums">{repeatTopUpTime.averageSeconds == null
            ? "—" : duration(repeatTopUpTime.averageSeconds)}</dd>
          <dd className="muted mt-1 text-xs">{repeatTopUpTime.samples
            ? copy.repeatTopUpSamples(number(repeatTopUpTime.samples)) : copy.noRepeatTopUpSamples}</dd>
        </div>}
      </dl>}
      <p className="muted mt-2 text-xs">{copy.topUpActivityBasis}</p>
      {payerTopUps && <details className="mt-4 border-t border-[var(--line)] pt-3" open={Boolean(userId)}>
        <summary className="cursor-pointer font-semibold">{copy.payerTopUps}</summary>
        {!payerTopUps.length ? <p className="muted mt-2 text-sm">{copy.noPlayers}</p> : <>
          {topUpActivity.firstTime + topUpActivity.repeat > 20 && <p className="muted mt-2 text-sm">{copy.payerTopUpLimit}</p>}
          {[...new Set(payerTopUps.map(row => row.currency))].map(currency => {
            const players = payerTopUps.filter(row => row.currency === currency);
            return <MatchComparison key={currency} title={copy.payerTopUps + " · " + currency}
              labels={players.map(playerLink)} series={[
                { label: copy.payerPeriodAmount + " · " + currency, values: players.map(row => row.periodAmount),
                  formatted: players.map(row => money(row.periodAmount, currency)) },
                { label: copy.payerLifetimeAmount + " · " + currency, values: players.map(row => row.lifetimeAmount),
                  formatted: players.map(row => money(row.lifetimeAmount, currency)) },
              ]}>
              <div className="mt-2 overflow-x-auto">
                <table aria-label={copy.payerTopUps} className="finance-table w-full text-sm [&_th]:!whitespace-normal">
                  <thead><tr>
                    <th scope="col" className="text-left">{copy.payerName}</th>
                    <th scope="col" className="!text-right">{copy.payerPeriodAmount}</th>
                    <th scope="col" className="!text-right">{copy.payerLifetimeAmount}</th>
                  </tr></thead>
                  <tbody>{players.map(player => <tr key={player.userId + "/" + player.currency}>
                    <th scope="row" className="text-left normal-case tracking-normal">
                      {playerLink(player)}
                    </th>
                    <td className="text-right tabular-nums">{money(player.periodAmount, player.currency)}</td>
                    <td className="text-right font-semibold tabular-nums">{money(player.lifetimeAmount, player.currency)}</td>
                  </tr>)}</tbody>
                </table>
              </div>
            </MatchComparison>;
          })}
        </>}
      </details>}
    </Panel>}
    <div className="grid gap-4 xl:grid-cols-2">
      <Panel className="min-w-0">
        <h2 className="admin-section-title">{copy.cashTrend}</h2>
        {!detail ? <p className="muted mt-2 text-sm">{copy.noDetail}</p> : <>
          <div className="my-3 grid gap-2 sm:grid-cols-2">
            {paymentSuccess && <dl className="rounded-md border border-[var(--line)] p-3">
              <dt className="muted text-sm">{copy.paymentSuccess}</dt>
              <dd className="mt-1 text-xl font-semibold tabular-nums">{paymentSuccess.resolved > 0
                ? percent(paymentSuccess.successful / paymentSuccess.resolved) : "—"}</dd>
              <dd className="muted mt-1 text-xs">{paymentSuccess.resolved > 0
                ? copy.resolvedPayments(number(paymentSuccess.successful), number(paymentSuccess.resolved))
                : copy.noResolvedPayments}</dd>
              <dd className="muted mt-1 text-xs">{copy.paymentSuccessBasis}</dd>
            </dl>}
            {detail.creditPostingTime && <dl className="rounded-md border border-[var(--line)] p-3">
              <dt className="muted text-sm">{copy.creditPosting}</dt>
              <dd className="mt-1 text-xl font-semibold tabular-nums">{detail.creditPostingTime.averageSeconds == null
                ? "—" : duration(detail.creditPostingTime.averageSeconds)}</dd>
              <dd className="muted mt-1 text-xs">{detail.creditPostingTime.samples > 0
                ? copy.creditPostingSamples(number(detail.creditPostingTime.samples)) : copy.noCreditPostingSamples}</dd>
            </dl>}
          </div>
          {report.paidTotals.length === 0 && <p className="muted mt-2 text-sm">{copy.noActivity}</p>}
          {report.paidTotals.map(({ currency }) => <FinanceChart key={currency} title={copy.cashTrend + " · " + currency}
            rows={detail.paidByDay.filter(row => row.currency === currency).map(row => ({ day: row.day, values: [row.amount] }))}
            labels={[currency]} format={value => money(value, currency)}
            fromUtc={report.fromUtc} toUtc={report.toUtc} />)}
          <h3 className="mt-5 border-t border-[var(--line)] pt-3 text-sm font-semibold">{copy.statusStats}</h3>
          {detail.paymentStatuses.length === 0 ? <p className="muted mt-2 text-sm">{copy.noOrders}</p> :
            <CountReport title={copy.statusStats} category="Trạng thái" unit="đơn"
              rows={detail.paymentStatuses.map(row => [label(row.status), row.orders])} />}
        </>}
      </Panel>
      <Panel className="min-w-0">
        <h2 className="admin-section-title">{copy.topItems}</h2>
        {!itemSpending.length ? <p className="muted mt-2">{copy.noPurchases}</p> :
          <MatchComparison title={copy.topItems} labels={itemSpending.map(itemLink)}
            series={[
              { label: copy.actualCredits, values: itemSpending.map(item => item.creditsSpent),
                detail: itemSpending.map(item => label(item.category) + " · " + number(item.purchases) + " lượt mua") },
              { label: copy.count, values: itemSpending.map(item => item.purchases),
                detail: itemSpending.map(item => label(item.category) + " · " + number(item.creditsSpent) + " Credits") },
            ]}>
            <div className="mt-2 max-h-[28rem] overflow-auto" tabIndex={itemSpending.length > 8 ? 0 : undefined}>
              <table aria-label={copy.topItems} className="finance-table w-full text-sm">
                <thead className="sticky top-0 bg-[var(--panel)]"><tr className="border-b border-[var(--line)]">
                  <th scope="col" className="py-2 text-left">{copy.item}</th>
                  <th scope="col" className="hidden px-2 py-2 text-left sm:table-cell">{copy.category}</th>
                  <th scope="col" className="px-1 py-2 text-right">{copy.count}</th>
                  <th scope="col" className="py-2 text-right">{copy.actualCredits}</th>
                </tr></thead>
                <tbody>{itemSpending.map(item => <tr key={item.itemId} className="border-b border-[var(--line)]">
                  <td className="py-2">
                    <div className="flex items-center gap-2">
                      {item.name && <span className="hidden shrink-0 sm:block"><ShopItemImage itemId={item.itemId} name={item.name} /></span>}
                      <div className="min-w-0">
                        {itemLink(item)}
                        <p className="muted mt-1 text-xs sm:hidden">{label(item.category)}</p>
                      </div>
                    </div>
                  </td>
                  <td className="muted hidden px-2 py-2 sm:table-cell">{label(item.category)}</td>
                  <td className="px-1 py-2 text-right tabular-nums">{number(item.purchases)}</td>
                  <td className="py-2 text-right tabular-nums">{number(item.creditsSpent)}</td>
                </tr>)}</tbody>
              </table>
            </div>
          </MatchComparison>}
      </Panel>
    </div>
    {detail && <WalletSummary report={report} detail={detail}
      walletHref={"/admin/wallet-transactions" + queryString(filters)} />}
    <Panel>
      <details id="nguoi-choi-chua-mua">
        <summary className="admin-link cursor-pointer text-sm font-semibold">{copy.withoutPurchase} · {number(report.withoutPurchaseCount)}</summary>
        {!report.withoutPurchaseCount ? <p className="muted mt-2 text-sm">{copy.noPlayers}</p> : <>
          {report.withoutPurchaseCount > report.withoutPurchase.length &&
            <p className="muted mt-2 text-sm">{copy.playerLimit(report.withoutPurchaseCount)}</p>}
          <ul className="mt-2 divide-y divide-[var(--line)]">{report.withoutPurchase.map(player =>
            <li key={player.userId} className="flex flex-wrap items-center justify-between gap-x-4 gap-y-1 py-3">
              <Link className="admin-link break-words font-medium" href={"/admin/finance" + queryString({ days, userId: player.userId })}>{player.username}</Link>
              <p className="muted text-sm">{copy.topUpThisPeriod} {number(player.creditsAdded)} Credits · {copy.balance} {number(player.balance)} Credits</p>
            </li>)}</ul>
        </>}
      </details>
    </Panel>
  </div>;
}

export default async function FinancePage({ searchParams }: { searchParams: Promise<SearchParams> }) {
  const raw = await searchParams;
  const { days } = financeOptions(raw);
  const copy = financeCopy;
  const requestedUser = param(raw.userId);
  const userId = reference.test(requestedUser) ? requestedUser : "";
  const user = userId ? await adminApi.user(userId).catch((error: unknown) => {
    if (error instanceof BackendApiError && error.status === 404) return null;
    throw error;
  }) : null;
  return <div>
    <div className="mb-3 flex flex-wrap items-start justify-between gap-3 sm:mb-0">
      <PageHeader title={copy.detail} description={user?.displayName || user?.username || (userId ? copy.missingPlayer : undefined)} />
      <FinancePeriod path="/admin/finance" days={days} userId={userId} />
    </div>
    {userId && <Link className="admin-link mb-4 inline-block text-sm"
      href={"/admin/finance" + queryString({ days })}>{copy.clearUser}</Link>}
    <Suspense key={`${userId}:${days}`} fallback={<Panel><p role="status">{copy.loading}</p></Panel>}>
      <FinanceReport days={days} userId={userId} />
    </Suspense>
  </div>;
}
