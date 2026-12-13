import { routeErrorResponse, routeSuccessResponse } from "@/lib/api/route-response";
import { playerRouteApi } from "@/lib/api/server-api";

export async function GET(
  _request: Request,
  context: { params: Promise<{ paymentOrderId: string }> },
) {
  try {
    const { paymentOrderId } = await context.params;
    return routeSuccessResponse(
      await playerRouteApi.paymentOrder(paymentOrderId),
      "Đã tải đơn thanh toán",
    );
  } catch (error) {
    return routeErrorResponse(error);
  }
}
