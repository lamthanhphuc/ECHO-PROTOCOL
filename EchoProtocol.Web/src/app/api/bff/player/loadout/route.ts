import { NextResponse } from "next/server";
import { backendRequest } from "@/lib/api/backend-client";
import { getAccessToken, getSession } from "@/lib/auth/session";
import { routeErrorResponse, routeSuccessResponse } from "@/lib/api/route-response";

export async function POST(request: Request) {
  const expected = process.env.WEB_PUBLIC_ORIGIN ?? new URL(request.url).origin;
  if (request.headers.get("origin") !== expected)
    return NextResponse.json({ success: false, message: "Origin không hợp lệ" }, { status: 403 });
  const session = await getSession();
  if (session?.role !== "PLAYER") return NextResponse.json({ success: false }, { status: session ? 403 : 401 });
  try {
    return routeSuccessResponse(await backendRequest("/api/inventory/loadout/preferred", {
      method: "POST", token: await getAccessToken(), body: await request.json(),
    }));
  }
  catch (error) { return routeErrorResponse(error); }
}
