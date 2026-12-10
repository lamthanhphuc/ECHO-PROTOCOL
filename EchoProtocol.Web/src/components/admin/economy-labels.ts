export const economyCategories: Record<string, string> = {
  CHARACTER: "Nhân vật", CHARACTER_OUTFIT: "Trang phục nhân vật", TEAM_TOOL: "Dụng cụ đội",
  PET: "Thú cưng", PET_SKIN: "Ngoại hình thú cưng",
};

export const rewardPolicies = {
  REWARD_V1: "Thưởng cơ bản",
  REWARD_V2: "Thưởng theo đóng góp",
  REWARD_V3: "Thưởng theo đóng góp, bản đồ và độ khó",
} as const;

const historicalPolicies: Record<string, string> = {
  ...rewardPolicies, SALVAGE_REWARD_V1: "Thu hồi · Theo cấp", SALVAGE_DAILY_V2: "Thu hồi · Theo ngày",
};

export function rewardPolicyLabel(value?: string | null) {
  return value ? historicalPolicies[value] ?? "Quy tắc chưa xác định" : "Chưa ghi nhận phiên bản";
}
