---
title: Material Reconciliation business contract
status: canonical-domain-contract
owner: Material Reconciliation domain
scope: MATERIAL_RECONCILIATION
---
# Material Reconciliation

## Operational completion inbox

In MRX, `IN_PROGRESS` alone does not create a pending approval. A batch enters the operational pending inbox only when the shared completion prerequisites pass: nonempty batch, completed applicable service days or valid legacy linked-issue reconciliation, no pending supplemental demand, fulfilled approved supplemental purposes, and resolved required variances. The inbox and dashboard project `COMPLETION_READY` without changing the stored batch status. The reconciliation screen uses the same backend eligibility result and shows the blocker when closure is unavailable. The warehouse dashboard lists lots with an applicable positive-requirement service day lacking its first issue and opens the earliest such day. The existing completion command rechecks these prerequisites within its protected transaction and records the closing actor/time. It does not create another approval after completion. Completed batches are shown in history. Source-change and supplemental-demand decisions retain their own queues; Admin direct execution retains its actor audit. DEFAULT is unchanged.

> Source/tests và contract này sở hữu nghiệp vụ; thay đổi expected behavior cần owner decision. Tài liệu không là roadmap, checkpoint hay chứng nhận runtime.

## Daily issue and kitchen export

Approved daily-line contract:

- Warehouse initial issue transactions are independent per service date; a weekly summary is not an initial-issue mutation surface.
- UI provides `Cả tuần | Thứ 2 … Thứ 7`; `Cả tuần` is a read-only weekly ingredient summary and cannot submit an issue. Existing Sunday facts remain visible as `CN · Lịch sử`, read-only with an explicit notice; persisted historical quantities remain in their batch totals. No synthetic Sunday tab is generated for a new operational week. The weekly summary groups the same frozen batch line across service dates into one row, sums required/net-issued/positive remaining quantities, and derives progress from date-level statuses so opposite daily variances cannot cancel each other. Concrete operational dates retain the exact daily-line mutation surface.
- Daily and weekly statuses must come from one backend ledger-derived projection. The active filter must never change weekly status.
- Daily frozen authority requires durable `batch × serviceDate × ingredient × unit` lineage; do not simulate this by filtering weekly aggregate lines.
- Kitchen cooking export is generated from frozen batch facts with servings, dish, ingredient, BOM-per-serving and total required quantity; it excludes IDs, versions, fingerprints, price and purchasing data.
- Existing protected batches are not silently rewritten. Compatibility must be explicit and tested before migration.

Daily persistence is additive: a new frozen daily-line owner retains `batch × serviceDate × ingredient × unit`, new contributors and MRX issue lines reference that owner, and the weekly line remains an aggregate projection. Existing rows keep nullable daily linkage and are not backfilled automatically. A retained batch without complete daily lineage remains readable but date issuing is blocked with `LEGACY_DAILY_LINEAGE_MISSING`; completed batches remain read-only.

Daily command implementation requires every MRX issue line to carry the exact frozen daily-line ID for the request `IssueDate`. Initial issue validation covers every positive daily line for that date exactly once; another date can receive its own initial issue after the batch is already `IN_PROGRESS`. Supplemental eligibility is date-scoped. Wrong/outside/mixed dates, duplicate daily lines, stale versions and wrong operation mode fail closed before durable issue/audit writes; new MRX commands never write physical stock.

The backend daily Warehouse projection is now the status owner: it returns the six operational dates (Monday–Saturday), plus Sunday only when frozen historical Sunday facts exist, daily frozen lines, required/net-issued/confirmed-return/remaining quantities, daily status and one weekly status computed across every applicable date. It has no day-filter input, so a UI filter cannot alter weekly truth. Completion consults this projection for new-lineage batches. Daily overage resolution is owned by a versioned `ReconciliationDailyDisposition` attached to exactly one frozen daily line; supplemental issues and confirmed returns invalidate only affected daily dispositions. Completion succeeds only when every applicable date is exact or has a valid daily overage disposition. Weekly legacy dispositions are not reused across dates.

Manager decision detail uses `ReconciliationBatchDto.DailyReview` on the existing authorized batch-detail read, not the Warehouse-only daily endpoint. New-lineage review carries each authoritative `DailyLineId`, service date, net quantity/status, valid daily disposition reason/version and all-date `WeeklyStatus` from the same backend ledger projection used for completion. Row/detail/drawer identity is the daily line, never an ingredient group, weekly ID or display index. The daily PUT keeps its existing permission/mode/transaction/version protection; corrections use the persisted daily disposition version. Operational Warehouse/Chef batch scope strips DailyReview alongside comparison lines. A null DailyReview explicitly retains legacy weekly compatibility; it never fabricates daily lineage. Focused test-storage coverage is not live browser/MySQL acceptance.

Kitchen cooking export is owned by frozen contributor facts written with the batch: service date comes from the daily line, while shift, dish identity/name, servings, BOM quantity per serving and retained waste rate are frozen on each contributor. The canonical projection groups exactly by `serviceDate × shift × dish × ingredient`, aggregates duplicate contributions only when their frozen facts agree, and fails closed on ambiguity or legacy missing facts. Preview JSON and UTF-8-BOM CSV use the same ordering and quantities; export excludes technical IDs, versions, fingerprints, price, supplier and purchasing data.

Daily-line identity and date-scoped initial/supplemental rules above govern new-lineage batches; retained weekly-only records remain readable and fail closed for date issuing.

## MATERIAL_RECONCILIATION contract

### 1. Mục tiêu và ranh giới mode

