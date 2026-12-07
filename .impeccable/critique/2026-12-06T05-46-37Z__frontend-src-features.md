---
target: frontend/src/features (MRX live UI)
total_score: 33
max_score: 40
na_heuristics: 
p0_count: 0
p1_count: 0
target_identity: "file:D:\\ki7\\PRN222 Doanh Nghiệp\\IPCManagement\\.worktrees\\mrx-full-audit-remediation-20261205\\frontend\\src\\features"
timestamp: 2026-12-06T05-46-37Z
slug: frontend-src-features
closed: false
---
Method: dual-agent (A: bffa4c82-9480-4a8a-99b7-08a98bdd8e3c · B: ef92d666-a495-4a47-b7e9-91bdcb8b4627)

## Design Health Score

| # | Dimension / Criterion | Score (/5) | Key Observation (Post-Remediation) |
|---|---|---:|---|
| 1 | Visual Hierarchy & Minimalist Clarity | 4.5 | Khung vận hành 3 vùng sạch, nền cool-slate tĩnh, tối đa 1 nút Primary chính mỗi ngữ cảnh (`D7`), `ReconciliationHeaderBranch` đồng bộ breadcrumb trên cả 5 tab, header `/warehouse?view=mrx-daily` xuống dòng huy hiệu trạng thái gọn dưới bộ chọn lô. |
| 2 | Consistency & Standards | 4.0 | `<Select>` hiển thị duy nhất 1 mũi tên Lucide trên tất cả các màn (`Dashboard`, `Warehouse`, `Chef`, `Reconciliation`) nhờ tách riêng `::-ms-expand` và `::picker-icon { display: none !important }`; chỉ còn 1 thẻ `<main>` duy nhất (`AppShell.tsx`). |
| 3 | Layout Stability & Responsive Fit (`1440×900` & `1024×768`) | 4.5 | Dashboard `1024×768` hiển thị trọn vẹn cột `Thao tác`; `/chef` ở `1440×900` hiển thị đủ `"Tổng lượng cần"`; `/warehouse?view=mrx-daily` bộ chọn lô `256px` không cắt tên và không chồng nút `"Tìm lô cũ"` (khoảng hở `10px`); `/reconciliation` giữ cột 0 gộp cố định và cuộn ngang mượt ở `1024×768`; modal `"Món & BOM đã đóng băng"` hiển thị đầy đủ 2 cột cuộn độc lập. |
| 4 | Typography, Density & Numeric Alignment | 4.0 | Toàn bộ khu vực MRX và `StateBoundary` đạt `>= 12px` (`D6`), số thập phân căn phải `tabular-nums`, mật độ bảng `40px–46.4px` (`T8`), độ tương phản `text-slate-500` đạt AA thay `text-slate-400` trên ô trống/chưa xuất. |
| 5 | Vietnamese Domain Microcopy & Anti-Enum Hygiene | 4.5 | 0 rò rỉ enum/entity PascalCase thô trên `Nhật ký kiểm toán`, `Hồ sơ đã chốt`, `Giao dịch kho` (`ReconciliationSupplementalDemand` -> `'Nhu cầu bổ sung đối soát'`); loại bỏ nhãn thừa `"Phân trang ..."` khỏi footer hiển thị. |
| 6 | Visibility of System Status & Navigation Control | 4.0 | `ReconciliationLifecycleStrip` giữ nguyên nhãn từ `1024px+`; mở `"Tìm kiếm"` giữ nguyên dải chuyển ngày `dayNavigation`; ghi nhận lưu ý phụ P2 về đồng bộ highlight sidebar khi mở `?view=completed` và route chuẩn `/reconciliation` thay vì `?view=lines`. |
| 7 | Error Prevention & Blocker Clarity (`UXR-02` / `UXR-05`) | 3.5 | Nút `"Xác nhận xuất kho"` khi bị khóa có wrapper `tabIndex={0}` kèm `title` và `aria-describedby="mrx-daily-submit-reason"` (`MrxDailyHeaderBranch.tsx:167-186`), bảng Đã chốt & Bếp có tooltip giải thích `"Chưa xác định"`, `"Theo từng đơn vị"`, `"Chưa đủ dữ liệu"`. Còn P2: hint chỉ dùng `title` / `.sr-only` chưa hiển thị trực quan cho người dùng thuần bàn phím/touch. |
| 8 | Design System & Token Discipline | 4.0 | `impeccable detect --json frontend/src/features` trả về **exit code `0` (`0` findings)**; 0 rò rỉ mã màu ngoài `index.css`; `813/813` unit/contract test và `31/31` test trình duyệt Playwright đạt xanh. |
| **Total** | | **33 / 40** | **Good (82.5%) — Tăng +10 điểm so với baseline (`23/40` -> `33/40`). P0: 0, P1: 0 trên phạm vi MRX đã xử lý.** |

