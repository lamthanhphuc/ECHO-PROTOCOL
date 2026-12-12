import { StatusBadge } from "@/components/ui/status-badge";
import Link from "next/link";
import { ShopItemImage } from "@/components/ui/shop-item-image";
import { ShopCategoryFilter } from "@/components/player/shop-category-filter";
import { RefreshCatalogAt, RentalTimeLeft, ShopBuyButton, ShopOfferCountdown } from "@/components/player/shop-buy-button";
import { Pagination } from "@/components/ui/pagination";
import { PageHeader, Panel } from "@/components/ui/panel";
import { playerApi } from "@/lib/api/server-api";
import { catalogCategories } from "@/lib/types/commerce";
import { formatNumber } from "@/lib/utils/format";
import { isCamouflageDevice, shopItemLabel } from "@/lib/utils/game-labels";

export default async function ShopPage({ searchParams }: { searchParams: Promise<{ page?: string; category?: string }> }) {
  const params = await searchParams;
  const category = Object.hasOwn(catalogCategories, params.category ?? "") ? params.category! : "";
  const page = Math.min(100000, Math.max(1, parseInt(params.page ?? "", 10) || 1));
  const [catalog, inventory, profile] = await Promise.all([playerApi.catalog(page, category), playerApi.inventory(), playerApi.profile()]);
  const owned = new Map(inventory.items.filter((item) => item.isUsable !== false)
    .map((item) => [item.itemId, item]));
  return <>
    <PageHeader title="Cửa hàng" />
    <div className="mb-4 flex flex-wrap items-center gap-3">
      <div className="w-full sm:w-64"><ShopCategoryFilter category={category} /></div>
      <div className="flex flex-wrap items-center gap-3 sm:ml-auto">
        <div role="group" aria-label="Số dư Credits" className="flex items-baseline gap-2 rounded-md border border-[var(--line)] px-3 py-2">
          <span className="muted text-sm">Số dư</span>
          <strong className="tabular-nums">{formatNumber(profile.walletBalance)} Credits</strong>
        </div>
        <Link href="/inventory" className="button button-secondary">Kho đồ</Link>
      </div>
      <RefreshCatalogAt refreshAtUtc={catalog.refreshAtUtc} watchAvailability={catalog.items.some((item) => item.saleBatch || item.promotion || item.dailyRental)} />
    </div>
    {catalog.items.length === 0 && <Panel><p>Chưa có vật phẩm đang bán trong mục này.</p></Panel>}
    <div className="grid gap-4 md:grid-cols-2 xl:grid-cols-3">
      {catalog.items.map((item) => {
        const name = shopItemLabel(item.itemId, item.name);
        const description = isCamouflageDevice(item.itemId) ? "Ngụy trang trong thời gian ngắn." : item.description;
        const sale = item.saleBatch;
        const promotion = item.promotion;
        const rental = item.dailyRental;
        const holding = owned.get(item.itemId);
        const unavailable = holding ? { status: "OWNED" }
          : rental && rental.remaining <= 0 ? { status: "SOLD_OUT", label: "Hết suất hôm nay" }
          : sale && sale.state !== "OPEN" ? { status: sale.state }
          : item.parentItemId && !owned.has(item.parentItemId) ? { status: "INACTIVE", label: "Cần sở hữu vật phẩm gốc" }
          : profile.level < item.requiredLevel ? { status: "INACTIVE", label: "Cần cấp " + item.requiredLevel }
          : profile.walletBalance < item.price ? { status: "INACTIVE", label: "Không đủ Credits" } : null;
        return <Panel key={item.itemId} className="flex min-w-0 flex-col md:row-span-3 md:grid md:grid-rows-subgrid md:gap-y-0">
          <div className="space-y-2 pb-3">
            <ShopItemImage itemId={item.itemId} name={name} large />
            <p className="muted text-sm">{catalogCategories[item.category]} · Cấp {item.requiredLevel}+</p>
            <h2 className="break-words text-xl font-semibold">{name}</h2>
            {description && <p className="muted mt-2 text-sm">{description}</p>}
          </div>

          <div className="flex flex-wrap items-center justify-between gap-x-4 gap-y-2 border-t border-[var(--line)] pt-3">
            <p className="flex flex-wrap items-baseline gap-x-2 tabular-nums">
              {promotion && <><s className="muted text-sm">{formatNumber(promotion.originalPrice)}</s>{" → "}</>}
              <strong className="text-lg text-white">{formatNumber(item.price)} Credits</strong>
            </p>
            {holding?.expiresAtUtc ? <RentalTimeLeft key={holding.expiresAtUtc} expiresAtUtc={holding.expiresAtUtc} />
              : unavailable ? <StatusBadge {...unavailable} />
              : <ShopBuyButton item={{ ...item, name }} />}
          </div>
          <div className="muted space-y-1 text-sm tabular-nums empty:hidden">
            {promotion && <p className="mt-2">
              <ShopOfferCountdown key={promotion.endsAtUtc} untilUtc={promotion.endsAtUtc} label="Giờ vàng còn" />
            </p>}
            {rental && <p className="mt-2">
              Gói 24 giờ · Còn {formatNumber(rental.remaining)} / {formatNumber(rental.quantity)} suất hôm nay ·{" "}
              <ShopOfferCountdown key={rental.resetsAtUtc} untilUtc={rental.resetsAtUtc} label="Suất mới sau" />
            </p>}
            {sale && (sale.state === "UPCOMING" || sale.state === "OPEN" || sale.state === "SOLD_OUT") &&
              <p className="mt-2">
                {sale.state === "UPCOMING"
                  ? <ShopOfferCountdown key={sale.startsAtUtc} untilUtc={sale.startsAtUtc} label="Mở sau" />
                  : <>Còn {formatNumber(sale.remaining)} / {formatNumber(sale.quantity)} suất ·{" "}
                    <ShopOfferCountdown key={sale.endsAtUtc} untilUtc={sale.endsAtUtc} label="Đợt bán còn" />
                  </>}
              </p>}
          </div>
        </Panel>;
      })}
    </div>
    <Pagination page={catalog.page} totalPages={catalog.totalPages} pathname="/shop" params={category ? { category } : {}} />
  </>;
}
