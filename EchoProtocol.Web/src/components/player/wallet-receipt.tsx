import Link from "next/link";
import { ShopItemImage } from "@/components/ui/shop-item-image";
import { CopyReference } from "@/components/admin/copy-reference";
import { Panel } from "@/components/ui/panel";
import { statusLabel } from "@/components/ui/status-badge";
import { walletTypes, type WalletDetail } from "@/lib/types/commerce";
import { formatAdminDate, formatMoney, formatNumber, paymentProductLabel, queryString } from "@/lib/utils/format";
import { difficultyLabel, mapLabel, shopItemLabel } from "@/lib/utils/game-labels";

export function WalletReceipt({ detail, admin = false }: { detail: WalletDetail; admin?: boolean }) {
  const { entry, match, payment, adminGrant } = detail;
  const purchase = entry.purchase;
  return <Panel>
    <dl className="grid gap-3 sm:grid-cols-2 [&_dt]:muted">
      <div><dt>Loại giao dịch</dt><dd>{walletTypes[entry.type] ?? "Giao dịch khác"}</dd></div>
      <div><dt>Thời gian</dt><dd>{formatAdminDate(entry.createdAtUtc)}</dd></div>
      <div><dt>Thay đổi</dt><dd>{entry.amount > 0 ? "+" : ""}{formatNumber(entry.amount)} Credits</dd></div>
      <div><dt>Số dư</dt><dd>{formatNumber(entry.balanceBefore)} → {formatNumber(entry.balanceAfter)} Credits</dd></div>
      {admin && <div><dt>Người dùng</dt><dd><Link className="admin-link" href={"/admin/users/" + entry.userId}>Xem tài khoản</Link></dd></div>}
    </dl>
    {admin && adminGrant && <div className="mt-5 border-t border-[var(--line)] pt-4">
      <h2 className="text-lg font-semibold">Thông tin cấp Credits</h2>
      <p className="break-words">{adminGrant.reason}</p>
      <p className="muted text-sm">Người cấp · {adminGrant.adminUserId
        ? <Link className="admin-link" href={"/admin/users/" + adminGrant.adminUserId}>{adminGrant.adminUsername ?? "Xem tài khoản quản trị"}</Link>
        : "Chưa ghi nhận"}</p>
    </div>}
    {entry.eventGiftTitle && <div className="mt-5 border-t border-[var(--line)] pt-4">
      <h2 className="text-lg font-semibold">{entry.eventGiftTitle}</h2>
      <p>Đã nhận {formatNumber(entry.amount)} Credits từ quà sự kiện trong game.</p>
      {admin && <Link className="admin-link mt-2 inline-block" href="/admin/event-gifts">Xem quà sự kiện</Link>}
    </div>}
    {purchase && <div className="mt-5 border-t border-[var(--line)] pt-4">
      <div className="mb-2 flex items-center gap-3"><ShopItemImage itemId={purchase.shopItemId} name={shopItemLabel(purchase.shopItemId, purchase.itemName)} />
        <h2 className="text-lg font-semibold">{shopItemLabel(purchase.shopItemId, purchase.itemName)}</h2></div>
      <p>{formatNumber(purchase.priceAtPurchase)} Credits · {statusLabel(purchase.status)}</p>
      {purchase.originalPriceAtPurchase != null && <p className="mt-2 text-sm">
        Ưu đãi giờ vàng · Giá gốc {formatNumber(purchase.originalPriceAtPurchase)} Credits · Giảm {formatNumber(purchase.originalPriceAtPurchase - purchase.priceAtPurchase)} Credits · Đã trả {formatNumber(purchase.priceAtPurchase)} Credits
      </p>}
      {purchase.expiresAtUtc && <p className="mt-2 text-sm">Gói 24 giờ · Hết hạn lúc {formatAdminDate(purchase.expiresAtUtc)}</p>}
      {purchase.shopSaleBatchId && <p className="mt-2 text-sm break-all">Đợt bán giới hạn</p>}
      <Link className="admin-link mt-2 inline-block" href={admin
        ? `/admin/users/${encodeURIComponent(entry.userId)}` + queryString({ tab: "inventory", walletTransactionId: entry.id }) + "#inventory-item"
        : "/inventory?source=purchased"}>{admin ? "Xem vật phẩm trong kho đồ" : "Xem kho đồ"}</Link>
    </div>}
    {payment && <div className="mt-5 border-t border-[var(--line)] pt-4">
      <h2 className="text-lg font-semibold">{paymentProductLabel(payment.productReference, entry.amount)}</h2>
      <p>{formatMoney(payment.amount, payment.currency)} · {statusLabel(payment.status)}</p>
      <Link className="admin-link mt-2 inline-block" href={admin ? `/admin/payments/${payment.paymentOrderId}` : `/wallet/history/${payment.paymentOrderId}`}>Xem đơn thanh toán</Link>
    </div>}
    {match && <div className="mt-5 border-t border-[var(--line)] pt-4">
      <h2 className="text-lg font-semibold">Thưởng trận</h2>
      <p>{match.mapId ? mapLabel(match.mapId) : "—"} · {match.difficulty ? difficultyLabel(match.difficulty) : "—"} · {match.outcome === "WIN" ? "Thắng" : match.outcome === "LOSE" ? "Thua" : "Chưa rõ kết quả"}</p>
      {match.experience != null && <p>{formatNumber(match.experience)} XP</p>}
      {admin && <Link className="admin-link mt-2 inline-block" href={`/admin/matches/${match.matchId}`}>Xem chi tiết trận</Link>}
    </div>}
    <details className="mt-5 border-t border-[var(--line)] pt-4">
      <summary className="font-semibold">{admin ? "Thông tin kỹ thuật" : "Mã tra cứu giao dịch"}</summary>
      <div className="mt-3 grid gap-3 sm:grid-cols-2">
        <CopyReference label="Mã giao dịch" value={entry.id} alwaysVisible />
        <CopyReference label="Mã tham chiếu" value={entry.referenceId} alwaysVisible />
        {admin && purchase && <>
          <CopyReference label="Mã giao dịch mua" value={purchase.purchaseId} alwaysVisible />
          <CopyReference label="Mã vật phẩm" value={purchase.shopItemId} alwaysVisible />
          {purchase.shopSaleBatchId && <CopyReference label="Mã đợt bán" value={purchase.shopSaleBatchId} alwaysVisible />}
          {purchase.shopPromotionId && <CopyReference label="Mã ưu đãi" value={purchase.shopPromotionId} alwaysVisible />}
        </>}
      </div>
    </details>
  </Panel>;
}
