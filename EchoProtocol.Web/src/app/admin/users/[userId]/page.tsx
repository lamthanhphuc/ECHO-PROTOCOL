import { ShopItemImage } from "@/components/ui/shop-item-image";
import { TableRegion } from "@/components/ui/table-region";
import Link from "next/link";
import type { ReactNode } from "react";
import { PageHeader, Panel } from "@/components/ui/panel";
import { StatusBadge, statusLabel } from "@/components/ui/status-badge";
import { accountStatusLabel, playerGameActivity } from "@/components/admin/connection-evidence";
import { AdminExperienceGrant } from "@/components/admin/admin-experience-grant";
import { AdminInventoryPanel } from "@/components/admin/admin-inventory-panel";
import { AdminCreditGrant } from "@/components/admin/admin-credit-grant";
import { ModerationPanel } from "@/components/admin/moderation-panel";
import { adminApi } from "@/lib/api/server-api";
import { requireSession } from "@/lib/auth/session";
import { BackendApiError } from "@/lib/errors";
import { formatAdminDate as formatDate, formatMoney, formatNumber, paymentProductLabel, listReturnHref, param, queryString } from "@/lib/utils/format";
import type { SearchParams } from "@/lib/types/common";

function AccountField({ label, children }: { label: string; children: ReactNode }) {
  return <div className="min-w-0"><dt className="muted text-sm">{label}</dt><dd className="mt-1 break-words font-medium">{children}</dd></div>;
}