- `MATERIAL_RECONCILIATION` là vòng đời độc lập: **Thực đơn tuần → chuẩn bị nguồn → xem trước định lượng → tạo/đóng băng lô → chuyển Kho → xuất lần đầu → xuất thêm khi cần → đối chiếu → xử lý chênh lệch → hoàn tất**.
- Mode này có đúng các khu vực nghiệp vụ: Dashboard, Thực đơn tuần, Kho nguyên liệu, Đối chiếu, Quản trị dữ liệu; Advanced Settings chỉ là cấu hình admin.
- Mode này **không có Thu mua, Báo cáo, KHSX hay MaterialDemand của DEFAULT**. Không mount/fetch/mutate owner Purchasing/default-demand và không hướng người dùng sang Thu mua để tiếp tục MRX.
- `DEFAULT` và `MATERIAL_RECONCILIATION` dùng chung master data, nhưng workflow record/lineage/query/mutation/audit của hai family phải tách tuyệt đối. Tồn kho vật lý thuộc luồng DEFAULT; MRX mặc định đủ kho và chỉ ghi nhận số lượng để đối soát, không kiểm tra hay ghi biến động tồn vật lý. Không chuyển, copy, re-parent hoặc cộng chéo record khi đổi mode.
- Mọi API read sở hữu batch/report của MRX phải khai báo `ReconciliationOnly`; route ẩn không phải ranh giới API. Shared InventoryIssue read phải ràng buộc `sourceFamily` với mode hiện hành trước repository access, không cho caller tự chọn family chéo mode.
- Trước browser action/verdict phải gọi `GET /api/system-operation-mode` và assert đúng mode; evidence mode khác không có giá trị. Không đổi mode trong khi người dùng đang kiểm thử. Mode change cần authorization riêng, ghi version trước/sau và xác minh trạng thái; documentation không cấp quyền đổi mode.

### 2. Authority và grain nguồn

- Weekly Menu read/import, bulk dish edit, menu schedule publication và meal quantity-plan read/quick servings là source-authoring owner dùng chung có chủ đích; vẫn chỉ có một source authority.
- Endpoint lịch sử thay đổi nguồn theo lô chỉ trả audit của các định danh nguồn tạo lô (phiên bản/thực đơn/lịch, kế hoạch và dòng số suất, BOM, đợt nhập). Trạng thái vòng đời `ReconciliationBatch` và audit `InventoryIssue` thuộc lịch sử lô/giao dịch Kho, không thuộc lịch sử tác giả nguồn.
- Phạm vi audit MRX được chứng minh bằng entity type và persisted lineage tới lô/nguồn/giao dịch; nhãn rộng `BusinessArea == "Inventory"` không chứng minh membership và không được kéo dữ liệu DEFAULT vào MRX.
- Nhật ký lô nhóm các sự kiện đã xác định được phiếu theo `InventoryIssue.IssueId` trước khi phân trang. Kết quả tìm khớp một dòng mở được các sự kiện trong cùng phiếu. Nhật ký cũ lưu ID nguồn chỉ được khôi phục liên kết khi dòng nguồn, lượng xuất, người thực hiện và thời điểm tạo xác định duy nhất một dòng của phiếu có sự kiện tạo. Bản ghi còn mơ hồ hiển thị riêng. Với `InventoryIssueLine.IssuedQty`, giá trị ghi trong trường cũ là định lượng theo nguồn và giá trị trong trường mới là thực xuất lần này, cùng đơn vị của dòng phiếu. CSV và Excel xuất các bản ghi kiểm toán của phạm vi lô.
- Lịch sử vận hành MRX (nguồn, contributor, revision/delta, issue/return, disposition và audit typed) phải còn truy vấn được ít nhất năm năm lịch. Đây là authority độc lập với archive mã hóa immutable off-host cũng phải được khóa đến tối thiểu `archiveCreatedAtUtc.AddYears(5)`; repository guard không phải live provider/restore certification.
- Phạm vi nguồn là **customer × week**; nhiều khách hàng tạo các lô độc lập, không trộn dòng hoặc lineage giữa khách hàng.
- Số suất thuộc grain **customer × service date/day × shift**. Mọi món trong cùng ngày/ca dùng cùng số suất; không lưu số suất độc lập cho từng món.
- Người dùng được tăng hoặc giảm số suất, sửa món và sửa BOM. Trạng thái `READY` đóng băng baseline của lô nhưng không khóa toàn tuần: một ngày chỉ bất biến sau khi ngày đó có phiếu xuất; `COMPLETED` khóa toàn bộ.
- Món thiếu BOM vẫn phải được giữ trong nguồn và hiển thị đầy đủ diagnostic; không coi demand là hoàn chỉnh, không tự bỏ món và không tạo BOM giả. Recovery phải qua authority BOM chính thức.

### 2.1. Sửa nguồn trực tiếp và số suất tách Mặn/Chay

