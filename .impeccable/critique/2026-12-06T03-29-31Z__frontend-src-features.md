---
target: frontend/src/features (MRX live UI)
total_score: 23
max_score: 40
na_heuristics: 
p0_count: 1
p1_count: 3
target_identity: "file:D:\\ki7\\PRN222 Doanh Nghiệp\\IPCManagement\\.worktrees\\mrx-full-audit-remediation-20261205\\frontend\\src\\features"
timestamp: 2026-12-06T03-29-31Z
slug: frontend-src-features
closed: true
---
Method: dual-agent (A: 42cb2497-a3e6-4b61-b884-ca7921b91bab · B: 145fa4fc-32d1-4ebf-bd08-61d0c6d64b24)

## Design Health Score

| # | Heuristic | Score | Key Issue |
|---|---|---|---|
| 1 | Visibility of System Status | 3 | 4-tier `StateBoundary` và `ReconciliationBlockerStrip` giữ ổn định tốt, nhưng `ReconciliationLifecycleStrip` ẩn nhãn 4/5 bước dưới `1536px`, `/chef?view=mrx-cooking` hiện `"Tổng suất trong ca: Chưa xác định"`, và `Hồ sơ đã chốt` hiện `"Chưa đủ dữ liệu"`. |
| 2 | Match Between System and Real World | 2 | Từ vựng bếp/kho đúng nghiệp vụ ở màn chính, nhưng `Nhật ký kiểm toán` lộ `ReconciliationSupplementalDemand` và `"Trạng thái chưa nhận diện"` (`utils/formatters.ts`); footer lộ `"Phân trang ..."` (`PaginationBar.tsx`); `Hồ sơ đã chốt` hiện `"Theo từng đơn..."` / `"Chưa đủ dữ liệu"`. |
| 3 | User Control and Freedom | 3 | `Modal`, `Popover` (`Tải / In`) và tìm kiếm hỗ trợ `Escape` + trả focus đúng nút mở; `useDirtyNavigation` giữ an toàn nháp. Mở tìm kiếm trên `ReconciliationLinesFilterToolbar` che mất dải chọn ngày `dayNavigation`. |
| 4 | Consistency and Standards | 2 | Toàn bộ `<Select>` hiển thị 2 mũi tên cạnh nhau (`▼ ⌄`) và gãy dòng trong ô `36px`; 2 thẻ `<main>` lồng nhau (`AppShell.tsx` + `WorkspaceFrame.tsx`); vi phạm `D7` trên `/reconciliation` khi `"Xử lý chênh lệch"` dùng nút Primary ở mọi dòng; title của `Nhật ký kiểm toán` lệch với 4 leaf anh em. |
| 5 | Error Prevention | 3 | Có `ConfirmDialog` trước khi chốt sổ, `VietnameseDateInput`, và `ActionGuard`. Nút `"Xác nhận xuất kho"` khi bị khóa trên `/warehouse?view=mrx-daily` disabled im lặng không tooltip/giải thích (`UXR-02`); modal `"Món & BOM đã đóng băng"` có phần thân trắng trống khi mở trên `/weekly-menu?view=mrx-batch`. |
| 6 | Recognition Rather Than Recall | 2 | Thanh vòng đời chỉ còn số `1–5` dưới `1536px`; cột `"Tổng lượng cần"` (`/chef` ở `1440×900`) và cột `"Chênh lệch"` / `"Thao tác"` (`/reconciliation` ở `1024×768`) bị tràn/cắt; `/reconciliation` ghim `colIdx === 0` (`Mã nguyên liệu`) thay vì tên nguyên liệu. |
| 7 | Flexibility and Efficiency of Use | 2 | Có `"Điền đủ toàn bộ"`, `"Giải trình hàng loạt"`, roving tabindex trên `DataGrid`. Thiếu phím tắt thao tác nhanh (`/` vào `LocalFindBar`), thiếu `TablePreferencesControl`, và tìm kiếm làm mất thanh chuyển ngày. |
| 8 | Aesthetic and Minimalist Design | 2 | Nền cool-slate và phân cấp `/` gọn (`40px`, <=2 badge/dòng). Nhiễu thị giác từ 2 mũi tên `<Select>`, chữ `"Tháng 11"` gãy dòng, `"Phân trang ..."` thừa ở footer, và chồng 4 thanh công cụ trên `/reconciliation`. |
| 9 | Help Users Recognize, Diagnose, and Recover from Errors | 3 | Banner xung đột `409` cho `"Tải lại dữ liệu mới nhất"` / `"Gửi lại cùng mã lệnh"`, tự focus ô thiếu suất. Disabled `"Xác nhận xuất kho"` thiếu lý do (`UXR-02`), modal đóng băng trắng nội dung không báo lỗi/trạng thái, và `"Chưa xác định"` báo sai trạng thái tổng suất ca. |
| 10 | Help and Documentation | 1 | Không có chú giải thuật ngữ MRX, giải thích công thức hay hướng dẫn ngay tại ngữ cảnh; gợi ý tìm kiếm bị đặt trong `sr-only` (`LocalFindBar.tsx`). |
| **Total** | | **23/40** | **Acceptable (20–27)** — Nền tảng kiến trúc & bảo vệ dữ liệu tốt nhưng lỗi hiển thị control, tràn bảng, thuật ngữ rò rỉ và tải nhận thức cao (`6/8 FAIL`) cần xử lý trước nghiệm thu. |

