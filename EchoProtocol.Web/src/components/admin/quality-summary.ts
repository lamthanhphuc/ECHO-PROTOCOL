import type { AdminGameQualityBuild } from "@/lib/types/admin";

const decimal = new Intl.NumberFormat("vi-VN", { maximumFractionDigits: 1 });

export function perSample(numerator: number, denominator: number) {
  return denominator > 0 && numerator >= 0 && Number.isFinite(numerator) ? numerator / denominator : null;
}

export function measure(numerator: number, denominator: number, unit: string) {
  const value = perSample(numerator, denominator);
  return value == null ? "—" : decimal.format(value) + " " + unit;
}

export function fps(frames: number, milliseconds: number) {
  return measure(frames * 1000, milliseconds, "FPS");
}

export function qualitySummary(builds: AdminGameQualityBuild[]) {
  const sum = (field: keyof Pick<AdminGameQualityBuild, "hostFrames" | "hostMilliseconds" | "clientFrames"
    | "clientMilliseconds" | "pingSamples" | "pingMilliseconds" | "joinAttempts" | "joinFailures"
    | "createFailures" | "matchInterruptions" | "reconnectFailures">) =>
    builds.reduce((total, build) => total + (build[field] ?? NaN), 0);
  const pingCount = sum("pingSamples");
  return {
    sum, pingCount, roomAttempts: sum("joinAttempts"), roomFailures: sum("joinFailures"),
    hostFps: fps(sum("hostFrames"), sum("hostMilliseconds")),
    clientFps: fps(sum("clientFrames"), sum("clientMilliseconds")),
    averagePing: measure(sum("pingMilliseconds"), pingCount, "ms"),
  };
}
