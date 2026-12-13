import { sameOrigin } from "@/lib/api/origin";
import { backendRequest } from "@/lib/api/backend-client";
import { getAccessToken, getSession } from "@/lib/auth/session";
import { routeErrorResponse, routeSuccessResponse } from "@/lib/api/route-response";

export async function GET() {
  if (!await getSession()) return Response.json({ success: false }, { status: 401 });
  try { return routeSuccessResponse(await backendRequest("/api/agreements/status", { token: await getAccessToken() })); }
  catch (error) { return routeErrorResponse(error); }
}
export async function POST(request: Request) {
  if (!sameOrigin(request))
    return Response.json({ success: false, message: "Yêu cầu không hợp lệ." }, { status: 403 });
  try {
    if (!await getSession()) return Response.json({ success: false }, { status: 401 });
    return routeSuccessResponse(await backendRequest("/api/agreements/accept", { method: "POST", token: await getAccessToken(), body: await request.json() }));
  } catch (error) { return routeErrorResponse(error); }
}
