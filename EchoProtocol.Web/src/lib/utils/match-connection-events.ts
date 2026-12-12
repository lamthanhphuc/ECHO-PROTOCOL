export const matchConnectionLabels: Record<string, { text: string; reported?: boolean; warning?: boolean }> = {
  PlayerLeft: { text: "Đã chọn rời trận", reported: true },
  PlayerDisconnected: { text: "Đã ngắt kết nối với trận" },
  PlayerReconnected: { text: "Đã kết nối lại" },
  HostTransferred: { text: "Đã xác nhận chủ phòng mới" },
  HandoffSnapshotFailed: { text: "Không lưu được trạng thái để bàn giao", reported: true, warning: true },
  HandoffAuthorityRejected: { text: "Chưa xác nhận được quyền chủ phòng mới", reported: true, warning: true },
  HandoffRestoreFailed: { text: "Không khôi phục được trận khi bàn giao", reported: true, warning: true },
};
