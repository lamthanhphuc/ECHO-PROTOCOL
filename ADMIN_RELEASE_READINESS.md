# ECHO PROTOCOL · Bàn giao Admin Web

**14/12/2026 · Đã triển khai. Chưa đủ bằng chứng nghiệm thu cuối.** Backend và Web chạy `c406a0fe`. Bản sửa giới hạn thu hồi token trong cùng phiên đăng nhập, không thay hợp đồng Unity. Không phát hiện lỗi cần quay lui qua các kiểm tra đã chạy.

[Biên bản production](docs/ADMIN_PRODUCTION_VERIFICATION.md) · [Runbook](docs/ADMIN_RELEASE_RUNBOOK.md) · [Phạm vi đã duyệt](docs/ADMIN_PRODUCTION_CHANGE_APPROVAL.md)

## 1. Trạng thái phát hành

| Hạng mục | Kết quả | Giới hạn |
|---|---|---|
| Mã và image | VERIFIED | Đã đối chiếu nguồn, checksum, cấu hình và hai image đang chạy với phiên bản phát hành. |
| Hạ tầng và dữ liệu | VERIFIED | Kiểm tra tại thời điểm triển khai. Không đổi schema, topology, mount hay game. |
| Backend và Web | VERIFIED | CI và smoke đạt trong phạm vi ghi ở biên bản. Không cộng trùng các bộ con. |
| Thanh toán và gameplay thực | BLOCKED | Cần chủ tài khoản thực hiện theo runbook. Không dùng số liệu lịch sử để đóng cổng. |
| Nghiên cứu | BLOCKED | Cần bằng chứng độc lập cùng trận, quyết định và revision. Tách mẫu demo và ca thiếu thẩm quyền. |

## 2. Đối chiếu các phát hiện

VERIFIED chỉ áp dụng cho tiêu chí và môi trường ghi trong từng dòng. BLOCKED là chưa thể đóng. NOT RUN là chưa thực hiện. NOT APPLICABLE là ngoài phạm vi hoặc không cần cho thay đổi này.

| Mã | Trạng thái | Tiêu chí và bằng chứng local |
|---|---|---|
| G01 · P0 | VERIFIED | Preview và lưu kiểm tra vi-VN, en-US, invariant. Nhận 0,5 và 1,15, từ chối 0,49 và 1,16. Preview không ghi, lưu đúng một audit theo admin xác thực. AdminApiTests và lần chạy invariant. |
| G02 · P1 | VERIFIED | Cảnh báo nêu kỳ và ngày, giữ liên kết lọc. Kiểm tra kỳ 1 ngày, 90 ngày và nguồn trả 503. Không suy ra toàn bộ đơn cũ đã xử lý. |
| G03 · P1 | VERIFIED | Chọn build, áp dụng lại, đổi kỳ, đổi phiên bản, chọn tất cả và Back. Đối chiếu URL và query nhận ở API thử. |
| G04 · P1 | VERIFIED | Hai build cùng tám ký tự đầu có hậu tố và tên truy cập khác nhau ở 390 px. Chọn để xem ID đầy đủ. |
| G05 · P1 | VERIFIED | Đếm tài khoản có tín hiệu game một lần mỗi ngày UTC+7. Phân biệt ngày thiếu, số 0 và nhãn ước tính. Kiểm thử Playwright và GameActivityUsesVietnamDaysAndCountsOnlyMatureNewPlayerCohorts. |
| G06 · P1 | VERIFIED | Tổng quan, tài chính và lịch sử dùng chung lượt mua theo kỳ, tài khoản và giá thực trả. Mẫu ba dòng gồm một dòng miễn phí. Đối chiếu FinanceUsesConfirmedPaymentsAndActualWalletCreditsWithoutCountingGifts và transaction-reconciliation.spec.ts. |
| G07 · P1 | VERIFIED | Nhãn ngoài tập chính thức, giới hạn 1.000, thời điểm cắt và điều kiện so sánh. AdminBalanceAnalyticsTests kiểm tra QA, demo, UNKNOWN và bản ghi ngoài cửa sổ. Playwright kiểm tra hiển thị sát nửa đêm UTC+7. |
| G14 · P1 | BLOCKED | Chưa xác minh đủ năm cổng trên production. |
| G15 · P1 | BLOCKED | Còn bằng chứng audit và cảnh báo trên phiên bản hiện hành. |
| G17 · P1 (local) | VERIFIED | Đối chiếu FR-ADMIN-02 đến 05 và AC-33 với [API](docs/API_SPEC.md). Xem giới hạn sản phẩm và xác nhận runtime bên dưới. |

Đối chiếu theo bảng ưu tiên trong ADMIN_WEB_FULL_AUDIT.md và ADMIN_P0_P1_COMPLETION.md. G08–G13 và G16 là P2/P3, ngoài phạm vi lần bàn giao này.

Các ca giao diện G02–G07 nằm trong [admin-overview.spec.ts](EchoProtocol.Web/tests/browser/admin-overview.spec.ts). Nguồn mock chỉ chứng minh cách hiển thị và truyền bộ lọc. Định nghĩa và truy vấn dữ liệu được kiểm tra riêng trong backend.

## 3. G17 và dữ liệu cũ