## Design Specificity Verdict

**LLM assessment:** Giao diện đối soát MRX đạt tính nhất quán vận hành công nghiệp rõ rệt ("Quiet Operational"): toàn bộ các lỗi P0/P1 cản trở ở baseline (`<Select>` mũi tên kép, cột `"Tổng lượng cần"` tràn khỏi `1440×900`, modal `"Món & BOM đã đóng băng"` trắng, `D7` nút chính lặp trên từng dòng `/reconciliation`, ẩn thanh ngày khi tìm kiếm, lộ `"Phân trang ..."`, rò rỉ `ReconciliationSupplementalDemand`, nút `"Tìm lô cũ"` chồng ô ngày) đã được xử lý triệt để và xác nhận trên cả bản dựng tĩnh lẫn trình duyệt kết nối BE/DB thật.

**Deterministic scan:**
- `impeccable detect --json frontend/src/features`: **exit code `0`**, **`0` findings** (`[]`).
- `impeccable detect --json frontend/src`: **exit code `2`**, **`7` false positives** (`overused-font` cho `@font-face` `'Inter Variable'` tại `frontend/src/styles/index.css:4,12,20,28,36,44,52` — bắt buộc theo `docs/DESIGN.md` `D6`).

**Visual overlays:** Không khả dụng trong sandbox `webview_browser` (Web Worker cô lập không hỗ trợ `page.evaluate`/chèn overlay script). Tín hiệu xác minh sử dụng `impeccable detect --json` kết hợp kiểm tra trực tiếp đa độ phân giải (`1440×900`, `1024×768`), kiểm tra bounding-box Playwright và xem ảnh chụp thực tế.

## Priority Improvements Remaining (P2 Backlog)

1. **Tăng khả năng đọc tooltip cho người dùng thuần bàn phím/touch**: Thay hoặc bổ sung gợi ý hiển thị trực quan khi focus vào wrapper disabled `"Xác nhận xuất kho"` (`#mrx-daily-submit-reason` dùng `.sr-only` đọc trống trong `webview_browser`) và các nhãn `"Chưa xác định"` / `"Theo từng đơn vị"`.
2. **Độ tương phản `text-slate-400` & `D6` ở vài nhánh ngoài phạm vi MRX lõi**: `MrxCookingDishListBranch.tsx:133`, `WeeklyMenuImportModal.tsx:374`, `searchable-combobox.tsx:215,220`, `DashboardPage.tsx:319`.
3. **Đồng bộ highlight sidebar & tinh chỉnh nhỏ ở `1440×900`**: Highlight sidebar cho `/reconciliation?view=completed`, căn lề tiêu đề dài (`NHÓM NCC HIỆN HÀ...`, `NHU CẦU ĐÃ KH...`), thống nhất đơn vị hiển thị `Kilogram`/`kg` theo `T4`.
4. **Hỗ trợ URL alias `/reconciliation?view=lines`** nếu cần bookmark trực tiếp (hiện `routeRegistry.ts:79` đăng ký đường dẫn chuẩn là `/reconciliation`).

## Comparison vs Previous Baseline (`2026-12-06T03-29-31Z`)

- Score improved from **23 / 40** (`p0_count: 1`, `p1_count: 3`) to **33 / 40** (`p0_count: 0`, `p1_count: 0`).
- All baseline P0 & P1 items resolved and verified on live `http://localhost:5173` + Playwright (`31/31` pass) + Vitest (`813/813`).
