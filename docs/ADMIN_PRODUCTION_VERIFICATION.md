# Admin Web · Biên bản sau triển khai

Ngày 14/12/2026, giờ Việt Nam. **Đã triển khai trực tiếp và xác minh bản sửa logout.** [Nghiệm thu](../ADMIN_RELEASE_READINESS.md) còn phụ thuộc bằng chứng thực tế. Hồ sơ công khai không chứa địa chỉ máy, thông tin truy cập, bản sao dữ liệu, thông tin cá nhân hoặc log gốc.

## Mã nguồn và kiểm thử

| Phiên bản | Backend | Web | Image |
|---|---|---|---|
| [b1952725](https://github.com/lamthanhphuc/ECHO-PROTOCOL/actions/runs/49230695449) | 1.432 đạt, 0 lỗi, 0 bỏ qua | 98 đạt, 1 bỏ qua | CI đạt |
| [c406a0fe](https://github.com/lamthanhphuc/ECHO-PROTOCOL/actions/runs/49230994267) | 1.433 đạt, 0 lỗi, 0 bỏ qua | 99 đạt, 1 bỏ qua | CI đạt |

Ca chụp ảnh có điều kiện trong `visual-review.spec.ts` cần thư mục xuất ảnh. Không cộng các lần CI hoặc bộ con đã chạy local. Trước sửa, test đăng xuất Player thất bại vì API trả 403. Sau sửa, 51 test Backend, 5 test Playwright liên quan, Web build, typecheck và lint tệp sửa đều đạt. Xem [thay đổi hợp đồng](API_SPEC.md#session-revocation).

[Unity CI của bản sửa](https://github.com/lamthanhphuc/ECHO-PROTOCOL/actions/runs/49230994391) ghi nhận 2.039 EditMode đạt, 223 PlayMode đạt và 1 PlayMode bỏ qua (`HostAndClientCanGiveUpAndOnlyTheCurrentDayCanBeEnded`). Không có ca lỗi hay thiếu kết luận trong XML. Đây là kiểm thử mã nguồn, chưa kiểm tra việc chơi trực tiếp trên gói Windows.

## Phát hành

Mốc ứng dụng hiện hành là `c406a0fed6726ac23bf43aa5d08954e2d7e374c9`. Đã kiểm tra bản sao mã hóa, giải mã, snapshot và bằng chứng restore trước khi thay hai ứng dụng. Không có thay đổi tài chính kể từ điểm sao lưu tại lần kiểm tra trước triển khai. Cả hai lần chuyển đều kiểm tra hoạt động trận, phòng, đơn, webhook, tác vụ và kết nối DB. Không phát hiện hoạt động chặn triển khai.

- Build từ nội dung Git của đúng SHA. Đối chiếu checksum gói, chỉ mục OCI, revision và các lớp của hai image sau khi chuyển. Bản chạy thực tế chỉ đổi image và nhãn revision so với cấu hình đang dùng. Giữ cặp `b1952725` để quay lui.
- Backend có 8 mẫu 502 giữa hai mẫu 200 cách nhau 7,666 giây. Web có 3 mẫu 502 trong khoảng 3,934 giây. Đây là khoảng đo riêng từng ứng dụng. Không xác định được thời gian gián đoạn chính xác của từng người dùng.
- Caddy, PostgreSQL và MongoDB giữ ID và mount. Readiness, schema, primary replica set, ledger và log rotation đạt. Không chạy migration, không đổi chính sách demo, không rollback.

## Smoke và bảo mật

| Kiểm tra | Kết quả quan sát |
|---|---|
| HTTPS và truy cập công khai | 36 mục khớp kết quả chuẩn, gồm chuyển về đăng nhập, API yêu cầu xác thực, phương thức route, giới hạn Origin, CORS, danh mục và health. HEAD chỉ xác nhận định tuyến, không xác nhận xử lý nghiệp vụ. |
| Admin | 23 lượt điều hướng, gồm phân trang, bộ lọc và URL chuyển hướng. 10 lần gọi API thành công. Không ghi nhận lỗi console, trang hay mạng trong mẫu. |
| Player | 9 lượt điều hướng. Kho, hồ sơ, ví và đơn trả 200. Vào Admin chuyển về Dashboard. API Admin dashboard và thanh toán trả 403. |
| Logout | Cả hai vai trò có cookie Secure, HttpOnly, SameSite=Lax, Path=/, thời hạn khoảng 60 phút. Logout 303, xóa cookie, Web trả 307, API từ chối token cũ bằng 401. Bản trước còn trả 200 cho Player. |
| Phiên độc lập | Phiên API thứ hai cùng Player vẫn trả 200 sau khi Web đăng xuất. Refresh và token mới đều trả 200. Đăng xuất bằng hợp đồng game hiện có rồi gọi API bằng token vừa thu hồi trả 401. Đây là phép thử hợp đồng API. |
| Hết hạn tự nhiên | Phiên Admin tạo trước khi chuyển phiên bản, kiểm tra lại trên bản mới. Lúc 14:47:42 Web và API trả 200. Hạn 14:49:09. Lúc 14:49:56 API trả 401, cookie biến mất và Web chuyển về đăng nhập bằng 307. |
| Audit | Kiểm tra chỉ đọc xác nhận người thao tác và lý do trong lịch sử quản trị. Một số lần cấp Credits cũ thiếu tác nhân từ trước migration `20261126075050_AddAdminCreditGrantActor`. Các lần cấp quan sát được sau migration có tác nhân. Không ghi bù lịch sử. Chưa có thao tác quản trị hợp lệ mới để kiểm chứng toàn chuỗi ghi và cảnh báo. |
| Giám sát | 13 lần kiểm tra thành công trong cửa sổ phát hành. Các mẫu log ứng dụng không ghi nhận lỗi theo bộ lọc của công cụ. Giám sát theo phiên, chưa xác nhận cảnh báo liên tục. |

Trước bản sửa, ai có bản sao JWT Player vẫn có thể gọi API trong quyền của Player tới khi token hết hạn. Bản sửa ràng buộc token mới với họ phiên của chính tài khoản. Không ép đăng xuất đồng loạt. JWT Player cũ không có mã phiên giữ thời hạn gốc. Đăng xuất trong thời gian chuyển tiếp có thể chỉ xóa cookie và hiện cảnh báo. Không thấy bằng chứng nâng quyền Admin trong các ca đã chạy.

## Giới hạn của bằng chứng

- **G14-A**. Đã chuẩn bị đối chiếu giới hạn theo thời gian, tài khoản, đơn, sự kiện, fulfillment và ví. Không thực hiện giao dịch thật trong đợt kiểm tra. Đơn cũ và kết quả mock không xác nhận bản hiện hành.
- **G14-B**. Dữ liệu lịch sử có 10 quyết định thuộc 5 trận khác Host cuối. Thiếu chuỗi sự kiện thẩm quyền tại thời điểm đó. Chuyển Host là một khả năng chưa chứng minh được. Không gán lại tác nhân và không dùng các trường hợp này làm bằng chứng độc lập. Nghĩa vụ nghiên cứu này tách khỏi xác nhận triển khai Web.
- **G17**. SHA-256 toàn gói Windows chính thức là `1c246c8ba1520af02e981ec8d4eea85b9c2a3f68a35a113f3f0a23e0d070b8d7`. Đối chiếu 29/29 mã với danh mục đang chạy. Không tìm thấy sai chủ ở các giao dịch đã hoàn tất hoặc slot đang lưu trong phép kiểm tra quan hệ. Vẫn cần thử mua, trang bị, đăng nhập lại và chơi trên chính gói đã phát. Không build Unity.

[Thao tác tiếp theo](ADMIN_RELEASE_RUNBOOK.md) · [Phạm vi phê duyệt](ADMIN_PRODUCTION_CHANGE_APPROVAL.md)