- **BR-MRX-EDIT-1 — Vai trò:** Admin/Quản lý áp dụng trực tiếp với lý do bắt buộc; Điều phối gửi yêu cầu để Admin/Quản lý duyệt hoặc từ chối, trong đó từ chối bắt buộc lý do; Thủ kho và Bếp trưởng không sửa nguồn.
- **BR-MRX-EDIT-2 — Đối tượng sửa:** món theo ngày × ca × slot, số suất Mặn/Chay theo căn tin × ngày × ca và import lại file thực đơn tuần khi chưa có lô READY. Lô DRAFT chỉ nhận import lại nếu chưa có phiếu xuất; từ READY trở đi dùng sửa nguồn trực tiếp/yêu cầu duyệt cho ngày còn mở.
- Import thực đơn đã commit lưu snapshot nguồn chuẩn hóa theo từng `MenuVersion` (customer/week/tier → ngày/ca/slot → exact dish identity/source order). Rollback chỉ gỡ projection vận hành DRAFT và chuyển version sang `ROLLED_BACK`; snapshot vẫn truy vấn được từ lịch sử nhưng không bao giờ trở lại nguồn tuần active. Version legacy thiếu snapshot phải hiển thị **không có bằng chứng**, không suy diễn từ version khác hoặc projection hiện tại.
- Snapshot của version amendment/reimport chỉ được chốt sau khi thay đổi món đã áp dụng lên projection của version mới; snapshot cũ là immutable evidence và không bị rewrite bởi lần import sau.
- **BR-MRX-EDIT-3 — Khóa ngày:** ngày có ít nhất một `InventoryIssue` cùng lô và `IssueDate` bị khóa; không sửa món/số suất và không sinh giao dịch bù do thay đổi nguồn. `COMPLETED` khóa toàn bộ; `DRAFT|READY|TRANSFERRED|IN_PROGRESS` vẫn cho sửa ngày chưa khóa.
- **BR-MRX-EDIT-4 — Atomic:** một yêu cầu chạm bất kỳ ngày khóa nào bị từ chối toàn bộ và trả danh sách ngày khóa; không partial persistence.
- **BR-MRX-EDIT-5 — Đồng bộ:** trong một transaction, ngày mở cập nhật phiên bản thực đơn, số suất, daily/weekly material projection và frozen cooking contributor; ngày khóa giữ nguyên.
- **BR-MRX-EDIT-6 — Một đường sửa:** khi căn tin × tuần đã có lô, MRX chặn `quick-servings` và `bulk-update`; direct edit, approved request và reimport hợp lệ đều đi qua `MrxSourceChangeApplier`. Import lại được đánh dấu xuyên suốt yêu cầu chờ duyệt để cổng DRAFT/READY vẫn áp dụng lúc phê duyệt.
- **BR-MRX-EDIT-7 — Đóng băng theo ngày:** giá trị của ngày bất biến kể từ issue đầu tiên của ngày đó, không phải từ lúc toàn lô vào `READY`.
- **BR-MRX-EDIT-8 — Lịch sử:** mỗi lần áp dụng giữ revision actor/role/apply mode/reason/time và delta trước/sau theo ngày × nguyên liệu; dữ liệu append-only.
- Trạm Kho `/warehouse?view=mrx-issues` chỉ tra cứu lịch sử delta, bao gồm `SOURCE_CHANGE/APPLIED` và dữ liệu tương thích `SUPPLEMENTAL_ISSUE|RETURN_REQUIRED`; không mời tạo/nhận phiếu trả hoặc xuất bổ sung từ delta cũ. Lịch sử phân trang theo tổng của server và không loại bản ghi chỉ vì không còn liên kết daily projection. API danh sách giữ mặc định `PENDING` cho consumer tương thích, UI lịch sử đọc `Status=ALL`.
- **BR-MRX-EDIT-9 — Xung đột:** ngày bị Kho khóa giữa preview và apply trả `MRX_DAY_LOCKED`; draft được giữ để người sửa tải lại và tiếp tục với ngày mở.
- **BR-MRX-SERV-1 — Số suất Mặn/Chay:** slot `vegetarian-*` dùng `VegetarianServings`, các slot còn lại dùng `SavoryServings`; `FinalServings = SavoryServings + VegetarianServings`.
- **BR-MRX-SERV-2 — Không bịa số suất:** import không ghi số suất mặc định; giá trị thiếu hiển thị `Chưa nhập` và chặn kiểm tra định lượng/tạo lô.

### 3. BOM và template định lượng

- BOM sở hữu định lượng theo suất, không sở hữu số suất, giá mua thực tế hoặc cost nhập tay.
- Template Excel hiện hành ưu tiên vùng nhập: `Tên món` khóa; `Nguyên liệu chính`, `Đơn vị`, `Định lượng/suất`, `Hao hụt (%)`, `Ghi chú`; metadata hệ thống nằm ở cột ẩn/khóa.
- Dropdown nguyên liệu lấy danh mục active nhưng vẫn cho nhập nguyên liệu mới; dropdown đơn vị hiển thị tiếng Việt và ánh xạ về `UnitCode`. Parser tiếp tục nhận header/mã đơn vị cũ.
- Khi nhiều món trong cùng file BOM dùng một nguyên liệu mới (mã để trống, cùng tên và đơn vị), preview/commit dùng một mã nguyên liệu và một bản ghi danh mục cho tất cả dòng BOM. Mã tự sinh không đụng mã nguyên liệu đã ngừng dùng; nếu mã bị dùng bởi nguyên liệu khác trong lúc nhập, commit báo lỗi để xem trước lại. Màn MRX xóa preview định lượng cũ sau khi nhập BOM thành công; người dùng kiểm tra lại nguồn, không nhập lại file thực đơn.
- Giá vốn được tính từ `GrossQtyPerServing × Ingredient.ReferencePrice`; mức 25k/30k/34k là price-tier chọn phiên bản BOM, không phải giá nguyên liệu. Nguyên liệu mới có reference price 0 cho đến khi được cập nhật bằng authority chính thức; không trình bày giá vốn 0 như kết quả đầy đủ nếu thiếu giá.

### 4. Preview, commit và đóng băng

