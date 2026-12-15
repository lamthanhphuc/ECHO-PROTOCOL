const labels: Record<string, string> = {
  ACTIVE: "Đang hoạt động", INACTIVE: "Chưa kích hoạt", LOCKED: "Đã khóa",
  CREATED: "Đã tạo", PENDING_PAYMENT: "Chờ thanh toán", PAID: "Đã thanh toán",
  FULFILLED: "Đã hoàn tất", COMPLETED: "Hoàn tất", FAILED: "Thất bại",
  CANCELLED: "Đã hủy", EXPIRED: "Hết hạn", READY: "Sẵn sàng",
  RESERVED: "Đã giữ chỗ", UNKNOWN: "Chưa xác định", ADMIN: "Quản trị viên",
  WALLET_CREDIT: "Cộng Credits", INVENTORY_ITEM: "Cấp vật phẩm", WALLET_TOPUP: "Nạp Credits",
  PAYOS: "PayOS", COSMETIC_PURCHASE: "Mua ngoại trang",
  CHARACTER: "Nhân vật gốc", TEAM_TOOL: "Công cụ đội", PET: "Thú cưng",
  PET_SKIN: "Trang phục thú cưng", CHARACTER_OUTFIT: "Trang phục nhân vật",
  RECEIVED: "Đã nhận", VERIFIED: "Đã xác minh", FULFILLMENT_PENDING: "Chờ cấp phát",
  UNKNOWN_ORDER: "Không tìm thấy đơn", EVIDENCE_MISMATCH: "Thông tin không khớp",
  LATE_TERMINAL_IGNORED: "Sự kiện đến muộn", STATUS_IGNORED: "Không đổi trạng thái",
  TERMINAL_APPLIED: "Đã cập nhật trạng thái",
  PLAYER: "Người chơi", MATCH_REWARD: "Thưởng trận đấu", PURCHASE: "Mua vật phẩm",
  PAYMENT_FULFILLMENT: "Nạp tiền", ADMIN_GRANT: "Cộng Credits quản trị", EVENT_GIFT: "Quà sự kiện",
  Lobby: "Phòng chờ", InMatch: "Đang diễn ra", Ended: "Đã kết thúc", Stopped: "Đã dừng",
  Closed: "Đã đóng", CLOSED: "Đã đóng", WIN: "Thắng", LOSE: "Thua",
  OPEN: "Đang bán", UPCOMING: "Sắp mở bán", SOLD_OUT: "Hết suất", ENDED: "Đã kết thúc",
  OWNED: "Đã sở hữu",
  INVALID: "Dữ liệu không hợp lệ", INELIGIBLE: "Không đủ điều kiện", WAITING: "Đang chờ dữ liệu",
  PENDING: "Chờ xử lý", PROCESSING: "Đang xử lý",
  ARCHIVED: "Đã ẩn", DRAFT: "Bản nháp", RETIRED: "Ngừng áp dụng",
};

export function statusLabel(status: string): string {
  return Object.hasOwn(labels, status) ? labels[status] : "Chưa rõ trạng thái";
}

const tones: Record<string, string> = {
  ACTIVE: "positive", OWNED: "positive", FULFILLED: "positive", COMPLETED: "positive", OPEN: "positive", READY: "positive",
  InMatch: "info", PROCESSING: "info", PAID: "info", VERIFIED: "info",
  PENDING: "pending", PENDING_PAYMENT: "pending", FULFILLMENT_PENDING: "pending", UPCOMING: "pending", SOLD_OUT: "pending", RESERVED: "pending",
  WAITING: "pending", INVALID: "negative", FAILED: "negative", CANCELLED: "negative", LOCKED: "negative", EXPIRED: "negative", Stopped: "negative",
};

export function StatusBadge({ status, label }: { status: string; label?: string }) {
  const known = Object.hasOwn(labels, status);
  const tone = Object.hasOwn(tones, status) ? tones[status] : "neutral";
  return <span className="portal-status" data-tone={tone}>
    {label ?? (known ? labels[status] : "Chưa rõ trạng thái")}
  </span>;
}