## Design Specificity Verdict

**LLM assessment:** Kiến trúc sản phẩm được may đo rõ cho chuỗi cung ứng bếp ăn công nghiệp ("Quiet Operational": cool-slate phẳng, viền hairline, `<Num>` 6 chữ số thập phân `tabular-nums`, dải `ReconciliationLifecycleStrip`, và `ReconciliationBlockerStrip`). Tuy vậy, mức hoàn thiện giao diện mới đạt nửa chừng: các control nền (`<Select>` mũi tên kép, gãy dòng ở ô `36px`), nhãn `sr-only` lộ ra UI (`"Phân trang ..."`), cột nghiệp vụ cốt lõi bị tràn cắt ngay ở `1440×900` (`/chef`) và `1024×768` (`/warehouse`, `/reconciliation`), cùng dữ liệu thô (`ReconciliationSupplementalDemand`, `"Chưa đủ dữ liệu"`) làm giảm độ tin cậy của một bàn điều khiển vận hành cấp doanh nghiệp.

**Deterministic scan:** `impeccable detect --json frontend/src/features` trả về **exit code `0`** (`0` findings trên 84 tệp `.ts/.tsx`), nhưng công cụ cảnh báo rõ chỉ chạy regex tĩnh và **không chạy các rule cần DOM đã render** như `tiny-text` hay `low-contrast`. Khi quét rộng `frontend/src`, detector trả về **exit code `2`** với **7 cảnh báo `overused-font`** trên `@font-face` `'Inter Variable'` trong `frontend/src/styles/index.css` (dòng `4, 12, 20, 28, 36, 44, 52`) — đây là **7/7 false positive** vì `docs/DESIGN.md` (`D6`) chỉ định bắt buộc `Inter Variable` cho đầy đủ dấu tiếng Việt và chống giật chữ (`font-display: optional`). Toàn bộ lỗi giao diện nghiêm trọng nhất (mũi tên đôi, cắt cột, modal trắng, `<main>` lồng nhau, focus ring yếu) đều chỉ lộ ra qua kiểm thử trình duyệt sống của luồng A.

**Visual overlays:** **Không khả dụng** trong sandbox trình duyệt (`webview_browser` cô lập trong Web Worker, không hỗ trợ `page.evaluate` / chèn `<script>` động nên bỏ qua `live-server` và không có overlay trong tab người dùng; luồng B cũng gặp `401` với mật khẩu E2E khi đăng nhập). Tín hiệu thay thế gồm quét CLI regex kết hợp ảnh chụp và walkthrough trình duyệt trực tiếp ở luồng A (`final_step_47.png`).

## Overall Impression