- Preview phải trình bày chi tiết customer/week/day/shift, món, nguyên liệu, đơn vị, đóng góp và tổng required quantity; không chỉ trả một fingerprint kỹ thuật.
- Preview sử dụng source fingerprint v2 bao gồm menu/version, dish/BOM, servings, conversion và material projection. Mọi sửa nguồn sau preview làm preview stale, disable tạo lô và yêu cầu `Kiểm tra lại nguồn`.
- Commit phải recompute projection/fingerprint trong transaction trước write; source stale bị từ chối không partial persistence. Retry/double commit cùng command/source phải ổn định identity.
- Lô lifecycle: `DRAFT → READY → TRANSFERRED → IN_PROGRESS → COMPLETED`.
- `DRAFT`: còn chuẩn bị; `READY`: đã đóng băng immutable; `TRANSFERRED`: chờ Kho tạo phiếu đầu tiên; `IN_PROGRESS`: đã có issue ledger và được đối chiếu/xuất thêm; `COMPLETED`: read-only.
- Sau `READY`, direct source change chỉ được rewrite daily line/contributor của ngày chưa có issue, qua transaction/version/revision owner duy nhất. Ngày đã có issue và toàn bộ lô `COMPLETED` không được rewrite.

### 5. Invariant đủ kho và không tác động tồn vật lý

- **Trong `MATERIAL_RECONCILIATION`, kho mặc định đủ nguyên liệu.** Đây là giả định của nghiệp vụ đối soát, không phải một số dư vật lý cần tạo ra. Mode không có bước Thu mua, không yêu cầu nạp tồn, không đọc/kiểm tra `CurrentStock` để cho phép tạo phiếu MRX.
- Phiếu MRX chỉ ghi nhận số lượng xuất lần đầu/xuất thêm gắn exact batch/day/ingredient/unit để đối soát. Không gọi stock ledger, không tự bù tồn, không tạo movement `ADJUSTMENT|ISSUE`, không tăng/giảm/tạo snapshot tồn vật lý, kể cả khi snapshot thiếu, bằng0 hoặc không tồn tại. Không giả lập số dư đủ kho bằng dữ liệu fallback hay ledger thứ hai.
- Owner Warehouse vẫn ghi atomically phiếu/dòng MRX, variance reason/audit, lifecycle, version và idempotent receipt trong protected transaction. Canonical warehouse identity/FK, frozen lineage, positive quantities, đầy đủ dòng, mode/RBAC/concurrency và khóa ngày vẫn bắt buộc. DEFAULT tiếp tục kiểm tra và ghi tồn vật lý theo hợp đồng riêng, không bị nới validator.
- Movement bù/xuất MRX đã tồn tại là lịch sử bất biến, không xóa, đảo, sửa hoặc backfill trong thay đổi này. Chi tiết phiếu cũ vẫn đọc đúng persisted provision marker + exact `RefTable = inventoryissues` / `RefId = issueId`; replay command cũ trả receipt cũ với cùng identity, không phát sinh biến động mới. Phiếu MRX mới không có provision.
- Lịch sử giao dịch Kho MRX áp dụng `batchId`, khoảng ngày inclusive và phân trang trên server trước materialization; bảng dùng page metadata, còn CSV stream toàn bộ cùng filtered scope trực tiếp ra response, không lấy page hiện tại làm lịch sử đầy đủ và không materialize toàn bộ lịch sử năm năm thành list/byte array. Audit table dùng page size chuẩn hóa `1..100`; audit CSV giữ cùng typed lineage nhưng cũng stream toàn scope.
- Bảng lịch sử giao dịch Kho, chi tiết phiếu xuất và bản tải lịch sử MRX hiển thị **Nhóm NCC hiện hành** theo định danh nguyên liệu của từng dòng, kể cả mã ngừng hoạt động. Dòng chưa có nhóm hiển thị **Chưa phân nhóm**. Dòng nhập trả giữ mã phiếu trả và truy về phiếu xuất gốc. Chi tiết phiếu nhập đọc trong chế độ MRX giữ danh tính nhà cung cấp của chứng từ và hiện nhóm theo dòng. Các trường định danh đối tác, số lượng, đơn vị, giá và trạng thái tiếp tục theo dữ liệu gốc của chứng từ.
- Danh mục nhóm NCC MRX có 17 nhóm. Bốn nhóm bổ sung gồm **NCC Vật tư và bao bì**, **NCC Bánh**, **NCC Nước giải khát** và **NCC Nước đá**. Mỗi mã nguyên liệu có tối đa một nhóm gom mua. Bản xuất theo nhóm chỉ đưa nguyên liệu có nhu cầu trong phạm vi đã chọn. Quy đổi đơn vị và định danh đối tác vẫn lấy từ hợp đồng nghiệp vụ của chứng từ.
- Sau khi lưu nhóm NCC, Danh mục đọc lại đúng nguyên liệu từ máy chủ trước khi báo **Đã cập nhật nhóm NCC**. Nếu chưa đọc được, thao tác **Kiểm tra lại** chỉ tải dữ liệu. Người có quyền Catalog trong MRX có thể tra lịch sử theo mã nguyên liệu, gồm nhóm trước, nhóm sau, người đổi và thời điểm. Nhật ký này dùng cùng bản ghi audit của lệnh đổi nhóm.
- `Không đủ tồn kho để tạo phiếu xuất` hoặc bất kỳ nhánh bù tồn nào trong command MRX mới là lỗi vi phạm ranh giới mode; không phải trường hợp nghiệp vụ người dùng phải xử lý. Không tạo stock movement/seed/receipt giả để làm kiểm thử hoặc vận hành MRX thành công.

### 5.0. Nhu cầu suất tăng và xuất bổ sung sau khi khóa ngày

