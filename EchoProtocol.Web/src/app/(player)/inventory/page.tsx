import { PlayerRefresh } from "@/components/player/player-refresh";
import { StatusBadge } from "@/components/ui/status-badge";
import Link from "next/link";
import { ShopItemImage } from "@/components/ui/shop-item-image";
import Image from "next/image";
import { formatAdminDate, formatNumber } from "@/lib/utils/format";
import { PreferredLoadout } from "@/components/player/preferred-loadout";
import { PageHeader, Panel } from "@/components/ui/panel";
import { playerApi } from "@/lib/api/server-api";
import { catalogCategories, inventorySources } from "@/lib/types/commerce";
import { shopItemLabel } from "@/lib/utils/game-labels";

export default async function InventoryPage({ searchParams }: { searchParams: Promise<{ source?: string }> }) {
  const purchased = (await searchParams).source === "purchased";
  const [{ items }, loadout] = await Promise.all([playerApi.inventory(), playerApi.loadout()]);
  const active = items.filter((item) => item.isUsable !== false);
  const visible = purchased ? items.filter((item) => item.source === "PURCHASE" || item.source === "PAYMENT") : items;
  const equipped = new Set([loadout.character, loadout.outfit, loadout.pet, loadout.petSkin, ...loadout.teamTools].map((item) => item?.itemId));
  return <>
    <div className="flex flex-wrap items-start justify-between gap-x-3">
      <PageHeader title="Kho đồ" />
      <PlayerRefresh />
    </div>
    <Link href="/shop" className="button button-secondary mb-4">Mở cửa hàng</Link>
    <nav className="mb-4 flex flex-wrap gap-3" aria-label="Nguồn vật phẩm">
      <Link className="button button-secondary" aria-current={!purchased ? "page" : undefined} href="/inventory">Tất cả</Link>
      <Link className="button button-secondary" aria-current={purchased ? "page" : undefined} href="/inventory?source=purchased">Đã mua</Link>
    </nav>
    <Panel>
      {!purchased && <div className="mb-4 flex items-center gap-3">
        <Image src="/media/astronaut.webp" alt="" width={48} height={48} className="object-cover" />
        <span>Astronaut · Mặc định{!loadout.character && " · Đang dùng"}</span>
      </div>}
      {visible.length ? <ul className="divide-y divide-[var(--line)]">
        {visible.map((item) => <li key={item.itemId} className="flex flex-wrap justify-between gap-3 py-3">
          <div className="flex min-w-0 flex-1 items-start gap-3">
            <ShopItemImage itemId={item.itemId} name={shopItemLabel(item.itemId, item.itemName)} />
            <div className="min-w-0 break-words">
            <p className="flex flex-wrap items-center gap-2">{shopItemLabel(item.itemId, item.itemName)}{equipped.has(item.itemId) && <StatusBadge status="ACTIVE" label="Đang dùng" />}</p>
            <p className="muted text-sm">{catalogCategories[item.category] ?? item.category}{item.source && ` · ${inventorySources[item.source] ?? item.source}`}
              {item.acquiredAtUtc && ` · ${formatAdminDate(item.acquiredAtUtc)}`}</p></div></div>
          <div className="text-sm">{item.expiresAtUtc && <p className="flex flex-wrap items-center gap-2">
              <StatusBadge status={item.isUsable === false ? "EXPIRED" : "ACTIVE"} label={item.isUsable === false ? undefined : "Còn hiệu lực"} />
              <time dateTime={item.expiresAtUtc}>{item.isUsable === false ? "Lúc " : "Dùng đến "}{formatAdminDate(item.expiresAtUtc)}</time>
            </p>}
            {item.pricePaid != null && <p>{formatNumber(item.pricePaid)} Credits</p>}
            {item.walletTransactionId && <Link className="admin-link" href={`/wallet/ledger/${item.walletTransactionId}`}>Xem giao dịch</Link>}
            {item.paymentOrderId && <Link className="admin-link" href={`/wallet/history/${item.paymentOrderId}`}>Xem đơn thanh toán</Link>}
          </div>
        </li>)}
      </ul> : <p className="muted">{purchased ? "Bạn chưa mua vật phẩm nào."
        : "Chưa có vật phẩm bổ sung. Astronaut là nhân vật mặc định có sẵn cho mọi tài khoản."}</p>}
    </Panel>
    <Panel className="mt-4"><PreferredLoadout key={loadout.revision} items={active} loadout={loadout} /></Panel>
  </>;
}
