import { playerApi } from "@/lib/api/server-api";
import { formatNumber } from "@/lib/utils/format";
import { PageHeader, StatCard } from "@/components/ui/panel";

export const metadata = { title: "Tổng quan" };

export default async function DashboardPage() {
  const profile = await playerApi.profile();
  return <>
    <PageHeader title="Tổng quan" />
    <div className="grid gap-4 sm:grid-cols-2 xl:grid-cols-4">
      <StatCard label="Số dư" value={`${formatNumber(profile.walletBalance)} xu`} />
      <StatCard label="Cấp độ" value={profile.level} detail={`${formatNumber(profile.experiencePoints)} điểm kinh nghiệm`} />
      <StatCard label="Số trận" value={formatNumber(profile.totalMatches)} />
      <StatCard label="Trận thắng" value={formatNumber(profile.totalWins)} />
    </div>
  </>;
}
