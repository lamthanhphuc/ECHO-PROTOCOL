import "server-only";
import { redirect } from "next/navigation";
import { headers } from "next/headers";
import { withPlayerReturn } from "./player-return";
import { backendRequest } from "@/lib/api/backend-client";
import { getAccessToken } from "./session";
import { BackendApiError } from "@/lib/errors";

export async function agreementStatus() {
  try {
    return await backendRequest<{ accepted: boolean; bundleVersion: string; contentSha256: string }>(
      "/api/agreements/status", { token: await getAccessToken() });
  } catch (error) {
    if (error instanceof BackendApiError && error.status === 401) redirect(withPlayerReturn("/login?expired=1", (await headers()).get("x-echo-player-return")));
    throw error;
  }
}

export async function requireCurrentAgreement() {
  const status = await agreementStatus();
  if (!status.accepted) redirect(withPlayerReturn("/agreements", (await headers()).get("x-echo-player-return")));
}