Khung vận hành 3 vùng và cơ chế an toàn dữ liệu (`StateBoundary`, xử lý `409`, `ConfirmDialog`, `ReconciliationBlockerStrip`) của MRX rất vững chắc, đặc biệt trên màn hình `/` (`Tổng quan`). Điểm nghẽn lớn nhất là độ chính xác hiển thị ở các màn hình chiều sâu: Bếp trưởng bị mất cột `"Tổng lượng cần"` ngay trên màn desktop `1440×900`, các trạm ở `1024×768` bị cắt cột chênh lệch/thao tác, cùng loạt lỗi đồng bộ UI/UX (`<Select>` 2 mũi tên, nhãn `"Phân trang ..."`, nút disabled câm, và `6/8` tiêu chí Cognitive Load chưa đạt).

## What's Working

1. **Kiến trúc tải 4 cấp độ không giật (Zero CLS) & Dẫn đường điểm nghẽn (`ReconciliationBlockerStrip`)**: `StateBoundary` và `WorkbenchSkeleton` giữ ổn định hình học khi tải, không xóa bảng khi đổi lọc/trang; `ReconciliationBlockerStrip` chỉ rõ nguyên nhân chưa thể chốt và dẫn thẳng tới `/warehouse?view=mrx-daily`.
2. **Kỷ luật đóng mở Overlay & Bảo vệ nháp (`Modal`, `Popover`, `useDirtyNavigation`)**: Các hộp thoại và popover (`Tải / In`) đều hỗ trợ `Escape`, bẫy `Tab` và trả focus chính xác về nút kích hoạt; đổi route khi đang sửa sẽ chặn mất dữ liệu.
3. **Bề mặt Quiet Operational mẫu mực trên `/` (`Tổng quan`)**: Dải 4 KPI, bảng `Lô đối soát` (chiều cao dòng `40px` theo `T8`, <=2 badge/hàng theo `S0–S2`, số liệu `tabular-nums`, đúng 1 nút Primary `"Lập lô mới"` theo `D7`).

## Priority Issues

1. **[P0] Cắt cột nghiệp vụ cốt lõi trên `1440×900` & `1024×768`, và thân modal `"Món & BOM đã đóng băng"` trắng trống**
   - **What**: Trên `/chef?view=mrx-cooking` (`1440×900`), bảng BOM (`MrxCookingDishListBranch.tsx:88, 126`, `min-w-[760px]`) tràn khung chi tiết `~699px`, làm khuất cột `"Tổng lượng cần"`. Ở `1024×768`, các bảng trên `/reconciliation` (`min-w-[1140px]`), `/warehouse?view=mrx-daily`, `Lịch sử giao dịch kho` và `Hồ sơ đã chốt` bị cắt cột `Chênh lệch`/`Thao tác`. Trên `/weekly-menu?view=mrx-batch`, mở modal `"Món & BOM đã đóng băng"` (`MrxBatchDishesModal.tsx`) ra phần thân trắng trống.
   - **Why it matters**: Bếp trưởng không đọc được lượng nguyên liệu cần nấu; Thủ kho/Quản lý trên tablet bị mất nút thao tác; và modal BOM đóng băng bị trắng làm gãy bước kiểm chứng nguồn.
   - **Fix**: Bỏ `min-w-[760px]` cứng hoặc nới độ rộng panel chi tiết ở `MrxCookingDishListBranch.tsx`; gộp `Mã nguyên liệu` vào dưới `Tên nguyên liệu` làm cột cố định đầu tiên để bảng `1024px` không tràn cột hành động/chênh lệch; và sửa layout `flex-1 min-h-0` + state fallback trong `MrxBatchDishesModal.tsx`.
   - **Suggested command**: `/impeccable adapt`

