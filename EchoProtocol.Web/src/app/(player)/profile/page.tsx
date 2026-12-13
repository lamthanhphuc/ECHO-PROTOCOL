import { PlayerRefresh } from "@/components/player/player-refresh";
import Link from "next/link";
import { playerApi } from "@/lib/api/server-api";
import { formatNumber } from "@/lib/utils/format";
import { PageHeader, Panel } from "@/components/ui/panel";
import { PlayerLevelProgress } from "@/components/player/player-level-progress";
import { ProfileAvatar } from "@/components/player/profile-avatar";
import { ProgressionCosmetics } from "@/components/player/progression-cosmetics";

export const metadata = { title: "Hồ sơ" };

export default async function ProfilePage() {
  const profile = await playerApi.profile();
  const unlocks = profile.levelUnlocks ?? [];
  const nextLevel = Math.min(...unlocks.filter(item => !item.owned && item.requiredLevel > profile.level).map(item => item.requiredLevel));
  const nextUnlocks = unlocks.filter(item => !item.owned && item.requiredLevel === nextLevel);
  return <>
    <div className="flex flex-wrap items-start justify-between gap-x-3">
      <PageHeader title="Hồ sơ" />
      <PlayerRefresh />
    </div>
    <div className="grid max-w-4xl gap-4">
      <Panel>
        <ProfileAvatar displayName={profile.displayName} />
        <h2 className="mb-2 text-xl font-semibold">Cấp {profile.level}</h2>
        <PlayerLevelProgress profile={profile} />
      </Panel>

      {unlocks.length > 0 && <Panel>
        <h2 className="font-semibold">Quyền mua theo cấp</h2>
        {nextUnlocks.length > 0 ? <div className="mt-2 space-y-1">
          <p className="muted text-sm">Mốc tiếp theo · Cấp {nextLevel}</p>
          <ul className="space-y-1">{nextUnlocks.map(item => <li key={item.itemId}>
            {item.itemName} <span className="muted text-sm">· Còn {formatNumber(item.experienceRemaining)} XP</span>
          </li>)}</ul>
          <p className="muted text-sm">Đủ cấp sẽ mở quyền mua bằng Credits trong Cửa hàng.</p>
        </div> : <p className="muted mt-2 text-sm">Bạn đã mở hết quyền mua theo cấp hiện có.</p>}
        <details className="mt-3 border-t border-[var(--line)] pt-2">
          <summary className="text-sm font-semibold">Tất cả mốc quyền mua</summary>
          <ul className="mt-2 divide-y divide-[var(--line)]">
            {unlocks.map(item => <li key={item.itemId} className="py-2 text-sm">
              <p>{item.itemName} · Cấp {item.requiredLevel}</p>
              <p className="muted">{item.owned ? "Đã sở hữu" : profile.level >= item.requiredLevel ? "Đã mở quyền mua" : `Còn ${formatNumber(item.experienceRemaining)} XP`}</p>
            </li>)}
          </ul>
        </details>
        <Link className="admin-link mt-2 inline-block text-sm" href="/shop">Mở cửa hàng</Link>
      </Panel>}

      <ProgressionCosmetics initial={profile.cosmeticRewards ?? []} level={profile.level} />

      <details className="panel rounded-lg p-5">
        <summary className="font-semibold">Thống kê hồ sơ</summary>
        <dl className="mt-3 grid gap-3 sm:grid-cols-3">
          <div><dt className="muted text-sm">Tổng XP đã kiếm</dt><dd>{formatNumber(profile.lifetimeExperiencePoints ?? profile.experiencePoints)}</dd></div>
          <div><dt className="muted text-sm">Số trận</dt><dd>{formatNumber(profile.totalMatches)}</dd></div>
          <div><dt className="muted text-sm">Trận thắng</dt><dd>{formatNumber(profile.totalWins)}</dd></div>
        </dl>
      </details>
    </div>
  </>;
}
