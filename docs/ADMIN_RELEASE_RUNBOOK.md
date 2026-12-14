# Admin Web · Quy trình phát hành và nghiệm thu

Áp dụng cho [đợt triển khai đã duyệt](ADMIN_PRODUCTION_CHANGE_APPROVAL.md). Mã và tình trạng dịch vụ nằm trong [biên bản](ADMIN_PRODUCTION_VERIFICATION.md). Dùng hồ sơ vận hành riêng để lấy máy đích, cấu hình, đường dẫn và manifest. Không xuất biến môi trường, nội dung cookie, định danh tài khoản hoặc thông tin đơn hàng vào Git.

## Trước khi thay ứng dụng

1. Xác nhận đúng nhánh, SHA đã duyệt, kết quả CI và phạm vi diff. Đối chiếu image linux/amd64 với SHA, manifest, digest và các lớp đã kiểm. Xác nhận không có thay đổi hợp đồng bắt buộc ở game, không thay client để xử lý lỗi Web.
2. Qua Session Manager, đối chiếu danh tính máy, quyền quản trị, dung lượng, HTTPS, log và cả năm container. Dùng `monitor-admin.ps1` trong [thư mục vận hành](../deploy/aws-lightsail/) với cổng chuyển tiếp và thư mục backup đã xác nhận. Chỉ dùng `-Watch` trong phiên giám sát có người phụ trách.
3. Kiểm tra tuổi bản sao, khả năng giải mã, checksum, kết quả restore riêng, snapshot và thay đổi tài chính sau điểm khôi phục. Nếu không còn đáp ứng mục tiêu phục hồi, dừng và làm mới theo quy trình sao lưu nhất quán đã duyệt. Không tự dừng ghi hoặc tạo tài nguyên tính phí ngoài phạm vi.
4. Xác nhận PostgreSQL khỏe, lịch sử migration khớp và không có index lỗi. Xác nhận MongoDB vẫn là primary của replica set hiện hữu và có logical sessions. Không khởi tạo lại replica set, thay mount, chạy seed thử hay migration ngoài kế hoạch. Bản sửa phiên không đổi schema.
5. Giữ cả hai image và cấu hình trước thay đổi. So Compose hiệu lực bằng chương trình, chỉ ghi tên khóa khác nhau. Dùng đủ tệp nền, bản ghim phiên bản, override replica set, logging và image. Không chạy riêng tệp Compose nền. Kiểm tra lại cookie, nguồn Web công khai, giới hạn proxy tin cậy và cấu hình thanh toán mà không in bí mật.

## Thay ứng dụng và quay lui

- Trước từng bước, dừng nếu có trận hoặc phòng đang hoạt động, thanh toán chưa kết thúc, thay đổi đơn hay webhook trong 15 phút gần nhất, tác vụ xử lý hồ sơ đang giữ lease hoặc giao dịch cơ sở dữ liệu bất thường.
- Sau khi đối chiếu checksum trên máy đích, nạp đúng image. Với mảng tham số Compose đã xác minh trong phiếu vận hành, chạy `docker compose "${next[@]}" up -d --no-deps --no-build --pull never backend`. Kiểm tra nhiều lần HTTPS, readiness PostgreSQL/MongoDB/schema, truy cập công khai và quyền trước khi dùng cùng lệnh cho `web`. Giữ nguyên Caddy và cơ sở dữ liệu.
- So ID, nhãn revision, số lần restart, mount và log rotation. Kiểm tra `/health/live`, `/health/ready`, `/api/health` của Web và đăng nhập. Ghi khoảng giữa hai mẫu thành công bao quanh lỗi. Dùng `check-defense-readonly.sh` kiểm tra ví, chính sách và nguồn Web. Theo dõi CPU, RAM, đĩa, lỗi ứng dụng, backup và HTTP 5xx suốt cửa sổ vận hành.
- Quay lui nếu readiness liên tục lỗi, sai quyền, mất tương thích game, sai số dư, cấp trùng, mất quyền sở hữu hoặc lỗi nghiêm trọng kéo dài. Xác minh mảng `prior` trỏ đúng **cặp ngay trước bước lỗi**, rồi dùng `docker compose "${prior[@]}" up -d --no-deps --no-build --pull never web` và lệnh tương ứng cho `backend` nếu cần. Nếu mới thay Backend, chỉ quay lui Backend. Kiểm lại toàn bộ smoke và đối soát giao dịch phát sinh sau thay đổi.
- Quay Backend về `b1952725` làm mất kiểm tra thu hồi Player. Cô lập luồng bị ảnh hưởng và xử lý như sự cố phiên. Không dựa vào xóa cookie để vô hiệu hóa JWT. Tuyệt đối không tự phục hồi DB hoặc xóa giao dịch. Phục hồi dữ liệu cần quyết định riêng, môi trường khôi phục cách ly và đối soát từ mốc backup tới hiện tại.

## G15 · Phiên và bằng chứng quản trị

