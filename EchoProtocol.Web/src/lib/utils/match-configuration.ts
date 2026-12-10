import { formatVietnamDateTime } from "./vietnam-time";

interface FixedMatchSourceInput {
  enabled: boolean;
  activeVersion?: string | null;
  snapshotJson?: string | null;
  build?: string;
  supportedBuilds: string[];
}

export const salvageBuiltinVersion = "SALVAGE-BUILTIN-DAY30";
export const salvageMap = "Salvage_SciFi";

export const configurationTabs = [
  ["current", "Cấu hình hiện hành"],
  ["versions", "Phiên bản cấu hình"],
  ["defaults", "Mặc định trong game"],
] as const;

export function configurationLabel(version?: string | null) {
  if (!version) return "—";
  const generated = /^cfg-(\d{4})(\d{2})(\d{2})(\d{2})(\d{2})(\d{2})-[a-f0-9]{32}$/i.exec(version);
  if (!generated) return version;
  const [, year, month, day, hour, minute, second] = generated;
  return "Bản cập nhật · " + formatVietnamDateTime(`${year}-${month}-${day}T${hour}:${minute}:${second}Z`);
}

export function fixedMatchSource({ enabled, activeVersion, snapshotJson, build, supportedBuilds }: FixedMatchSourceInput) {
  if (build && !supportedBuilds.includes(build)) {
    return { label: "Phiên bản game chưa được hỗ trợ" };
  }
  if (!enabled) return { label: "Mặc định trong game", detail: "Nguồn Web đang tắt." };
  if (!activeVersion) return { label: "Mặc định trong game" };

  try {
    const snapshot = JSON.parse(snapshotJson ?? "null") as { schemaVersion?: string; content?: { gameVersion?: string } } | null;
    const schema = snapshot?.schemaVersion;
    const requiredBuild = snapshot?.content?.gameVersion;
    if (schema !== "RFB-1" && schema !== "RFB-2") {
      return { label: "Chưa xác định nguồn", detail: "Máy chủ không hỗ trợ định dạng của bản Web này." };
    }
    if (build && requiredBuild && build !== requiredBuild &&
      (requiredBuild === "0.1.0" || supportedBuilds.includes(requiredBuild))) {
      return { label: "Mặc định trong game", detail: "Bản Web dành cho phiên bản " + requiredBuild + "." };
    }
    if (requiredBuild && !supportedBuilds.includes(requiredBuild)) {
      return { label: "Bản Web không tương thích", detail: "Bản Web yêu cầu phiên bản " + requiredBuild + "." };
    }
    if (schema === "RFB-2") {
      return {
        label: build ? "Dùng cấu hình Web" : "Cần đối chiếu phiên bản",
        detail: build
          ? "Game chưa hỗ trợ tùy chỉnh từ Web sẽ dùng mặc định."
          : (requiredBuild ? "Bản Web dành cho phiên bản " + requiredBuild + ". " : "") + "Chọn phiên bản game để đối chiếu.",
      };
    }
    return {
      label: requiredBuild && !build ? "Cần đối chiếu phiên bản" : "Dùng cấu hình Web",
      detail: requiredBuild ? "Bản Web dành cho phiên bản " + requiredBuild + "." : undefined,
    };
  } catch {
    return { label: "Chưa xác định nguồn", detail: "Không đọc được cấu hình Web." };
  }
}
