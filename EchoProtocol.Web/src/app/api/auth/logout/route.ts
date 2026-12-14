import { sameOrigin } from "@/lib/api/origin";
import { NextResponse } from "next/server";
import { backendRequest } from "@/lib/api/backend-client";
import { BackendApiError } from "@/lib/errors";
import { getAccessToken, getSession, sessionCookieName } from "@/lib/auth/session";

export async function POST(request: Request): Promise<NextResponse> {
  if (!sameOrigin(request)) return NextResponse.json({ success: false, errorCode: "FORBIDDEN" }, { status: 403 });
  let location = "/login";
  if ((await getSession())?.role === "ADMIN") {
    try {
      await backendRequest("/api/auth/logout-current", { method: "POST", token: await getAccessToken(), timeoutMs: 4000 });
    } catch (error) {
      if (!(error instanceof BackendApiError && error.status === 401)) location += "?logout=local";
    }
  }
  const response = new NextResponse(null, { status: 303, headers: { Location: location } });
  response.cookies.set(sessionCookieName, "", {
    httpOnly: true,
    secure: process.env.NODE_ENV === "production",
    sameSite: "lax",
    path: "/",
    maxAge: 0,
  });
  return response;
}