- Sau issue đầu tiên, ngày vẫn khóa món/số suất nguồn dù đã trả toàn bộ. Kho lập đề nghị phát sinh riêng theo món × ca × mặn/chay, nêu số suất tăng và lý do; không sửa menu/BOM/servings baseline. `ReconciliationSupplementalDemandService` lưu draft, frozen snapshot và submit; Quản lý/Admin duyệt tại `/approvals` với type `mrx-supplemental-demand`. Duyệt nhu cầu không tạo phiếu xuất.
- Snapshot dùng exact contributor của lô/ngày/món/ca/variant. Định lượng canonical cộng đóng góp có độ chính xác trước khi làm tròn 6 số lẻ; không suy bằng tên món hoặc dùng BOM hiện hành. Thiếu conversion hoặc frozen evidence mâu thuẫn phải chặn lựa chọn/submit có lý do.
- Actual do Kho ghi ở owner Inventory hiện hữu. Allocation tách `BASELINE_SHORTAGE`, `APPROVED_EXTRA_DEMAND` và `UNPLANNED_EXTRA`; extra đã duyệt phải gắn đúng demand material/version. Không dùng tổng net issue để che thiếu ở một mục đích; confirmed return mở lại đúng mục đích khi đủ lineage, dữ liệu cũ/mixed-purpose mơ hồ không tự chia tỷ lệ.
- Nhu cầu đã duyệt cộng vào đọc phiếu bếp, preparation/workbook và đối soát; pending/rejected không cộng. Mỗi thành phần giữ batch/day/material/unit/customer và request identity, không gộp theo tên. Nguồn gốc đóng băng bất biến; MRX không tác động stock/lot/movement vật lý.
- Pending request, baseline/extra chưa đủ hoặc allocation cần đối chiếu chặn completion. Hủy nhu cầu đã duyệt chỉ khi chưa có allocation và đúng quyền Quản lý/Admin; đã có actual phải giữ lịch sử và qua nghiệp vụ đối chiếu, không xóa tác động. Draft/lệnh chưa rõ outcome được giữ theo actor/mode/batch/day và replay đúng payload, không dựng lại bằng version mới.

### 5.0.1. Đối chiếu phân bổ phiếu xuất lịch sử

- Thủ kho mở **Đối chiếu phân bổ** trong lịch sử phiếu của ngày đang chọn và gửi đề xuất kèm căn cứ. Quản lý duyệt và áp dụng qua loại hồ sơ `mrx-historical-purpose` tại Duyệt vận hành. Admin xác nhận trực tiếp với lịch sử `ADMIN_DIRECT`. Người lập không tự duyệt đề xuất đang chờ.
- Mỗi đề xuất chỉ phân bổ phần chưa xác định của một dòng phiếu có đủ liên kết lô/ngày/dòng/nguyên liệu/đơn vị. Nếu gắn vào nhu cầu phát sinh, nhu cầu phải đã duyệt tại thời điểm xuất và còn đủ lượng tương ứng. Phiếu trả chưa rõ mục đích trong dòng có nhiều phân bổ vẫn cần đối chiếu thủ công.
- Áp dụng phân bổ, lịch sử và biên nhận lệnh cùng giao dịch. Giữ chứng từ, lượng thực xuất/đã trả, tồn kho vật lý và suất/BOM khóa. Tính lại các lượt đọc theo phân bổ mới. Lô đang có đề xuất chờ duyệt tiếp tục bị chặn chốt. Lô đã chốt chỉ dùng để tra cứu.

### 5.1. Chuẩn bị đa khách hàng — chọn ngày hoặc tuần, chỉ đọc và xuất Excel

