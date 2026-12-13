import type { SearchParams } from "@/lib/types/common";
import { param } from "@/lib/utils/format";

export const financeCopy = {
  overview: "Nạp tiền và mua vật phẩm", detail: "Nạp và chi", period: "Khoảng thời gian",
  today: "Hôm nay", days: (days: number) => `${days} ngày gần nhất`,
  cash: "Tiền nạp đã xác nhận", topUps: "Lượt nạp đã xác nhận",
  topUpCredits: "Credits đã cộng từ nạp", spent: "Credits đã chi mua vật phẩm",
  purchases: "Giao dịch mua thành công", bestSeller: "Vật phẩm bán chạy nhất",
  cashLink: "Chi tiết nạp tiền", purchaseLink: "Chi tiết mua vật phẩm", reportLink: "Xem báo cáo",
  attention: "Giao dịch cần kiểm tra", attentionDetail: "Đã thanh toán, chờ cộng Credits",
  loading: "Đang tải số liệu nạp và chi tiêu…", unavailable: "Chưa tải được số liệu nạp và chi tiêu.",
  noDetail: "Chưa có số liệu chi tiết cho khoảng đã chọn.",
  cashStats: "Thống kê nạp tiền", purchaseStats: "Thống kê mua vật phẩm",
  averageCash: "Số tiền nạp trung bình", averageSpent: "Credits trung bình mỗi lượt mua",
  statusStats: "Trạng thái hiện tại của đơn tạo trong kỳ", cashTrend: "Tiền nạp theo ngày",
  creditPosting: "Thời gian cộng Credits trung bình",
  creditPostingSamples: (samples: string) => `Từ lúc xác nhận đến lúc cộng Credits · ${samples} đơn có biên nhận`,
  noCreditPostingSamples: "Chưa có đơn đủ dữ liệu để tính.",
  paymentSuccess: "Tỷ lệ thanh toán thành công",
  topUpActivity: "Gói nạp và người nạp",
  topUpActivityBasis: "Tính theo ngày xác nhận. Người nạp lại đã có lần nạp trước kỳ này.",
  topPackage: "Gói được nạp nhiều nhất",
  packageTie: "Các gói đồng hạng",
  packageLabel: (credits: string) => "Gói " + credits + " Credits",
  legacyPackage: "Gói nạp cũ",
  confirmedPackageOrders: (orders: number, formatted: string) => formatted + " đơn đã xác nhận",
  firstTimePayers: "Người nạp lần đầu",
  repeatPayers: "Người nạp lại",
  averagePerPayer: "Mức nạp bình quân mỗi người đã nạp",
  payerSamples: (samples: string) => samples + " người đã nạp",
  firstTopUpTime: "Thời gian trung bình từ đăng ký đến lần nạp đầu",
  firstTopUpSamples: (samples: string) => samples + " người nạp lần đầu trong kỳ",
  noFirstTopUpSamples: "Chưa có lượt nạp đầu đủ dữ liệu để tính.",
  repeatTopUpTime: "Thời gian trung bình giữa hai lần nạp",
  repeatTopUpSamples: (samples: string) => samples + " cặp lần nạp liên tiếp có lần sau trong kỳ",
  noRepeatTopUpSamples: "Chưa có hai lần nạp liên tiếp để tính.",
  payerTopUps: "Tiền nạp theo người",
  payerName: "Người chơi",
  payerPeriodAmount: "Đã nạp trong kỳ",
  payerLifetimeAmount: "Tổng tiền đã nạp",
  payerTopUpLimit: "Hiện 20 người nạp gần nhất trong kỳ. Có thể xem số liệu của từng người từ trang Người dùng.",
  resolvedPayments: (success: string, total: string) => success + " / " + total + " đơn đã có kết quả",
  noResolvedPayments: "Chưa có đơn đủ dữ liệu để tính tỷ lệ.",
  paymentSuccessBasis: "Tính theo ngày tạo đơn. Đơn đang chờ nằm ngoài tỷ lệ.",
  timeframe: "Thời gian theo giờ Việt Nam (UTC+7). Tiền nạp tính theo lúc xác nhận thanh toán, Credits theo lúc ghi vào ví và lượt mua theo lúc hoàn tất.",
  topItems: "Credits thực trả theo vật phẩm", item: "Vật phẩm", category: "Danh mục", count: "Giao dịch",
  rentalSpend: "Trong đó, thuê dụng cụ", actualCredits: "Credits thực trả",
  noPurchases: "Chưa có lượt mua trong khoảng đã chọn.", noOrders: "Chưa có đơn trong khoảng đã chọn.",
  noActivity: "Chưa có giao dịch trong khoảng đã chọn.",
  wallet: "Dòng Credits", inflow: "Credits vào", outflow: "Credits ra", net: "Thay đổi trong kỳ",
  balance: "Số dư hiện tại", movement: "Nguồn giao dịch", walletTrend: "Credits vào và ra theo ngày",
  walletLink: "Xem lịch sử số dư", date: "Ngày", clearUser: "Xem tất cả người chơi",
  chartValues: "Xem số liệu theo ngày",
  withoutPurchase: "Người chơi đã nạp, chưa mua", topUpThisPeriod: "Đã nạp trong kỳ",
  noPlayers: "Không có người chơi phù hợp trong khoảng đã chọn.", missingPlayer: "Không tìm thấy người chơi.",
  playerLimit: (total: number) => `Hiện 20 người nạp gần nhất trong ${total} người phù hợp.`,
  reportDay: (day: string) => day.slice(5, 10).split("-").reverse().join("/"),
};

export const financePeriods = [1, 7, 30, 90] as const;

export function financeOptions(raw: SearchParams) {
  const days = financePeriods.find(value => value === Number(param(raw.days))) ?? 30;
  return { days };
}

export function financeFormat() {
  const locale = "vi-VN";
  const number = new Intl.NumberFormat(locale, { maximumFractionDigits: 2 });
  const unit = (value: number, kind: "day" | "hour" | "minute" | "second") =>
    new Intl.NumberFormat(locale, { style: "unit", unit: kind, unitDisplay: "long" }).format(value);
  return {
    number: (value: number) => number.format(value),
    percent: (value: number) => new Intl.NumberFormat(locale, { style: "percent", maximumFractionDigits: 1 }).format(value),
    money: (value: number, currency: string) => new Intl.NumberFormat(locale, { style: "currency", currency }).format(value),
    duration: (value: number) => {
      if (value > 0 && value < 1) return "< " + unit(1, "second");
      const seconds = Math.round(value);
      const days = Math.floor(seconds / 86400);
      const hours = Math.floor(seconds / 3600) % 24;
      if (days) return unit(days, "day") + (hours ? " " + unit(hours, "hour") : "");
      const minutes = Math.floor(seconds / 60) % 60;
      const remainder = seconds % 60;
      if (hours) return unit(hours, "hour") + (minutes ? " " + unit(minutes, "minute") : "");
      if (minutes) return unit(minutes, "minute") + (remainder ? " " + unit(remainder, "second") : "");
      return unit(remainder, "second");
    },
  };
}
