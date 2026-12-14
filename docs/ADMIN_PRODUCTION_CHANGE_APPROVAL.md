# Admin Web · Phạm vi thay đổi đã duyệt

Ngày 14/12/2026. Bản công khai giữ quyết định và giới hạn của đợt phát hành. Phiếu nội bộ chứa định danh tài nguyên, lệnh theo máy và bằng chứng khôi phục được lưu riêng. Quyết định này không cấp quyền chạy lại bảo trì.

| Mục | Quyết định | Kết quả và giới hạn |
|---|---|---|
| I1 | Sao lưu nhất quán trước thay đổi hạ tầng | Đã kiểm tra bản mã hóa ngoài máy chủ, khả năng giải mã, checksum, snapshot và kết quả phục hồi cô lập. Không phục hồi đè dữ liệu đang chạy. |
| I2 | Mở rộng lưu trữ hiện có sau I1 | Đã thực hiện. Giữ nguyên volume dữ liệu và cấu hình cơ sở dữ liệu. |
| I3 | Loại bỏ SSH công khai sau khi có đường quản trị độc lập | Đã thực hiện. Tiếp tục dùng Session Manager với kiểm tra danh tính máy đích. |
| I4 | Giám sát và giới hạn dung lượng log | Đã áp dụng xoay log cho hai ứng dụng. Các lần đo trong phiên vận hành không chứng minh có cảnh báo liên tục. |
| A1 | Bỏ đề xuất giới hạn mới cho đăng nhập và thao tác ghi Admin | NOT APPLICABLE với hai ngưỡng bị từ chối. Vẫn phải theo dõi đăng nhập bất thường và thao tác ghi dồn dập. Không nới xác thực, phân quyền, kiểm tra Origin hay bảo vệ sẵn có. |
| A2, A3 | Đồng bộ mã đã xác minh và triển khai trực tiếp Backend rồi Web | Đã thay hai ứng dụng. Có quyền quay lui image ứng dụng khi lỗi nghiêm trọng. Không tự khôi phục dữ liệu cũ. |
| D1 | Giữ thưởng demo tới hết bảo vệ | Sau bảo vệ, chủ dự án duyệt tắt cho trận mới hoặc đặt thời hạn UTC hữu hạn. Giữ kết quả và số dư cũ. Tách dữ liệu demo khỏi tập nghiên cứu đủ điều kiện. |
| P1 | Chủ tài khoản tự quyết định và thực hiện giao dịch payOS | Chưa thực hiện. Dừng nếu phí, gói, người nhận hoặc số tiền khác phương án đã duyệt. Không gửi lại callback trên production. |
| Game | Dùng gói Windows chính thức | Không build, thay thế hoặc phát hành lại. Mọi build mới cần lý do kỹ thuật, đánh giá tương thích và phê duyệt riêng. |

Xem [kết quả kiểm tra](ADMIN_PRODUCTION_VERIFICATION.md), [trạng thái nghiệm thu](../ADMIN_RELEASE_READINESS.md) và [runbook](ADMIN_RELEASE_RUNBOOK.md).