export default async function UserDetailPage({ params, searchParams }: { params: Promise<{ userId: string }>; searchParams: Promise<SearchParams> }) {
  const { userId } = await params;
  const query = await searchParams;
  const user = await adminApi.user(userId);
  const isPlayer = user.role === "PLAYER";
  const name = user.displayName || user.username;
  const sections = [
    ["overview", "Tổng quan"],
    ...(isPlayer ? [["transactions", "Giao dịch"], ["inventory", "Kho đồ"], ["ai", "Hồ sơ AI"]] : []),
    ...(isPlayer || user.walletBalance != null ? [["intervention", "Quản lý tài khoản"]] : []),
  ];
  const requestedTab = param(query.tab);
  const candidate = requestedTab || (param(query.profilePage) ? "ai" : "overview");
  const tab = sections.some(([section]) => section === candidate) ? candidate : "overview";
  const backHref = listReturnHref("/admin/users", query.from);
  const from = backHref === "/admin/users" ? "" : backHref;
  const tabHref = (section: string, profilePage?: number) =>
    "/admin/users/" + encodeURIComponent(userId) + queryString({ tab: section === "overview" ? "" : section, from, profilePage });
  const requestedPage = Number(param(query.profilePage));
  const page = Number.isInteger(requestedPage) && requestedPage >= 1 && requestedPage <= 10000 ? requestedPage : 1;
  const [history, ai, inventory, transactions, progressionResult, admin] = await Promise.all([
    tab === "intervention" && isPlayer ? adminApi.moderationHistory(userId) : Promise.resolve([]),
    tab === "ai" ? adminApi.playerAIHistory(userId, page) : Promise.resolve(null),
    tab === "inventory" ? adminApi.playerInventory(userId) : null,
    tab === "transactions" ? Promise.all([
      adminApi.payments(queryString({ userId, pageSize: 5, dateBy: "paid" })),
      adminApi.purchases(queryString({ userId, pageSize: 5 })),
    ]) : null,
    isPlayer && (tab === "overview" || tab === "intervention")
      ? adminApi.userProgression(userId).then(data => ({ data, unavailable: false })).catch(error => ({
        data: null, unavailable: !(error instanceof BackendApiError && error.status === 404),
      })) : null,
    tab === "intervention" ? requireSession("ADMIN") : null,
  ]);
  const adminNames = await adminApi.moderationAdminNames(history);
  const activity = playerGameActivity(user);
  const progression = progressionResult?.data;
  const profile = ai?.profile;
  const dimensions: Record<string, string> = { Survival: "Sinh tồn", Noise: "Tiếng ồn", Objective: "Mục tiêu", ToolUsage: "Dùng công cụ" };
  const flagged = user.isFlagged ?? (history.find((item) => item.action === "FLAG_USER" || item.action === "CLEAR_USER")?.action === "FLAG_USER");
  return <>
    <Link className="admin-link mb-5 inline-block" href={backHref}>← Người dùng</Link>
    <PageHeader title={name} description={user.username !== name ? user.username : undefined} />
    {sections.length > 1 && <nav aria-label="Mục tài khoản" className="operation-tabs">
      {sections.map(([section, label]) =>
        <Link key={section} href={tabHref(section)} aria-current={tab === section ? "page" : undefined}
          className="portal-nav-link text-sm">{label}</Link>)}
    </nav>}
    {tab === "overview" && <Panel>
      <dl className="grid grid-cols-2 gap-4 xl:grid-cols-3">
        <AccountField label="Vai trò">{statusLabel(user.role)}</AccountField>
        <AccountField label="Trạng thái tài khoản"><StatusBadge status={user.status} label={accountStatusLabel(user.status)} /></AccountField>
        <AccountField label="Ngày tạo">{formatDate(user.createdAtUtc)}</AccountField>
        {isPlayer && <>
          <AccountField label="Kết nối game"><StatusBadge status={activity.connection === "Online" ? "ACTIVE" : "UNKNOWN"} label={activity.connection} /></AccountField>
          <AccountField label="Hoạt động game gần nhất">{activity.lastActivity}</AccountField>
          <AccountField label="Số dư Credits">{formatNumber(user.walletBalance)}</AccountField>
          <AccountField label="Cấp độ">{formatNumber(progression?.profile.level ?? user.level)}</AccountField>
          <AccountField label="XP">{progressionResult?.unavailable ? "Chưa tải được" : formatNumber(progression?.profile.experiencePoints)}</AccountField>
          <AccountField label="Thắng / Tổng số trận">
            {user.totalMatches == null || user.totalWins == null ? "—" : `${formatNumber(user.totalWins)} / ${formatNumber(user.totalMatches)}`}
          </AccountField>
        </>}
      </dl>
      {isPlayer && <Link className="admin-link mt-4 inline-block text-sm"
        href={"/admin/matches" + queryString({ userId })}>Xem trận liên quan</Link>}
      <details className="muted mt-4 text-sm">
        <summary className="cursor-pointer">Chi tiết kỹ thuật</summary>
        <p className="mt-1 break-all">Mã người dùng · {user.userId}</p>
      </details>
    </Panel>}

    {tab === "ai" && ai && <Panel>
      <h2 id="ai-history" className="admin-section-title mb-2">Hồ sơ AI và lịch sử điểm</h2>
      {profile ? <>
        <details className="muted mb-2 text-sm"><summary>Chi tiết kỹ thuật</summary><p>Công thức {profile.profileFormulaVersion} · Lần cập nhật {profile.profileRevision}</p></details>
        <ul className="mb-3 grid gap-2 text-sm sm:grid-cols-2">
          {([
            ["Sinh tồn", profile.survivalScore, profile.survivalStatus, profile.survivalSampleCount],
            ["Tiếng ồn", profile.noiseScore, profile.noiseStatus, profile.noiseSampleCount],
            ["Mục tiêu", profile.objectiveScore, profile.objectiveStatus, profile.objectiveSampleCount],
            ["Dùng công cụ", profile.toolUsageScore, profile.toolUsageStatus, profile.toolUsageSampleCount],
          ] as const).map(([label, score, status, count]) => <li key={label}>{label} · {count > 0 ? score ?? "—" : "—"} · {status === "Active" ? "Đủ dữ liệu" : "Đang thu thập dữ liệu"}</li>)}
        </ul>
      </> : <p className="muted mb-2 text-sm">Chưa đủ dữ liệu để có hồ sơ AI.</p>}
      {ai.rows.length === 0 ? <p className="muted text-sm">Chưa có điểm từ trận đấu.</p> : <TableRegion label="Điểm hồ sơ AI theo trận"><table aria-label="Điểm hồ sơ AI theo trận">
        <thead><tr><th scope="col">Trận</th><th scope="col">Chỉ số</th><th scope="col">Điểm</th><th scope="col">Đóng góp</th></tr></thead>
        <tbody>{ai.rows.map((row) => <tr key={row.id}>
          <td><Link className="admin-link" href={`/admin/matches/${row.matchId}`}>{formatDate(row.matchEndTs)}</Link></td>
          <td>{dimensions[row.dimension] ?? "Chỉ số khác"}</td><td>{row.score}</td>
          <td>{row.status === "Contributing" ? "Đang tính" : "Đã rút"}{row.retractionReason && <details className="muted text-xs"><summary>Chi tiết kỹ thuật</summary><code className="break-all">{row.retractionReason}</code></details>}
            {profile && row.profileLineageId !== profile.profileLineageId && " · Hồ sơ phiên bản trước"}</td>
        </tr>)}</tbody>
      </table></TableRegion>}
      {(page > 1 || ai.hasNext) && <div className="mt-3 flex gap-3 text-sm">
        {page > 1 && <Link href={tabHref("ai", page - 1)}>Trang trước</Link>}
        <span>Trang {page}</span>
        {ai.hasNext && page < 10000 && <Link href={tabHref("ai", page + 1)}>Trang sau</Link>}
      </div>}
    </Panel>}
    {tab === "transactions" && <Panel>
      <h2 id="transactions" className="admin-section-title mb-3">Giao dịch và lịch sử</h2>
      {transactions && <div className="mb-4 grid gap-4 lg:grid-cols-2">
        <section>
          <h3 className="mb-2 font-semibold">Nạp Credits gần đây</h3>
          <ul className="divide-y divide-[var(--line)]">{transactions[0].items.map(order => <li className="py-2" key={order.paymentOrderId}>
            <Link className="admin-link" href={`/admin/payments/${order.paymentOrderId}`}>{paymentProductLabel(order.productReference, order.walletCreditAmount ?? order.creditsCredited)}</Link>
            <p className="muted text-sm">{formatMoney(order.amount, order.currency)} · {order.creditsCredited == null ? "Chờ cộng Credits" : formatNumber(order.creditsCredited) + " Credits đã cộng"}</p>
          </li>)}</ul>
          {transactions[0].items.length === 0 && <p className="muted text-sm">Chưa có lượt nạp.</p>}
        </section>
        <section>
          <h3 className="mb-2 font-semibold">Vật phẩm đã mua gần đây</h3>
          <ul className="divide-y divide-[var(--line)]">{transactions[1].items.map(purchase => <li className="flex items-center gap-3 py-2" key={purchase.purchaseId}>
            <ShopItemImage itemId={purchase.shopItemId} name={purchase.shopItemName} />
            <div><p>{purchase.shopItemName}</p><p className="muted text-sm">{formatNumber(purchase.priceAtPurchase)} Credits</p></div>
          </li>)}</ul>
          {transactions[1].items.length === 0 && <p className="muted text-sm">Chưa có vật phẩm đã mua.</p>}
        </section>
      </div>}
      <div className="grid gap-3 sm:grid-cols-2">
        <Link className="button button-secondary" href={`/admin/finance?userId=${user.userId}`}>Tổng quan nạp và chi tiêu</Link>
        <Link className="button button-secondary" href={`/admin/matches?tab=matches&userId=${user.userId}`}>Xem trận của người chơi</Link>
        <Link className="button button-secondary" href={`/admin/payments?userId=${user.userId}`}>Thanh toán</Link>
        <Link className="button button-secondary" href={`/admin/wallet-transactions?userId=${user.userId}`}>Lịch sử số dư</Link>
        <Link className="button button-secondary" href={`/admin/purchases?userId=${user.userId}`}>Giao dịch mua</Link>
      </div>
    </Panel>}
    {inventory && <AdminInventoryPanel key={userId} userId={userId} recipient={name} data={inventory} from={from}
      filter={param(query.inventoryFilter)} walletTransactionId={param(query.walletTransactionId)}
      inventoryItemId={param(query.inventoryItemId)} />}
    {tab === "intervention" && <div id="intervention">
      {(user.walletBalance != null || progression || progressionResult?.unavailable) && <Panel>
        <h2 className="admin-section-title mb-3">Credits và XP</h2>
        <div className="flex flex-wrap items-start gap-3">
          {user.walletBalance != null && admin && <AdminCreditGrant userId={user.userId} adminId={admin.userId}
            recipient={name} currentBalance={user.walletBalance} />}
          {progression && <AdminExperienceGrant key={userId} userId={userId} recipient={name} data={progression} />}
          {progressionResult?.unavailable && <p className="muted text-sm">Chưa tải được tiến độ XP. Hãy tải lại trang.</p>}
        </div>
      </Panel>}
      {isPlayer && <ModerationPanel key={userId} targetId={userId} targetLabel={name} account
        actions={[flagged ? "CLEAR_USER" : "FLAG_USER", user.status === "LOCKED" ? "UNLOCK_USER" : "LOCK_USER"]}
        history={history} adminNames={adminNames} />}
    </div>}
  </>;
}
