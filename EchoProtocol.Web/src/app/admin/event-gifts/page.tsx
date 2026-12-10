import { Suspense } from "react";
import { EventGiftsPanel } from "@/components/admin/event-gifts-panel";
import { EventPromotionHeader, EventPromotionUnavailable } from "@/components/admin/event-promotion-navigation";
import { adminApi } from "@/lib/api/server-api";
import { BackendApiError } from "@/lib/errors";

export default function EventGiftsPage() {
  return <>
    <EventPromotionHeader active="/admin/event-gifts" />
    <Suspense fallback={<p role="status" className="muted">Đang tải danh sách phát quà…</p>}>
      <Gifts />
    </Suspense>
  </>;
}

async function Gifts() {
  const gifts = await adminApi.eventGifts().catch((error: unknown) => {
    if (!(error instanceof BackendApiError)) throw error;
    return null;
  });
  return gifts ? <EventGiftsPanel gifts={gifts} /> : <EventPromotionUnavailable name="danh sách phát quà" />;
}
