import { sameOrigin } from "@/lib/api/origin";
import { routeErrorResponse, routeSuccessResponse } from "@/lib/api/route-response";
import { playerRouteApi } from "@/lib/api/server-api";
import type { CreatePaymentOrderRequest } from "@/lib/types/payment";

export async function POST(request: Request) {
  if (!sameOrigin(request)) return Response.json({ success: false, errorCode: "FORBIDDEN" }, { status: 403 });
  try {
    const body = (await request.json()) as CreatePaymentOrderRequest;
    return routeSuccessResponse(await playerRouteApi.createPayment(body), "Đã tạo đơn thanh toán");
  } catch (error) { return routeErrorResponse(error); }
}
