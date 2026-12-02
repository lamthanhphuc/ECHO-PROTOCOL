import { redirect } from "next/navigation";
import type { SearchParams } from "@/lib/types/common";
import { param, queryString } from "@/lib/utils/format";

export default async function SalvageRulesRedirect({ searchParams }: { searchParams: Promise<SearchParams> }) {
  const query = await searchParams;
  redirect(`/admin/remote-fixed${queryString({ mapId: "Salvage_SciFi", version: param(query.version), page: param(query.page) })}`);
}