- `/warehouse?view=mrx-preparation` là màn chuẩn bị hiện hữu, không phải trạm tạo phiếu. Chọn **Ngày hoặc Cả tuần** và các exact batch của nhiều khách hàng; trạng thái đã xuất/hoàn tất không khóa quyền đọc/xuất. Không tự sao chép required sang issued, không POST issue, không tự chuyển sang trạm xuất ngày.
- GET preparation nhận đúng một `serviceDate` hoặc `weekStartDate`. Chế độ Ngày giữ nguyên ngày nghiệp vụ đã chọn (Thứ Hai–Thứ Bảy); Cả tuần chuẩn hóa về Thứ Hai và bao gồm đến Thứ Bảy, cả giao diện lẫn workbook. Chủ nhật không được nhập mới hoặc tạo phiếu MRX mới; receipt replay cũ và đọc lịch sử vẫn giữ nguyên, không xóa hay chuyển ngày dữ liệu. Dữ liệu Chủ nhật cũ được xem ở lô/lịch sử/kitchen export, không âm thầm đưa vào tổng chuẩn bị sáu ngày. Từng allocation giữ daily-line ID/canonical unit, không cộng các đơn vị khác nhau thành một dòng. URL `date` và `range=day|week` giữ phạm vi khi tải lại; cache ngày/tuần tách biệt, không trình bày số ngày như tổng tuần khi đổi chế độ.
- **Xuất nhu cầu theo NCC** gọi `GET /api/reconciliation/preparation/export-workbook?layout=supplier-demand` theo ngày hoặc tuần và đúng tập lô đang chọn. Sheet `Nhu cầu theo NCC` nhóm theo danh tính NCC và giữ lượng theo từng nguyên liệu, đơn vị chuẩn. Nếu nhiều lô thuộc cùng khách hàng, tên khách xuất hiện một lần trong phạm vi. Trường hợp thiếu hoặc có nhiều NCC hiệu lực hiển thị dưới `Cần xác minh NCC` với lý do và lượng gốc.
- **Xuất Excel theo nhóm NCC** trong Chuẩn bị nguyên liệu đa khách hàng ẩn mặc định các cột lượng theo khách. Cột **Tổng nhu cầu** luôn hiển thị. Có thể hiện lại các cột theo khách trong Excel.
- API giữ hai layout cũ khi bỏ `layout`. `includeMenus=true` xuất `Nhu cầu nguyên liệu` và `Thực đơn cho bếp`. `includeMenus=false` giữ `Chuẩn bị nguyên liệu` và `Chi tiết phân bổ`. Khi có sheet thực đơn, dữ liệu lấy từ frozen kitchen projection và phản hồi lỗi nếu lineage thiếu hoặc mâu thuẫn.
- Nhóm chuẩn bị được quản trị riêng cho Rau củ quả, Thịt tươi, Thủy hải sản, Đông lạnh, Gia vị, Gạo, Bún/mỳ/phở, Trứng, Sữa & chế phẩm, Bánh, Nước giải khát, Bao bì, Nước đá, Khác và Chưa phân nhóm. NCC có chữ ĐL không tự làm mọi nguyên liệu thuộc Đông lạnh; phải đối soát mặt hàng, đơn vị và bằng chứng bảo quản. Đổi nhóm không thay demand/frozen BOM/số lượng phân bổ hoặc quan hệ báo giá/NCC lịch sử.
- Nhà cung cấp lấy từ effective quotation thật; thiếu/không xác định giữ trạng thái chưa xác định, không dựng nhà cung cấp hoặc giá. Tìm nguyên liệu chỉ lọc bảng, không âm thầm giới hạn Excel. Tìm khách hàng chỉ ở popup chọn khách hàng; không có ô tìm nhà cung cấp cạnh tranh trên màn chính, retained API supplier filter vẫn hoạt động.
- Backend coordinated-issue/replay được giữ cho retained clients và receipt compatibility, dùng logical R26 no-stock owner; không còn là hành vi chuẩn bị trong giao diện. Phiếu ngày có nhập thực xuất, khóa ngày, variance reason, RBAC, transaction/version/idempotency riêng như mục6–7.

### 5.2. Xuất phiếu nấu Excel

- Từ `/chef?view=mrx-cooking`, Bếp chọn cả tuần hoặc một ngày, ca và các lô cùng tuần. Mặc định chọn lô và ca đang xem. `GET /api/reconciliation/kitchen-cooking/xlsx` dùng quyền đọc phiếu nấu MRX và nhận `weekStartDate`, các `batchIds` lặp, `serviceDate` tùy chọn và `shift`.
- Mỗi khách có một sheet `Phiếu nấu <mã khách>`, ví dụ `Phiếu nấu ANV`. Trong sheet, cột `Số suất <mã khách>` và định lượng lấy từ nguồn đóng băng của từng lô, theo ngày, ca, loại thực đơn và món. Các lô cùng khách có cùng món trong một nhóm ngày và ca được trình bày riêng và có ghi chú đối chiếu.
- Sheet chỉ chứa nhóm ngày và ca có dữ liệu. Ô thực đơn gộp ngang nhiều ngày chỉ chia sẻ tên món. Từng ngày, ca và khách có số suất riêng. Bản in A4 ngang lặp hai hàng tiêu đề và ưu tiên ngắt giữa các món. Lô sai tuần hoặc thiếu nguồn đóng băng cần thiết làm cả lượt xuất báo lỗi. CSV theo lô và API XLSX theo lô dùng các tuyến riêng.

### 6. Phiếu xuất đầu tiên — manual actual issue

- Chỉ được tạo khi actor có Warehouse permission, batch là `TRANSFERRED` hoặc `IN_PROGRESS` và ngày đích chưa có initial issue.
- Phiếu đầu tiên phải chứa **mọi positive frozen daily line của ngày đích đúng một lần**; không thiếu dòng, lặp dòng, thêm ingredient ngoài lô hoặc trộn ngày/batch/customer. Dòng retained có required zero vẫn được lưu nhưng không phải initial requirement. Endpoint phối hợp retained chỉ tạo initial issue cho từng ngày/lô, dùng cùng inventory owner và một protected transaction cho cả nhóm; không được expose lại trên màn chuẩn bị Excel. Ngày đã xuất phải dùng luồng xuất thêm riêng.
- `RequestedQty` luôn bằng frozen `RequiredQuantity`; người dùng không được sửa requested source fact.
- Người dùng nhập `IssuedQty > 0` cho từng frozen line. Under-issue được phép. Over-issue được phép chỉ khi có `VarianceReason` tiếng Việt bắt buộc và audit được giữ.
- UI phải hiển thị required/input tối đa 6 chữ số, bỏ zero thừa; so sánh qua quantity precision 6 chữ số, không dùng raw JS comparison. Draft labels: `Chưa nhập`, `Dự kiến xuất thiếu`, `Dự kiến xuất đủ`, `Dự kiến xuất vượt`; committed labels: `Đã xuất thiếu`, `Đã xuất đủ`, `Đã xuất vượt`.
- `Điền đủ toàn bộ` chỉ điền chính xác frozen required values vào draft, không tạo issue. Chênh lệch thiếu/vượt phải hiển thị số lượng cụ thể. Over reason chỉ xuất hiện/bắt buộc khi normalized difference > 0.
- Issue MRX thành công atomically ghi `InventoryIssue`, đủ `InventoryIssueLine`, audit, lifecycle, idempotency và exact daily/weekly lineage; không ghi stock movement/current stock. Batch chuyển `TRANSFERRED → IN_PROGRESS`. Failure không để partial residue.

