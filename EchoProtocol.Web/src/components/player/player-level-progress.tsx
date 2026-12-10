import type { PlayerProfile } from "@/lib/types/player";
import { formatNumber } from "@/lib/utils/format";

export function PlayerLevelProgress({ profile }: { profile: PlayerProfile }) {
  const { level, levelCap, experienceInLevel, experienceRequiredForNextLevel } = profile;
  if (levelCap > 0 && level >= levelCap) return <p className="muted text-sm">Đã đạt cấp tối đa</p>;
  if (!(experienceRequiredForNextLevel > 0) || !(experienceInLevel >= 0)) {
    return <p className="muted text-sm">Chưa có dữ liệu tiến độ lên cấp.</p>;
  }
  const remaining = Math.max(0, experienceRequiredForNextLevel - experienceInLevel);
  return <div className="min-w-0 space-y-2">
    <p className="text-sm">Còn <strong>{formatNumber(remaining)} XP</strong> để lên cấp {level + 1}</p>
    <progress className="block h-2 w-full accent-red-700" aria-label="Tiến độ lên cấp"
      max={experienceRequiredForNextLevel} value={Math.min(experienceInLevel, experienceRequiredForNextLevel)} />
    <p className="muted text-xs">{formatNumber(experienceInLevel)} / {formatNumber(experienceRequiredForNextLevel)} XP trong cấp này</p>
  </div>;
}