| Hạng mục | Trạng thái | Phạm vi đã kiểm tra |
|---|---|---|
| Giá bắt buộc | VERIFIED | Trước sửa, POST tạo món thiếu price trả 200 và nhận giá 0. Đã yêu cầu trường này khi tạo, đề xuất và áp giá. ShopCreationRequiresExplicitPriceAndAdminEvenForFreeItems xác nhận thiếu giá trả 400 và giá 0 tường minh vẫn hợp lệ. Client Admin hiện gửi giá. Tích hợp khác dùng API quản trị phải gửi price. |
| Mã và tài sản | VERIFIED | Đối chiếu 29 mã từ ProductionCatalog và PetCatalog với bốn bộ ánh xạ Unity trong Assets/Scripts/UI/MainMenu và từng asset trong kho. Không tạo mã tùy ý. Category, parent và asset do game quy định. Test biến thể yêu cầu đúng món gốc. |
| Tạo, sửa, ảnh và ngừng bán | VERIFIED | Chỉ thêm mã hợp lệ còn thiếu. Khi đã seed đủ, mở lại món hiện có. Kiểm tra thay và khôi phục ảnh bằng PostgreSQL và MongoDB, đổi tên, mô tả, lịch, ẩn khỏi shop và seed lại. Không xóa cứng. |
| Quyền, giá, lịch sử | VERIFIED | CatalogEditAndUnlistingPreservePurchaseAndOwnershipAcrossBootstrap mua giá 600, đổi lên 750, từ chối giá cũ, đổi tên, ngừng bán, seed lại, truy vấn lịch sử và gửi lại yêu cầu mua cũ. ID, giá 600, ví, quyền, asset và category giữ nguyên. Tên hiển thị trong lịch sử dùng tên danh mục hiện hành. |
| Đồng thời và toàn vẹn | VERIFIED | Cùng khóa gửi lại cho cùng biên nhận. Hai khóa cùng món vĩnh viễn chỉ cấp và trừ một lần. Hai món cùng ví không mất bút toán. Kiểm tra rollback khi ghi kho lỗi, giới hạn thuê, promo, quyền theo user và loadout. |
| Phạm vi sản phẩm | BLOCKED | Cần xác nhận ngừng bán bằng isActive đáp ứng disable/archive, quy ước tên lịch sử và giới hạn chỉ nhận mã có sẵn. Catalog mới cần bản game tương thích. Không có trạng thái archive riêng. |
| Tài khoản, ví và giao dịch | VERIFIED | Test refresh, khóa, dữ liệu người chơi cũ, ví, đơn, fulfillment, lịch sử thanh toán và quyền đã mua trên dữ liệu cô lập. Admin mang JWT cũ thiếu admin_family phải đăng nhập lại. Player không bị áp quy tắc họ phiên Admin. |
| Lịch sử trận và telemetry | VERIFIED | Test migration, replay, phân nhóm kết quả, thời gian VN, thu thập MongoDB và liên kết hồ sơ. Không đổi schema hoặc giao thức game. |
| Migration mới cho Admin | NOT APPLICABLE | Không thêm migration. Vẫn đối chiếu lịch sử migration thực của môi trường đích. |
| Dữ liệu và client đang vận hành | BLOCKED | Bản Drive chính thức đã xác định. 29/29 ID khớp với đúng nhóm trong DLL, 90 giao dịch và 2 mục loadout khớp chủ và vật phẩm. Chưa xác minh trang bị trong game trên chính bản phát với Backend mới. |

## 4. Các cổng độc lập

Mã G14-A/B/C trong bảng gốc thuộc nhóm thanh toán. G14-D/E thuộc nhóm game và AED. Không gộp trạng thái của các bước.

| Mã | Trạng thái | Bằng chứng và điều kiện còn thiếu |
|---|---|---|
| G14-A · Checkout | BLOCKED | Chủ tài khoản xác nhận đúng kênh, gói và thanh toán một lần. |
| G14-B · Webhook | BLOCKED | So chữ ký, đơn, chủ sở hữu, trạng thái, số tiền và tiền tệ cùng giao dịch. |
| G14-C · Credits | BLOCKED | Kiểm chứng một fulfillment, một bút toán, số dư, lịch sử Admin và đối soát sau retry. |
| G14-D · Game | BLOCKED | Cần trận Host và Guest trên gói chính thức, telemetry, kết quả và thưởng khớp. |
| G14-E · AED | BLOCKED | Cần quyết định, commit, receipt, tick và hiệu ứng độc lập. Ghi riêng HOLD, Fixed Fallback và chuyển Host. |
| G15-A · Thu hồi | VERIFIED | Admin và Player logout trên production đều bị từ chối token vừa thu hồi. Phiên API Player độc lập vẫn hoạt động. Đổi token Admin và hai họ phiên có kiểm thử riêng ở Backend. |
| G15-B · Hết hạn | VERIFIED | Phiên Admin qua lần chuyển phiên bản. API 200 trước hạn, 401 sau hạn, cookie hết hạn và Web chuyển về đăng nhập. |
| G15-C · Phân quyền | VERIFIED | Thiếu phiên 401, sai vai trò 403, Admin 200 trên đường đọc đã thử. Kiểm thử khóa tài khoản và thao tác ghi ở bộ hồi quy. |
| G15-D · Audit và cảnh báo | BLOCKED | Đã kiểm tra Origin, CORS, log, giám sát và audit lịch sử. Chờ thao tác Admin hợp lệ có bằng chứng trên bản mới và xác nhận kênh cảnh báo. |
| G15-E · Biên mạng | VERIFIED | HTTPS, điều hướng và thuộc tính cookie đã kiểm tra qua đường công khai. Hai quota mới bị từ chối thuộc NOT APPLICABLE. |
| G17 · Client đã phát | BLOCKED | Mã và quyền sở hữu khớp trong phép kiểm tra dữ liệu. Cần thử trên gói Windows thật. |

**Kết luận** — Giữ bản đang chạy và theo dõi. Chưa ký nghiệm thu toàn bộ G14, G15 và G17. Không đổi lịch sử, tự thu tiền hoặc phát hành client mới để hoàn tất kiểm tra.
