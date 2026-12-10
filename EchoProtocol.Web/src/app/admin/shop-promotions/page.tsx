import { Suspense } from "react";
import { PromotionsPanel } from "@/components/admin/shop-promotions-panel";
import { EventPromotionHeader, EventPromotionUnavailable } from "@/components/admin/event-promotion-navigation";
import { adminApi } from "@/lib/api/server-api";
import { BackendApiError } from "@/lib/errors";

export default function ShopPromotionsPage() {
  return <>
    <EventPromotionHeader active="/admin/shop-promotions" />
    <Suspense fallback={<p role="status" className="muted">Đang tải danh sách ưu đãi…</p>}>
      <Promotions />
    </Suspense>
  </>;
}

async function Promotions() {
  const data = await adminApi.shopPromotions().catch((error: unknown) => {
    if (!(error instanceof BackendApiError)) throw error;
    return null;
  });
  return data ? <PromotionsPanel data={data} /> : <EventPromotionUnavailable name="danh sách ưu đãi" />;
}