2. **[P1] Rò rỉ tên entity/nhãn ẩn ra UI, tính sai `"Tổng suất trong ca"`, và cột trống `"Chưa đủ dữ liệu"` ở `Hồ sơ đã chốt`**
   - **What**: `Nhật ký kiểm toán` lộ `ReconciliationSupplementalDemand` và `"Trạng thái chưa nhận diện"` (`utils/formatters.ts:149, 204`); `MrxCookingWorkbench.tsx:187-197` luôn hiển thị `"Tổng suất trong ca: Chưa xác định"`; `PaginationBar.tsx:37` hiển thị công khai chữ `"Phân trang ..."`; `Hồ sơ đã chốt` (`ReconciliationCompletedBranch.tsx:40, 48`) hiện `"Theo từng đơn..."` và `"Chưa đủ dữ liệu"` trên cả 5/5 lô đã chốt.
   - **Why it matters**: Vi phạm `UXR-04` và làm người dùng nghi ngờ sai lệch số liệu tài chính/kiểm toán ngay ở màn hình chốt sổ cuối cùng.
   - **Fix**: Bổ sung từ điển tiếng Việt đầy đủ trong `utils/formatters.ts`; sửa cách tính `totalFilteredServings` trong `MrxCookingWorkbench.tsx`; chuyển `{label}` ở `PaginationBar.tsx:37` thành `sr-only`; và kiểm tra/thay nhãn nghiệp vụ đúng cho các cột tổng hợp ở `ReconciliationCompletedBranch.tsx`.
   - **Suggested command**: `/impeccable clarify`

3. **[P1] Quá tải nhận thức (`6/8 FAIL` Cognitive Load), vi phạm `D7` trên `/reconciliation`, và ẩn nhãn vòng đời dưới `1536px`**
   - **What**: `ReconciliationLinesFilterToolbar.tsx:53-126` nhồi `12–13` nút cùng lúc (4 điểm quyết định trên MRX vượt ngưỡng `>4` lựa chọn) và mở ô tìm kiếm làm biến mất thanh chọn ngày `dayNavigation`; `reconciliationColumns.tsx:133` đặt nút Primary `variant="default"` (`"Xử lý chênh lệch"`) ở mọi dòng cạnh nút `"Chốt đối soát tuần"` (`D7`); `.mrx-lifecycle-step-label` (`index.css:218-242`) ẩn chữ bước `1–5` dưới `1536px`.
   - **Why it matters**: Buộc người dùng vừa nhớ quy trình vừa rà soát hàng chục nút đồng cấp, và không thể lọc kết hợp đổi ngày trong một lượt.
   - **Fix**: Hạ `"Xử lý chênh lệch"` theo dòng về `variant="outline"`; tách tìm kiếm khỏi `dayNavigation` và gom 4 bộ lọc trạng thái vào dropdown/segmented control `<=4` mục; giữ nhãn rút gọn cho vòng đời 5 bước từ `1024px` trở lên.
   - **Suggested command**: `/impeccable distill`

4. **[P1] Lỗi `<Select>` hai mũi tên & gãy dòng, nút `"Xác nhận xuất kho"` khóa im lặng (`UXR-02`), và 2 thẻ `<main>` lồng nhau**
   - **What**: Mọi `<Select>` (`select.tsx:63,93`) hiển thị cả mũi tên trình duyệt lẫn `ChevronDown`, và `"Tháng 11"` / `"ANV - AMANN"` gãy 2 dòng trong ô `36px`; nút `"Xác nhận xuất kho"` trên `/warehouse?view=mrx-daily` bị disabled không lý do (`UXR-02`); `AppShell.tsx:467` và `WorkspaceFrame.tsx:38` lồng 2 thẻ `<main>`; header của `Nhật ký kiểm toán` (`ReconciliationHeaderBranch.tsx:85-86`) lệch breadcrumb/title so với 4 leaf còn lại.
   - **Why it matters**: Lỗi hiển thị cơ bản xuất hiện ở mọi màn hình, người vận hành mới bị kẹt trước nút khóa im lặng, và landmark `<main>` kép gây lỗi điều hướng trợ năng.
   - **Fix**: Áp `appearance-none whitespace-nowrap` chuẩn xác cho `select.tsx` và nới độ rộng `.mrx-month-selector` / `.mrx-customer-selector`; đổi `<main>` ở `WorkspaceFrame.tsx:38` thành `<div>`; thêm giải thích/tooltip cạnh nút `"Xác nhận xuất kho"` khi bị khóa; và đồng bộ header trên cả 5 leaf của `/reconciliation`.
   - **Suggested command**: `/impeccable polish`