### 7. Phiếu xuất thêm

- Chỉ được phép sau initial issue, khi batch là `IN_PROGRESS`; `COMPLETED` read-only.
- Mỗi supplemental transaction chọn **một hoặc nhiều ingredient đã có trong frozen batch** (chọn trực tiếp hoặc tính theo món và số suất phát sinh từ BOM hiện hành), quantity dương và lý do tiếng Việt bắt buộc. Phép tính theo món chỉ hợp lệ khi mỗi BOM nguồn ánh xạ duy nhất tới một frozen batch line cùng nguyên liệu; lineage mâu thuẫn phải fail-closed và hướng người dùng chọn nguyên liệu trực tiếp, không tùy ý chọn contributor đầu tiên. Sau khi đã có phiếu xuất đầu tiên, màn hình Thực đơn tuần phải dẫn thẳng tới đúng `batchId` ở Kho; thay đổi số suất không được âm thầm ghi đè `RequiredQuantity` đã khóa.
- Projection món cho xuất thêm giữ chính xác contributor → frozen line; nếu nguyên liệu trên BOM hiện hành đã đổi và không còn khớp frozen ingredient, phải fail closed thay vì gắn ingredient mới vào ID dòng cũ. Định lượng/suất sau quy đổi giữ precision cho phép nhân số suất; chỉ làm tròn quantity cuối đến 6 chữ số, không làm tròn rate nhỏ về 0 trước phép nhân. Đây là read projection, không sửa frozen requirement/contributor. Consumer xuất thêm phải phân biệt đang tải, thành công không có món và lỗi định lượng; lỗi phải hiển thị lý do/thử lại, vẫn cho phép chọn trực tiếp frozen ingredient. Không tính xuất theo món từ dữ liệu lỗi hoặc cache của batch khác.
- Mỗi lần xuất thêm tạo `InventoryIssue` mới với cùng batch/frozen-line lineage. Không sửa issue trước, không tạo frozen material row mới và không cho ingredient ngoài lô.
- Một ingredient có thể có nhiều supplemental issue; history/audit của từng phiếu MRX phải giữ append-only và hiển thị được. Xuất thêm cũng không tác động tồn vật lý.
- Lifecycle transition của initial và supplemental issue cùng batch phải dùng aggregate sequence tăng theo batch version; không được tái dùng sequence `1`, vì unique lifecycle fence sẽ biến lần xuất thêm hợp lệ thành lỗi 500.

### 8. Authority số đã xuất và đối chiếu

- `IssuedQuantity` chỉ được suy ra từ tổng mọi linked `InventoryIssueLine` của frozen line. MRX dữ liệu mới không có workflow trả hàng; return cũ chỉ còn compatibility/audit và không được direct source change sinh thêm. Legacy `ReconciliationActual` với `Side == ISSUED` chỉ giữ audit compatibility, không có authority.
- Public legacy mutation `PUT /api/reconciliation/lines/{lineId}/purchased|issued` đã ngừng hỗ trợ và phải trả `410 Gone`; không được tái xuất FE mutation hook/drawer cho hai đường này. Dữ liệu actual/revision cũ vẫn được giữ để đọc và audit.
- Missing linked issue dictionary entry nghĩa là `null/chưa xuất`, không phải decimal 0. Trước initial issue, reconciliation hiển thị `Chưa xuất`, không mở disposition và không giả vờ đã có giao dịch.
- Authority định lượng MRX duy nhất theo daily line là `gross linked issue − confirmed received return`, chỉ làm tròn kết quả cuối đến 6 chữ số. Warehouse status, variance register và completed register cùng dùng projection này; trạng thái `COMPLETED` không cho phép suy `issued == required`.
- Completed batch có accepted variance vẫn báo net issued và variance khác zero. Batch legacy thiếu hoặc không đầy đủ daily lineage trả issued/variance unavailable; UI hiển thị `Không đủ dữ liệu theo ngày`/`—`, CSV để ô trống, không thay bằng zero hay required quantity.
- Contributor và weekly/daily disposition là evidence append-only. Mỗi correction quyết định cũng invalidate predecessor rồi append ID/version mới trong cùng protected transaction; giữ nguyên reason/actor/time/version của quyết định cũ. Source/ledger change đặt `InvalidatedAt`, actor, reason và source revision tương ứng rồi append row active mới khi cần; current read lọc active, audit/history giữ cả row invalidated. Generated nullable active-owner fence bảo đảm tối đa một quyết định active trên mỗi owner.
- Reconciliation so sánh frozen `RequiredQuantity` với ledger-derived total issued; cùng ingredient xuất thêm phải aggregate vào đúng reconciliation row.
- Under/over tạo variance thật. Disposition chỉ được mở khi batch `IN_PROGRESS`, có linked issue và line cần xử lý; category/value hiển thị tiếng Việt, không raw enum/UUID/version/fingerprint.
- Issue notes, supplemental reasons và over-issue reasons phải xuất hiện trong detail/change history. Daily review resolves new note identities through the exact persisted issue line to its daily requirement; retained legacy daily/weekly-keyed notes remain scoped to that requirement, never assigned to a guessed individual issue. For daily-line batches, only daily overage can receive a completion disposition; untouched/under-issued dates require actual linked issue/supplemental evidence. The historical weekly match-or-disposition rule remains the explicit legacy branch, not a shortage waiver for daily lineage. Reload/deep-link giữ cùng batch và state; completion readiness for new lineage uses all-date WEEK_COMPLETE, not a selected date or net weekly cancellation.

### 9. Quyền, concurrency, audit và dữ liệu

