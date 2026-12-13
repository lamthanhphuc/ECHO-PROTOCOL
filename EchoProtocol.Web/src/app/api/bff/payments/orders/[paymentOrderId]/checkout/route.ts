import { sameOrigin } from "@/lib/api/origin";
import { routeErrorResponse, routeSuccessResponse } from "@/lib/api/route-response";
import { playerRouteApi } from "@/lib/api/server-api";

export async function POST(
  request: Request,
  context: { params: Promise<{ paymentOrderId: string }> },
) {
  if (!sameOrigin(request)) return Response.json({ success: false, errorCode: "FORBIDDEN" }, { status: 403 });
  try {
    const { paymentOrderId } = await context.params;
    return routeSuccessResponse(await playerRouteApi.checkout(paymentOrderId), "Đã tạo liên kết thanh toán");
  } catch (error) { return routeErrorResponse(error); }
}
