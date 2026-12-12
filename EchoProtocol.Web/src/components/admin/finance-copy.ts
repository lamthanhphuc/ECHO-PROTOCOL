import type { SearchParams } from "@/lib/types/common";
import { param } from "@/lib/utils/format";

const vi = {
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

const en: typeof vi = {
  overview: "Top-ups and Item Purchases", detail: "Top-ups and Spending", period: "Date range",
  today: "Today", days: (days) => `Last ${days} days`,
  cash: "Total confirmed top-ups", topUps: "Successful top-ups",
  topUpCredits: "Credits granted from top-ups", spent: "Credits spent on items",
  purchases: "Successful purchases", bestSeller: "Best-selling item",
  cashLink: "View top-ups", purchaseLink: "View item purchases", reportLink: "View report",
  attention: "Transactions requiring attention", attentionDetail: "Paid, awaiting Credits",
  loading: "Loading top-ups and spending…", unavailable: "Top-ups and spending could not be loaded.",
  noDetail: "Detailed figures are unavailable for this period.",
  cashStats: "Top-up statistics", purchaseStats: "Item purchase statistics",
  averageCash: "Average top-up amount", averageSpent: "Average Credits per purchase",
  statusStats: "Current status of orders created in this period", cashTrend: "Top-ups by day",
  creditPosting: "Average time to credit the wallet",
  creditPostingSamples: (samples) => `From payment confirmation to wallet credit · Orders with receipts: ${samples}`,
  noCreditPostingSamples: "No orders with enough data to measure.",
  paymentSuccess: "Payment success rate",
  topUpActivity: "Top-up packages and payers",
  topUpActivityBasis: "Based on the confirmation date. Returning payers topped up before this period.",
  topPackage: "Most selected package",
  packageTie: "Joint leaders",
  packageLabel: (credits: string) => credits + " Credits package",
  legacyPackage: "Legacy top-up package",
  confirmedPackageOrders: (orders: number, formatted: string) => formatted + (orders === 1 ? " confirmed order" : " confirmed orders"),
  firstTimePayers: "First-time payers",
  repeatPayers: "Returning payers",
  averagePerPayer: "Average top-up amount per payer",
  payerSamples: (samples) => samples + (samples === "1" ? " payer" : " payers"),
  firstTopUpTime: "Average time from registration to first top-up",
  firstTopUpSamples: (samples) => samples + (samples === "1" ? " first-time payer in this period" : " first-time payers in this period"),
  noFirstTopUpSamples: "No first top-ups with enough data to measure.",
  repeatTopUpTime: "Average time between top-ups",
  repeatTopUpSamples: (samples: string) => samples + (samples === "1" ? " pair of top-ups with the later payment in this period" : " pairs of top-ups with the later payment in this period"),
  noRepeatTopUpSamples: "No consecutive top-ups to measure.",
  payerTopUps: "Top-ups by player",
  payerName: "Player",
  payerPeriodAmount: "Paid in this period",
  payerLifetimeAmount: "Total paid to date",
  payerTopUpLimit: "Showing the 20 most recent payers in this period. Individual totals are also available from Users.",
  resolvedPayments: (success: string, total: string) => success + " / " + total + " resolved orders",
  noResolvedPayments: "No orders with enough data to calculate the rate.",
  paymentSuccessBasis: "Based on the order creation date. Pending orders are excluded.",
  timeframe: "Dates use Vietnam time (UTC+7). Top-ups count at payment confirmation, Credits at wallet posting, and purchases at completion.",
  topItems: "Credits paid by item", item: "Item", category: "Category", count: "Transactions",
  rentalSpend: "Of which, tool rentals", actualCredits: "Credits paid",
  noPurchases: "No purchases in this period.", noOrders: "No orders in this period.",
  noActivity: "No transactions in this period.",
  wallet: "Credit flows", inflow: "Credits in", outflow: "Credits out", net: "Net change in this period",
  balance: "Current wallet balance", movement: "Transaction source", walletTrend: "Credits in and out by day",
  walletLink: "View balance history", date: "Date", clearUser: "View all players",
  chartValues: "View daily figures",
  withoutPurchase: "Players who topped up but have not purchased", topUpThisPeriod: "Credits added in this period",
  noPlayers: "No matching players in this period.", missingPlayer: "Player not found.",
  playerLimit: (total) => `Showing the 20 most recent of ${total} matching players.`,
  reportDay: (day) => day.slice(5, 10).replace("-", "/"),
};

export const financePeriods = [1, 7, 30, 90] as const;
export type FinanceLanguage = "vi" | "en";

export function financeOptions(raw: SearchParams) {
  const lang: FinanceLanguage = param(raw.lang) === "en" ? "en" : "vi";
  const days = financePeriods.find(value => value === Number(param(raw.days))) ?? 30;
  return { lang, days };
}

export function financeCopy(lang: FinanceLanguage) {
  return lang === "en" ? en : vi;
}

export function financeFormat(lang: FinanceLanguage) {
  const locale = lang === "en" ? "en-US" : "vi-VN";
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