5. **[P2] Chỉ báo focus yếu (`1px` xám nhạt), thiếu `scrollLabel` cuộn bảng bằng phím, và mật độ dòng Kho vượt `T8`**
   - **What**: `button.tsx:11`, `select.tsx:64`, `AppShell.tsx:314` dùng `ring-1 ring-slate-400` thay cho biến `--focus-ring` (`#2563eb`, `2px`) đã khai báo trong `index.css:77-79`; các bảng cuộn ngang trong `/reconciliation` thiếu `scrollLabel` nên không có `tabIndex={0}` (`DataGrid.tsx:111-113`); và dòng dữ liệu `/warehouse?view=mrx-daily` cao `46.4px` vượt chuẩn `36–40px` (`T8`).
   - **Why it matters**: Giảm khả năng tiếp cận bàn phím/WCAG AA (`NFR-UI-04`) và giảm số dòng quan sát đồng thời của Thủ kho.
   - **Fix**: Đổi focus ring sang `--focus-ring` (`2px`), bổ sung `scrollLabel` + phím tắt `/` vào `LocalFindBar`, và rút gọn 2 dòng Tên/Mã trong `MrxDailyLinesBranch.tsx` xuống chuẩn `40–44px`.
   - **Suggested command**: `/impeccable harden`

## Persona Red Flags

- **Alex (Power User / Điều phối)**: Mở tìm kiếm trên `/reconciliation` làm biến mất dải ngày `T2..T7`; thiếu phím tắt `/` vào `LocalFindBar` và thiếu `TablePreferencesControl`; thao tác kiểm tra nhanh `"Món & BOM đã đóng băng"` bị chặn bởi modal thân trắng.
- **Sam (Accessibility-Dependent)**: 2 thẻ `<main>` lồng nhau ở cả 5 route; focus ring `ring-1 ring-slate-400` độ tương phản thấp; bảng tràn ngang trong `/reconciliation` thiếu `scrollLabel`/`tabIndex={0}` khiến bàn phím không cuộn tới cột `Thao tác`; chuỗi `"Phân trang ..."` thừa lặp lại `aria-label`.
- **Jordan (First-Timer / Thủ kho mới)**: Nút `"Xác nhận xuất kho"` trên `/warehouse?view=mrx-daily` bị disabled im lặng khi ngày đã xuất đủ `29/29`; thanh vòng đời chỉ còn số `1–5` dưới `1536px`; gặp chữ tiếng Anh `ReconciliationSupplementalDemand`, `"Chưa xác định"`, và `"Chưa đủ dữ liệu"` ở màn chốt sổ.

## Minor Observations

- Cột ghim `colIdx === 0` trên `/reconciliation` (`reconciliationColumns.tsx:24-35`) đang ghim `Mã nguyên liệu` (bị cắt `ING-010518B6F8 ..`) thay vì `Tên nguyên liệu thực phẩm`.
- `ReconciliationBlockerStrip.tsx:49` dùng `truncate` trên banner `h-11`, làm cắt cụt phần cuối câu giải thích ở `1024×768`.
- `index.css:77-79` đã định nghĩa `--focus-ring` chuẩn nhưng chưa được `Button`, `Select`, `AppShell` sử dụng.

## Questions to Consider

- Nếu buộc giữ duy nhất 1 Primary CTA (`D7`) trên `/reconciliation`, thao tác chính của Quản lý là `"Chốt đối soát tuần"` hay xử lý từng dòng chênh lệch?
- Với bảng tràn ở `1024×768` và `1440×900` (`/chef`), có thể gộp cột `Mã + Tên nguyên liệu` thành 1 cột định danh để loại bỏ hoàn toàn thanh cuộn ngang hay giữ tách cột và đổi cột ghim sang `Tên nguyên liệu`?
- Có thể ẩn hẳn văn bản `"Phân trang ..."` sang `sr-only` trên toàn bộ bảng dùng `PaginationBar` để thu gọn chân trang hay không?
