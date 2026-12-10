import { listReturnHref, param } from "@/lib/utils/format";
import { MatchDetailContent } from "@/components/admin/match-detail";

export default async function MatchDetailPage({ params, searchParams }: {
  params: Promise<{ matchId: string }>;
  searchParams: Promise<{ from?: string | string[] }>;
}) {
  const { matchId } = await params;
  const { from } = await searchParams;
  const jobsPath = "/admin/matches/profile-jobs";
  const fromJobs = param(from) === jobsPath || param(from).startsWith(jobsPath + "?");
  const listHref = listReturnHref(fromJobs ? jobsPath : "/admin/matches", from);
  return <MatchDetailContent matchId={matchId}
    backHref={listHref === "/admin/matches" ? "/admin/matches?tab=matches" : listHref} fromJobs={fromJobs} />;
}
