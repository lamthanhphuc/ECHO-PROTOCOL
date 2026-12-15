import type { SearchParams } from "@/lib/types/common";

export const operationLabels: Record<string, string> = {
  inProgress: "Đang chơi",
  expired: "Hết hạn, chưa có kết quả",
  unclassified: "Chưa rõ trạng thái",
};

export const maps = ["SciFi", "Scene_A", "Scene_B", "Salvage_SciFi"];
export const difficulties = ["EASY", "NORMAL", "HARD"];

export function matchFilters(params: SearchParams) {
  const map = typeof params.map === "string" && maps.includes(params.map) ? params.map : "";
  const difficulty = typeof params.difficulty === "string" && difficulties.includes(params.difficulty) ? params.difficulty : "";
  return { map, difficulty };
}

export function qualityFilters(params: SearchParams) {
  const version = typeof params.version === "string" && /^[a-zA-Z0-9._+-]{1,32}$/.test(params.version) ? params.version : "";
  const build = typeof params.build === "string"
    && /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(params.build) ? params.build.toLowerCase() : "";
  return { version, build };
}