- Mode không cấp quyền. Admin Data mutation vẫn cần Admin authority; issue/supplemental cần Warehouse authority; readiness/transfer dùng owner được định nghĩa; reconciliation disposition/completion dùng quyền tương ứng.
- Trong MRX, Admin Audit mặc định lọc `sourceFamily=MATERIAL_RECONCILIATION`; Admin có thể chủ động chọn `ALL`. Bảng và CSV dùng cùng scope, scope được giữ trong URL; giá trị thiếu/không hợp lệ fail-closed về MRX.
- Customer data scope hiện là intentional-global cho actor có `ReportAccess/report.read`; không suy hoặc thêm customer restriction khi chưa có claim/assignment authority chính thức.
- Mode/version và aggregate expected version phải recheck trong transaction trước durable write. Stale tab, stale batch, concurrent/double submit và wrong mode phải fail closed, không duplicate issue/movement/audit/idempotency.
- Mỗi committed `QuantityImportBatchId` chỉ có một reconciliation batch canonical. DB unique constraint là authority; retry cùng command trả canonical prior result, command khác cho source đã dùng phải conflict; muốn đối chiếu lại cần committed import authority mới. Supplemental dùng command identity mới cho từng giao dịch.
- Không hard-delete valid issue, issue line, stock movement, return, audit, contributor hoặc reconciliation history. Không reshape retained/protected batch và không fabricate evidence.
- Migration, concurrency, query-plan và retained-history evidence chỉ được chứng minh trên full clone run-owned `ipc_mrx_evidence_<run-id>` từ nguồn read-only `ipcmanagement`; target phải absent, Playwright prepared mode không sở hữu clone/drop, và cleanup failure là `BLOCKED_CLEANUP`. Typed-audit `EXPLAIN` phải được sinh từ chính production `MrxAuditScopeQuery`, không dùng bản SQL rút gọn. MySQL plan đủ bounded thì giữ `NOT_NEEDED`, không tạo index suy đoán. Đây không thay thế encrypted immutable provider archive/restore drill.

### 9.1. Ma trận vai trò trong MATERIAL_RECONCILIATION

- **Điều phối** sở hữu nguồn: thực đơn, lịch, số suất, preview/commit định lượng, READY và chuyển Kho. Không tạo phiếu xuất, disposition hoặc hoàn tất đối chiếu.
- **Thủ kho** sở hữu giao dịch kho: xem định lượng ngày, tạo phiếu xuất đầu tiên/bổ sung và xem lịch sử. Không xem phiếu nấu, chi tiết quyết định đối chiếu hoặc sửa nguồn.
- **Quản lý** sở hữu quyết định: xem chi tiết sai lệch, xử lý chênh lệch và hoàn tất đối chiếu. Không vào màn hình Kho, không xem phiếu nấu và không nhập số thực xuất thay Thủ kho.
- **Bếp trưởng** chỉ được xem/tải phiếu nấu theo phạm vi lô. Không được xem số xuất kho, sai lệch, disposition, màn hình Kho hoặc dữ liệu nguồn kỹ thuật.
- **Thu mua** không thuộc workflow MRX; không thấy điều hướng lô, Kho MRX, phiếu nấu hoặc các nút mutation MRX.
- **Admin** có quyền giám sát/khẩn cấp theo policy hệ thống và quản trị dữ liệu, nhưng giao diện vẫn trình bày owner nghiệp vụ tương ứng; audit phải giữ actor thật.
- Nút không thuộc authority phải ẩn, không chỉ disable. Deep-link/API vẫn phải trả `403`; ẩn điều hướng không phải ranh giới bảo mật.

### 9.2. Trình bày trạng thái và chi tiết giao dịch

- Lifecycle strip là owner của trạng thái lô thông thường. Không dựng cảnh báo “số suất thay đổi” chỉ từ `TRANSFERRED` hoặc `IN_PROGRESS`; chỉ cảnh báo khi projection có bằng chứng chênh lệch thật.
- Sau issue hoặc trong lúc projection ngày refetch, danh sách nguyên liệu phải giữ các dòng đã biết và chuyển sang read-only theo ledger facts; không được để tab chỉ còn khoảng trắng. Initial loading, error, legacy unavailable và ready-empty phải có surface riêng.
- Lô legacy không có daily lineage dùng unavailable/empty state trung tính và dẫn tới lịch sử; không trình bày như lỗi hệ thống hoặc lộ mã compatibility.
- Chi tiết phiếu xuất là bề mặt modal: khóa cuộn/tương tác nền, trap và trả focus, nội dung cuộn độc lập. Thông tin nghiệp vụ đứng trước; UUID/lineage nằm trong disclosure kỹ thuật mặc định đóng.
- Ghi chú của lô liên quan phải được đặt tên đúng phạm vi, không được trình bày như ghi chú riêng của phiếu khi lineage hiện tại chưa chứng minh quan hệ đó.

### 10. Evidence và quy tắc thực thi

- Full acceptance phải đi qua public UI/API từ import/select menu → corrections → servings → missing-BOM recovery → preview → commit → READY → transfer → initial manual issue → optional supplemental → reconciliation/disposition → completion/reload.
- E2E phải đối chiếu đồng thời DOM/browser state, request/response, backend state, DB transitions, lineage, tồn vật lý/lot/movement không đổi và render sau reload. Số lượng đối soát lấy từ đúng persisted issue lines, không từ stock delta. Screenshot một mình không phải PASS oracle.
- Disposable fixture chỉ được bootstrap declared master/start stock; hành vi từ menu import trở đi phải dùng public seams. Protected data không reset/seed/direct-write.
