import { AnnouncementsPanel } from "@/components/admin/timed-content-panels";
import { PageHeader } from "@/components/ui/panel";
import { adminApi } from "@/lib/api/server-api";
import { BackendApiError } from "@/lib/errors";
import type { SearchParams } from "@/lib/types/common";
import { param } from "@/lib/utils/format";

export default async function AnnouncementsPage({ searchParams }: { searchParams: Promise<SearchParams> }) {
  const create = param((await searchParams).create) === "1";
  const [announcements, gifts] = await Promise.all([
    adminApi.announcements(),
    adminApi.eventGifts().catch((error: unknown) => {
      if (!(error instanceof BackendApiError)) throw error;
      return null;
    }),
  ]);
  return <>
    <PageHeader title="Thông báo trong game" description="Hiển thị trên màn hình chính và phòng chờ." />
    <AnnouncementsPanel announcements={announcements} gifts={gifts} create={create} />
  </>;
}