1. Đăng nhập bằng các phiên độc lập. Kiểm tra HTTPS, cookie Secure, HttpOnly, SameSite=Lax, Path=/ và giờ hết hạn. Thiếu JWT trả 401, Player gọi API Admin trả 403. Mở Dashboard, người chơi, trận, AED, tài chính, thanh toán, cửa hàng và lịch sử. Thử bộ lọc, phân trang và điều hướng. Origin không hợp lệ phải bị chặn trước khi thay đổi trạng thái.
2. Đăng xuất A. Kiểm tra cookie bị xóa, trình duyệt chuyển đăng nhập, API từ chối JWT A. B vẫn đọc và refresh được. Chỉ kết thúc B nếu đó là phiên thử do chính người kiểm tra tạo. Không thu hồi toàn tài khoản. JWT Player cũ thiếu mã phiên chỉ hết hiệu lực theo thời hạn ban đầu. Khi chưa được xác nhận thu hồi, Web phải cảnh báo đăng xuất cục bộ.
3. Với phiên tự hết hạn, giữ nguyên token trong bộ nhớ, không refresh, không đổi đồng hồ. Kiểm tra API và Web trước hạn rồi sau hạn cộng sai số 30 giây. Ghi giờ máy chủ, HTTP, tình trạng cookie và chuyển hướng. Không lưu token.
4. Khi có thao tác Admin hợp lệ tiếp theo, đối chiếu đúng một bản ghi theo tác nhân, mục tiêu, hành động, thời gian, lý do và giá trị trước/sau khi áp dụng. Kiểm tra cảnh báo thật qua kênh vận hành. Không tạo giao dịch giả để lấy audit, không thử tải hay dò mật khẩu.

## G14-A · Chủ tài khoản tự thanh toán

1. Dùng tài khoản thử được chỉ định, đăng nhập mới và ghi giờ Việt Nam cùng số dư. Chọn đúng gói `WALLET_COIN_500`, 500 Credits giá 20.000 VND. Kiểm tra kênh, người nhận và tổng tiền. Nếu khác, dừng. Chỉ chủ tài khoản tạo đơn và thanh toán một lần. [payOS không có sandbox riêng](https://payos.vn/docs/moi-truong-test/).
2. Chờ kết quả, tải lại Ví và Lịch sử. Nếu chậm hoặc lỗi, giữ nguyên đơn để đối soát. Không trả thêm lần nữa. Chỉ gửi giờ, trạng thái và chênh lệch Credits. Không gửi QR, biên lai ngân hàng, token hay dữ liệu cá nhân.
3. Người vận hành so cùng đơn ở nhà cung cấp, Admin thanh toán, lịch sử ví và tài chính. Xác nhận đúng chủ, mã đơn, kênh, VND, số tiền, trạng thái đã trả và sự kiện chữ ký hợp lệ. Kiểm tra duy nhất một fulfillment nối đúng một bút toán tăng 500 Credits. Kiểm tra lại sau đối soát và retry tự nhiên nếu có. Không phát lại webhook. Trang chuyển hướng thành công chưa đủ để đóng cổng.

## G17 và G14-B · Gói Windows hiện hành

1. Đối chiếu SHA-256 toàn bộ gói với [biên bản](ADMIN_PRODUCTION_VERIFICATION.md). Đăng nhập, kiểm tra kho cũ. Chọn một món vĩnh viễn chưa sở hữu có thể trang bị, xem giá và số dư. Chỉ mua một lần nếu chấp nhận chi Credits. Trang bị, thoát hẳn game, mở lại và kiểm tra kho, trang bị, số dư, lịch sử. So mã món, chủ sở hữu, giá tại thời điểm mua, bút toán, quyền và slot với Admin. Với món thuê kiểm tra thêm hạn sử dụng.
2. Host và Guest dùng hai tài khoản, cùng phiên bản. Ghi giờ, bản đồ, vai trò và mã trận trong hồ sơ riêng. Chơi bình thường, mỗi người ghi riêng điều quan sát được và thời điểm. Kết thúc trận, kiểm tra kết quả, XP, Credits và lịch sử. Không dùng cờ debug hay đổi cấu hình trận đang chạy.
3. Đối chiếu chi tiết trận trong Admin, API adaptive, kết quả, thưởng và telemetry. Ghép cùng trận, quyết định, revision, fingerprint, Host tại thời điểm commit, receipt, tick và thứ tự sự kiện. Đối chiếu `AED_V02_PLAN_COMMIT` với `AED_V02_ACTION_EFFECT` schema 1.3 và quan sát độc lập. Phân biệt quyết định được tạo, đã áp dụng và hiệu ứng thấy trong game.
4. Ghi riêng ca HOLD không áp dụng thay đổi, Fixed Fallback đúng lý do và chuyển Host nếu có. Thiếu chứng cứ giữ BLOCKED. Không suy ra Host cũ từ Host cuối trận. Dữ liệu có hỗ trợ demo luôn tách khỏi mẫu nghiên cứu chính thức.
