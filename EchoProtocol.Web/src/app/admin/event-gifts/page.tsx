import { Suspense } from "react";
import { EventGiftsPanel } from "@/components/admin/event-gifts-panel";
import { financeOptions } from "@/components/admin/finance-copy";
import { EventPromotionHeader, EventPromotionUnavailable } from "@/components/admin/event-promotion-navigation";
import { adminApi } from "@/lib/api/server-api";
import { BackendApiError } from "@/lib/errors";
import type { SearchParams } from "@/lib/types/common";

export default function EventGiftsPage({ searchParams }: { searchParams: Promise<SearchParams> }) {
  return <>
    <EventPromotionHeader active="/admin/event-gifts" />
    <Suspense fallback={<p role="status" className="muted">Đang tải danh sách phát quà…</p>}>
      <Gifts searchParams={searchParams} />
    </Suspense>
  </>;
}

async function Gifts({ searchParams }: { searchParams: Promise<SearchParams> }) {
  const { days } = financeOptions(await searchParams);
  function onApiError(error: unknown) {
    if (!(error instanceof BackendApiError)) throw error;
    return null;
  }
  const report = await adminApi.eventGiftReport(days).catch(onApiError);
  if (report) return <EventGiftsPanel gifts={report.gifts} report={report} days={days} />;
  const gifts = await adminApi.eventGifts().catch(onApiError);
  return gifts ? <EventGiftsPanel gifts={gifts} report={null} days={days} /> : <EventPromotionUnavailable name="danh sách phát quà" />;
}
