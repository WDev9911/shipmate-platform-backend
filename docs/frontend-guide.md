# Hướng dẫn cho Frontend (đọc cả bởi AI của FE)

Cập nhật: 2026-12-27 (mục 2.28: lịch sử bản nộp, 5 sự kiện realtime, chặng hiện tại, lý do không tự nộp; có migration `AddAutoSubmitIssue`). Trước đó: 2026-12-26, nhánh `feature/webhook-main-check` (thêm mục 2.26: kiểm `main` ngay khi có push hoặc pull request được merge, **không có migration, không đổi API**; mục 4.11 thêm sự kiện `pull_request`). Trước đó cùng ngày, nhánh `feature/github-webhook` (mục 2.25: push lên nhánh staging là tự nộp; cấu hình mới `GitHubApp:WebhookSecret`, mục 4.11). Lần trước nữa: 2026-12-22, nhánh `feature/be-plan-v4` (thêm mục 2.17 đến 2.24: giới hạn gọi AI, tiêu chí chấp nhận, câu hỏi làm rõ, bỏ Frontend/Backend khỏi DEFINE, deadline và tóm tắt Ship Card, "Không đạt" ở VERIFY, workspace lưu trữ chỉ đọc, huỷ lời mời; **có 3 migration mới `AddAcceptanceCriteria`, `AddDeadlineAndDeliverySummary`, `AddVerificationNeedsFix`**, xem mục 4.2). File này gom những gì Frontend cần biết khi nối với backend ShipMate: **thay đổi API gần đây**, **luồng GitHub** và **cách chạy GitHub ở máy local**. Chi tiết nội bộ của từng luồng nằm ở `docs/flows/` (không bắt buộc đọc).

> **Ghi chú cho AI đang đọc file này.** Khi viết code Frontend:
> 1. Dựa vào `errorCode` (chuỗi cố định) để quyết định hiển thị, **không** dựa vào `title` hay `detail` (câu chữ có thể đổi).
> 2. Không tự đoán tên trường. Dùng đúng tên ở các bảng dưới (JSON là camelCase).
> 3. Không ghi secret (`ClientSecret`, khóa riêng của GitHub App, `Resend` key) vào code hay vào file nào được commit.
> 4. Các lời gọi cần cookie (đăng nhập, refresh, GitHub) phải dùng `credentials: 'include'`.

---

## 1. Thông tin chung

| Mục | Giá trị |
|---|---|
| API local (HTTPS, dùng cái này) | `https://localhost:7138` |
| API local (HTTP, chỉ để thử nhanh, không dùng cho GitHub) | `http://localhost:5140` |
| Swagger | `https://localhost:7138/swagger` |
| Origin của Frontend (CORS chỉ cho phép đúng cái này) | `http://localhost:3000` (cấu hình `App:FrontendBaseUrl`) |
| Xác thực | `Authorization: Bearer <accessToken>`; refresh token nằm trong cookie httpOnly |
| SignalR hub | `/hubs/workspace` (token gửi qua query `access_token`) |

**Định dạng lỗi** (RFC 7807, mọi lỗi nghiệp vụ đều có `errorCode`):

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.10",
  "title": "Conflict",
  "status": 409,
  "detail": "Mô tả bằng tiếng Anh, có thể hiển thị tạm.",
  "instance": "/api/workspaces/<id>/...",
  "errorCode": "GITHUB_DISCONNECT_BLOCKED_BY_LINKED_WORKSPACES",
  "details": { "installUrl": "..." }
}
```

- `details` chỉ có ở một số lỗi (ví dụ `GITHUB_APP_NOT_INSTALLED` có `installUrl`).
- **Mới:** `title` giờ theo mã HTTP (409 là `Conflict`, 403 là `Forbidden`, 502 là `Bad Gateway`; 400 vẫn là `Bad request`). Trước đây mọi lỗi đều là `Bad request`.
- Lỗi nhập sai (400) có `errorCode: "VALIDATION_FAILED"` và `errors` theo từng trường.

---

## 2. Thay đổi API cần Frontend xử lý

### 2.1. Chấp nhận lời mời vào workspace (có thay đổi hành vi)

`POST /api/workspaces/{id}/members/accept` với body `{ "skillLevel": 1..5 }`.

**Mới:** người dùng **phải đã kết nối GitHub** mới chấp nhận được, vì thành viên được tự mời vào repo của workspace.

| Trường hợp | Kết quả |
|---|---|
| Chưa kết nối GitHub | `400`, `errorCode: "GITHUB_REQUIRED_TO_JOIN"`. Lời mời **vẫn ở trạng thái `Invited`** |
| Đã kết nối GitHub | `200`, trả thành viên với trường mới `repoInvite` |

**Việc FE cần làm:** khi nhận `GITHUB_REQUIRED_TO_JOIN`, chuyển người dùng sang bước kết nối GitHub (mục 3.2), xong quay lại cho họ bấm chấp nhận lại. Người đăng nhập bằng GitHub luôn đã có GitHub nên không gặp lỗi này; chỉ người đăng ký bằng email và mật khẩu mới gặp.

**Trường mới `repoInvite`** (chỉ có trong phản hồi của Accept, các nơi khác là `null`):

| Giá trị | Ý nghĩa | Gợi ý hiển thị |
|---|---|---|
| `sent` | Đã gửi lời mời vào repo trên GitHub | "Hãy chấp nhận lời mời tại github.com/<owner>/<repo>/invitations" (người dùng phải bấm chấp nhận bên GitHub) |
| `alreadyHasAccess` | Người này đã có quyền vào repo | Không cần nói gì |
| `noRepo` | Workspace chưa liên kết repo | Không cần nói gì; khi Manager liên kết repo, họ sẽ được mời |
| `failed` | Mời thất bại (GitHub lỗi hoặc từ chối) | "Chưa mời được vào repo, nhờ Manager thêm tay" |

Chấp nhận thành công **không bao giờ** bị chặn vì GitHub lỗi: chỉ `repoInvite` là `failed`.

### 2.2. Xóa thành viên

`DELETE /api/workspaces/{id}/members/{userId}` (chỉ Manager), **tham số mới** `?force=true`.

**Mới:** khi xóa, backend gỡ người đó khỏi repo trên GitHub **trước**, rồi mới đổi trạng thái.

| Kết quả | Ý nghĩa |
|---|---|
| `204` | Đã gỡ khỏi repo (nếu có) và đã xóa khỏi workspace |
| `502`, `GITHUB_REVOKE_FAILED` | Chưa gỡ được quyền trên repo. **Chưa xóa gì**, thành viên vẫn ở lại. Cho Manager thử lại |
| `404` | Người đó không còn là thành viên đang hoạt động |

Với `?force=true`, backend xóa **dù GitHub lỗi** và ghi lại dấu vết trong audit trail. Chỉ nên hiện nút này **sau khi** `GITHUB_REVOKE_FAILED`, kèm cảnh báo: "Người này có thể vẫn còn quyền vào repo; hãy gỡ tay trên GitHub".

### 2.3. Liên kết, bỏ liên kết, đổi repo

| API | Thay đổi |
|---|---|
| `POST /api/workspaces/{id}/github/link` `{ "owner", "name" }` | Sau khi liên kết, mọi thành viên đang hoạt động (trừ Manager) **được mời vào repo**. Nếu workspace đang liên kết repo khác, các thành viên bị gỡ khỏi repo cũ trước; lỗi thì **giữ nguyên liên kết cũ** (`GITHUB_REVOKE_FAILED`) |
| `DELETE /api/workspaces/{id}/github` | Gỡ mọi thành viên (trừ Manager) khỏi repo trước rồi mới bỏ liên kết. Có thể trả `502 GITHUB_REVOKE_FAILED`, cho thử lại |

**Liên kết lại khóa lại nhánh đã giao:** sau khi liên kết (kể cả liên kết lại cùng repo, hoặc đổi sang repo khác), backend khóa lại mọi nhánh `feature/…` đã giao cho người giữ feature. Nhánh nào khóa lỗi thì `branchCreated` về `false` ở `GET .../assignments`, cho người giữ feature bấm thử lại (`POST .../assignments/{featureId}/branch`). Khi đổi sang repo khác, nhánh được tạo mới trong repo mới từ nhánh chính của repo đó.

Bỏ liên kết (và đổi sang repo khác) gỡ phần ShipMate đã đặt trên repo cũ: bộ khóa nhánh `feature/**` và check bắt buộc `ShipMate Scope Check` của nhánh chính. Các quy tắc khác của chủ repo giữ nguyên. Nếu việc dọn này thất bại thì việc bỏ liên kết vẫn thành công; chủ repo dọn tay (ghi lại trong audit).

### 2.4. Ngắt kết nối GitHub

`DELETE /api/auth/github/connection`. **Mới:** bị chặn (`409`, `GITHUB_DISCONNECT_BLOCKED_BY_LINKED_WORKSPACES`) khi người đó là **thành viên đang hoạt động của bất kỳ workspace nào** đang hoạt động, kể cả workspace chưa liên kết repo (vì thành viên được mời vào repo bằng tên GitHub). Cần rời workspace, hoặc workspace phải được archive, trước khi ngắt kết nối. Các lỗi khác đã có: `GITHUB_DISCONNECT_REQUIRES_PASSWORD` (tài khoản chưa có mật khẩu).

### 2.5. Bảng mã lỗi liên quan GitHub

| `errorCode` | HTTP | Khi nào | FE nên làm |
|---|---|---|---|
| `GITHUB_NOT_CONNECTED` | 400 | Chưa kết nối GitHub, **hoặc token hết hạn mà không làm mới được** (backend tự làm mới bằng refresh token; chỉ khi refresh token hết hạn hoặc bị thu hồi mới phải kết nối lại), khi liệt kê hoặc liên kết repo; cũng khi nhận feature mà chưa có tên GitHub | Cho nút "Kết nối lại GitHub" (mục 3.2) |
| `GITHUB_REQUIRED_TO_JOIN` | 400 | Accept lời mời khi chưa có GitHub | Dẫn qua bước kết nối GitHub rồi quay lại |
| `GITHUB_ACCOUNT_ALREADY_LINKED` | 409 | Tài khoản GitHub này đã gắn với người dùng khác | Báo rõ, không thử lại được bằng tài khoản này |
| `GITHUB_REPO_NOT_ACCESSIBLE` | 403 | Manager không có quyền với repo đã chọn | Báo lỗi |
| `GITHUB_APP_NOT_INSTALLED` | 409 | Chưa cài GitHub App của ShipMate lên repo. `details.installUrl` là link cài | Mở `installUrl`, cài xong cho liên kết lại |
| `GITHUB_REPO_EMPTY` | 409 | Liên kết repo chưa có commit nào (không có nhánh chính để bảo vệ). Không đổi gì | Nhắn tạo một commit đầu tiên (README là đủ) rồi liên kết lại |
| `GITHUB_APP_UNINSTALLED` | 409 | App đã bị gỡ khỏi repo | Hướng dẫn cài lại |
| `GITHUB_REVOKE_FAILED` | 502 | Không gỡ được quyền trên repo | Cho thử lại (hoặc `?force=true` ở mục 2.2) |
| `GITHUB_REQUEST_FAILED` | 502 | GitHub không trả lời đúng | Cho thử lại |
| `GITHUB_DISCONNECT_BLOCKED_BY_LINKED_WORKSPACES` | 409 | Đang là thành viên workspace có repo | Giải thích; cần rời hoặc nhờ Manager bỏ liên kết |
| `GITHUB_DISCONNECT_REQUIRES_PASSWORD` | 400 | Tài khoản không có mật khẩu | Yêu cầu đặt mật khẩu trước |
| `GITHUB_EMAIL_UNAVAILABLE` | 400 | Đăng nhập GitHub nhưng GitHub không trả email xác minh | Báo lỗi |

### 2.6. Kiểm tra cài đặt BUILD

`GET /api/workspaces/{id}/setup` (chỉ Manager). Phản hồi:

```json
{
  "ready": false,
  "repoLinked": true,
  "appInstalled": true,
  "mergeGateEnabled": true,
  "repoIsOrganization": true,
  "governanceSuspended": false,
  "membersWithoutSkill": ["<userId>"],
  "membersWithoutGitHub": ["<userId>"]
}
```

**Repo riêng tư của tài khoản cá nhân trên gói GitHub miễn phí** liên kết được nhưng `mergeGateEnabled: false` (GitHub không cho đặt luật bảo vệ nhánh ở gói đó), nên `ready` sẽ là `false`: hiện cảnh báo "nhánh chính và nhánh feature chưa khóa được, nâng gói hoặc chuyển repo công khai". Nhánh feature vẫn được tạo, chỉ không được khóa.

`repoIsOrganization: false` không chặn `ready`, chỉ nên hiện cảnh báo: repo cá nhân thì khóa `main` yếu hơn. Với quy tắc mới (Accept cần GitHub), `membersWithoutGitHub` chủ yếu bắt người đã ngắt kết nối sau khi vào.

### 2.7. Đăng ký và gửi lại mã xác minh khi mail không gửi được

`POST /api/auth/register` và `POST /api/auth/resend-verification` trước đây trả `500` chung chung khi dịch vụ gửi mail từ chối (địa chỉ không hợp lệ, hoặc môi trường dev chỉ gửi được tới email chủ tài khoản Resend). Giờ:

| Tình huống | Kết quả | Việc Frontend làm |
|---|---|---|
| Mail gửi được | Như cũ | Chuyển sang màn nhập mã |
| Mail không gửi được, **gồm cả khi Resend không phản hồi trong 10 giây** | `502`, `errorCode: "EMAIL_DELIVERY_FAILED"` (nếu Resend không phản hồi thì sau khoảng 10 giây, trước khi Frontend hết 30 giây chờ). **Tài khoản vẫn được tạo** (chưa xác minh) | Chuyển sang màn nhập mã kèm thông báo "chưa gửi được mail" và nút **Gửi lại mã** (`resend-verification`). **Không** cho đăng ký lại: sẽ báo `EMAIL_ALREADY_EXISTS` (409) |
| `forgot-password` mà mail không gửi được | Vẫn `200` như mọi trường hợp | Không đổi (cố ý im lặng để không lộ email nào có tài khoản) |

### 2.8. Trang "đã cài GitHub App" (Frontend tự làm, backend không có endpoint)

Sau khi người dùng cài GitHub App của ShipMate (`https://github.com/apps/<slug>/installations/new`, backend trả sẵn link này trong `details.installUrl` của lỗi `GITHUB_APP_NOT_INSTALLED`), GitHub **chuyển trình duyệt** về "Setup URL" đã cấu hình trong App, kèm query:

```
<SetupURL>?installation_id=179845973&setup_action=install
```

- `setup_action` là `install` (cài mới) hoặc `update` (đổi quyền hoặc đổi danh sách repo của bản cài sẵn có).
- **Backend không có endpoint cho đường dẫn này** (đang trả 404 nếu Setup URL trỏ vào backend, ví dụ `/api/github/app/installed`). Đó là trang cho người dùng, nên thuộc về frontend.
- **Việc cần làm:**
  1. Đặt Setup URL của App (GitHub → Settings → Developer settings → GitHub Apps → App → mục *Post installation*) trỏ tới **một route của frontend**, ví dụ `/github/installed`. Nhờ người giữ App cấu hình, môi trường dev và production dùng App khác nhau nên URL khác nhau.
  2. Route đó hiện thông báo "Đã cài xong" và đưa người dùng về **màn liên kết repo** của workspace (mục 3.3) để bấm liên kết lại.
  3. **Không cần gửi `installation_id` cho backend.** Khi liên kết, backend tự tìm bản cài theo `owner/repo` (`POST /api/workspaces/{id}/github/link`). Setup URL chỉ có một giá trị cho cả App nên không mang được id workspace; nếu cần quay lại đúng workspace, lưu id workspace ở frontend (ví dụ `sessionStorage`) trước khi mở link cài.
- **Sau khi cài lại App cho workspace đang bị `governanceSuspended`:** không cần làm gì thêm ở backend. Lần submit kế tiếp tự xóa cờ và cập nhật `installationId`. Frontend có thể gọi `GET /api/workspaces/{id}/setup` sau khi quay lại, nhưng cờ chỉ tự xóa ở lần submit kế tiếp, nên màn hình nên báo "hãy submit lại để tiếp tục". Nhánh feature nhận lúc App vắng (`branchCreated: false`) thử lại bằng `POST /api/workspaces/{id}/assignments/{featureId}/branch`.

### 2.9. Cảnh báo Drift có thêm lý do (`trigger`) và danh sách `findings`

Từ nay một submission bị `Drift` khi **điểm thấp hơn ngưỡng** *hoặc* **AI nêu ít nhất một đoạn code ngoài phạm vi** (`findings`), kể cả khi điểm cao. Nên cảnh báo có thể mang điểm cao hơn ngưỡng (ví dụ điểm 0.85, ngưỡng 0.75); đừng chỉ hiện hai con số đó.

`GET /api/workspaces/{id}/build/alerts` (và các phản hồi Acknowledge, Override) trả thêm:

| Trường | Ý nghĩa |
|---|---|
| `trigger` | `"Findings"`: có code ngoài phạm vi (điểm có thể cao). `"LowConfidence"`: điểm thấp, AI không nêu gì cụ thể. `"Both"`: cả hai |
| `findings` | `[{ "file", "description" }]`: file và lý do AI cho là ngoài phạm vi. Rỗng khi `trigger` là `LowConfidence` |

Sự kiện SignalR `DriftAlertTriggered` có thêm `trigger` (không kèm `findings`; lấy danh sách qua `GET .../alerts`).

**Gợi ý hiển thị:** khi `trigger` là `Findings` hoặc `Both`, hiện "Có code ngoài phạm vi" kèm từng file và mô tả; chỉ khi `LowConfidence` mới nhấn mạnh điểm và ngưỡng. Ngưỡng mà Manager chỉnh (0.70 đến 0.85) giờ chỉ quyết định các ca AI chấm thấp mà không nêu `findings`.

**Lưu ý với người dùng:** cổng phạm vi bằng AI mạnh với code lệch rõ nhưng có thể bỏ sót thứ trông vô hại (ví dụ đếm lượt xem trang). Không nên hứa với người dùng rằng "mọi thứ ngoài phạm vi đều bị chặn".

### 2.10. VERIFY: danh sách kiểm tra trước khi ship

Mỗi `snapshot_version` có một checklist 5 mục, tạo tự động cùng lúc snapshot ra đời (lần Lock đầu và mỗi Feature Challenge được duyệt). Checklist của version cũ giữ nguyên; version mới luôn bắt đầu lại từ đầu. Mọi route dưới `api/workspaces/{workspaceId}/verify`, cần đăng nhập và là thành viên đang hoạt động.

| Method | Route | Ai | Việc |
|---|---|---|---|
| GET | `checklists` | Thành viên | Danh sách version, mới nhất trước: `version`, `isLatest`, `allItemsChecked`, `missingCount`, `completedAt` |
| GET | `checklists/{version}` | Thành viên | Chi tiết (bên dưới) |
| PUT | `checklists/{version}/items/{itemKey}` | Thành viên | Body `{ "checked": true, "note": "…" }`. Tick hoặc bỏ tick. `note` không gửi thì giữ ghi chú cũ, gửi chuỗi trống thì xóa; tối đa 500 ký tự. Gửi `checked: true` cho mục đã tick (ví dụ để lưu ghi chú) thì `checkedByUserId` và `checkedAt` giữ nguyên |
| PUT | `checklists/{version}/items/{itemKey}/applicability` | **Manager** | Body `{ "applicable": false, "reason": "…" }`. Bỏ qua một mục không hợp sản phẩm; `reason` bắt buộc khi `applicable = false` (10 đến 500 ký tự) |

`itemKey` là một trong năm giá trị: `main_user_journey`, `authentication`, `production_config`, `basic_crud`, `error_handling`.

Phản hồi chi tiết (cũng là phản hồi của hai route PUT):

```json
{
  "version": 2,
  "allItemsChecked": false,
  "completedAt": null,
  "missingItems": ["basic_crud"],
  "items": [
    { "key": "authentication", "applicable": false, "notApplicableReason": "Ứng dụng không có tài khoản",
      "checked": false, "note": null, "checkedByUserId": null, "checkedAt": null }
  ],
  "info": { "openDriftCount": 1, "approvedFeatures": 3, "lockedFeatures": 4 }
}
```

- `allItemsChecked` là `true` khi **mọi mục đang áp dụng** đã tick. Mục "không áp dụng" không tính. `missingItems` là các mục còn thiếu, theo thứ tự cố định ở trên.
- `info` chỉ để hiển thị, **không chặn gì**: `openDriftCount` (cảnh báo drift đang mở của các feature đã khóa trong version), `approvedFeatures` và `lockedFeatures`. "Đã duyệt" nghĩa là submission mới nhất của feature đã được duyệt (bot đã đẩy nhánh feature), chưa chắc đã merge vào `main`.
- Đánh dấu "không áp dụng" hoặc bật lại một mục sẽ **bỏ tick** mục đó. Mục `main_user_journey` không bỏ qua được.
- Tick là tự khai: đây là điểm dừng nhắc đội kiểm sản phẩm thật, không phải bằng chứng sản phẩm chạy.

| Mã lỗi | HTTP | Khi nào |
|---|---|---|
| `VERIFY_ITEM_UNKNOWN` | 400 | `itemKey` không phải một trong năm mục |
| `VERIFY_ITEM_NOT_APPLICABLE` | 409 | Tick một mục đang "không áp dụng" |
| `VERIFY_MAIN_JOURNEY_REQUIRED` | 409 | Bỏ qua `main_user_journey` |
| `VERIFY_CHECKLIST_CONFLICT` | 409 | Hai người sửa cùng lúc; tải lại rồi làm lại |
| `NOT_FOUND` | 404 | Version không có checklist, hoặc không phải thành viên |
| `WORKSPACE_PERMISSION_DENIED` | 403 | Không phải Manager mà đổi "áp dụng" |
| `VALIDATION_FAILED` | 400 | Thiếu hoặc quá ngắn `reason`; `note` quá dài |

**Next Best Action** có thêm hành động `CompleteVerification` (kèm `blockedReason: "verify_checklist_incomplete"` và `snapshotVersion`) khi mọi feature đã khóa của version đã được duyệt mà checklist chưa xong. Hành động này chỉ hiện khi người gọi **không còn việc code nào**. Chú ý: `blockedReason` từ nay xuất hiện ở **hai** loại hành động: `Blocked` (kèm `blockedByFeatureId`, như cũ) và `CompleteVerification` (không có `blockedByFeatureId`).

### 2.11. Tiến độ BUILD của từng feature (thêm trường, không phá API cũ)

`GET /api/workspaces/{id}/assignments` (thành viên đang hoạt động) giữ nguyên các trường cũ và có thêm khối `build` ở **mỗi** feature. Dùng để vẽ bảng "feature → người nhận → đang ở đâu → ai duyệt".

```json
{
  "featureId": "…", "name": "Đặt lịch khám online", "status": "Locked", "complexity": 3,
  "assignee": { "userId": "…", "displayName": "Dev Test", "branchName": "feature/…", "branchCreated": true },
  "qualifiedMembers": [ … ],
  "build": {
    "state": "Analyzing",
    "latestSubmissionId": "…",
    "latestSubmittedAt": "2026-11-15T09:00:00Z",
    "failureCode": null,
    "openAlertId": null,
    "lastApproval": {
      "submissionId": "…", "approvedAt": "2026-11-15T08:05:00Z",
      "approvedByUserId": "…", "approvedByName": "Dev Test", "approvedSha": "a1b2c3…"
    }
  }
}
```

| `state` | Nghĩa | Gợi ý hiển thị |
|---|---|---|
| `NotSubmitted` | Chưa submit lần nào | "Chưa bắt đầu" |
| `Analyzing` | AI đang phân tích lần submit mới nhất | Spinner |
| `Failed` | Phân tích lỗi, xem `failureCode` (ví dụ `DIFF_TOO_LARGE`) | Báo lỗi, nhắc submit lại |
| `DriftUnresolved` | Code lệch scope, chưa ai xử lý | Đỏ; mở alert bằng `openAlertId` (có thể `null` khi alert đã xử lý mà lần submit đó vẫn cần Manager override) |
| `ReadyToApprove` | Đã qua kiểm tra, chờ Duyệt. Chỉ người vừa giữ feature vừa nộp bản đó duyệt được (mục 2.28) | Vàng |
| `Approved` | Lần submit mới nhất đã được duyệt: bot đã đẩy code sang nhánh `feature/...` | Xanh |

- **"Đã duyệt" không có nghĩa là đã vào `main`.** ShipMate không ghi lại lúc merge PR trên GitHub.
- `lastApproval` là lần duyệt **gần nhất**, có thể cũ hơn lần submit mới nhất. Ví dụ ở trên: duyệt lúc 8:05, submit thêm lúc 9:00 nên `state` là `Analyzing`, nhưng vẫn hiện được "đã duyệt lúc 8:05". `null` nếu chưa từng được duyệt. `approvedByName` có thể `null` (hiếm, khi tài khoản không còn).
- Số feature `Approved` trong danh sách này luôn bằng `info.approvedFeatures` của VERIFY (mục 2.10), vì cả hai dùng cùng định nghĩa.
- Không có `findings` hay gợi ý của AI ở đây. Xem chi tiết bằng `GET .../build/submissions/{latestSubmissionId}`.
- **Tải lại** `GET .../assignments` khi nhận các sự kiện SignalR `AnalysisCompleted`, `DriftAlertTriggered`, `ManagerOverrideExecuted`, `CodeScopeApproved`. Lúc dev vừa submit có sự kiện `SubmissionCreated` (mục 2.28).

### 2.12. SHIP: kiểm tra URL production và Ship Card

SHIP xác nhận version **mới nhất** đang chạy trên production, rồi cấp một Ship Card có Time-to-Ship và Scope Discipline Score. Route gốc `api/workspaces/{workspaceId}/ship`, cần đăng nhập và là thành viên đang hoạt động. Chi tiết nghiệp vụ ở `docs/flows/05-ship.md`.

| Method | Route | Ai | Việc |
|---|---|---|---|
| GET | `readiness` | Thành viên | Version mới nhất ship được chưa, và **mọi** thứ đang chặn (dùng để vẽ màn hình SHIP trước khi bấm) |
| GET | `ownership-token` | **Manager** | `{ "token": "shipmate-…", "path": "/.well-known/shipmate.txt" }` |
| POST | `attempts` | **Manager** | Body `{ "snapshotVersion": 2, "url": "https://…" }`. Kiểm URL; qua hết thì cấp thẻ |
| POST | `attempts/{attemptId}/recheck` | **Manager** | Kiểm lại đúng version và URL của lần trước, thành một lần thử **mới** |
| GET | `attempts` | Thành viên | 50 lần thử gần nhất, mới nhất trước |
| GET | `cards` | Thành viên | Các Ship Card, version mới nhất trước |
| GET | `cards/{cardId}` | Thành viên | Một thẻ |
| GET | `cards/{cardId}/verify` | Thành viên | Thẻ còn khớp lịch sử audit không |
| PUT | `cards/{cardId}/visibility` | **Manager** | Body `{ "isPublic": true }` |
| GET | `/api/ship-cards?page=1&pageSize=20` | **Ai cũng được** | Danh sách thẻ công khai, mới nhất trước (`items`, `totalCount`, `page`, `pageSize`; mỗi thẻ có thêm `publicSlug`). `pageSize` tối đa 50. Cùng với `.../verify` công khai, giới hạn chung 120 request/phút mỗi IP (`RateLimits:PublicRead`), vượt thì `429 RATE_LIMITED` |
| GET | `/api/ship-cards/{publicSlug}` | **Ai cũng được** (không cần đăng nhập) | Thẻ công khai |
| GET | `/api/ship-cards/{publicSlug}/verify` | **Ai cũng được** | Xác minh thẻ công khai |

**Bước chuẩn bị của đội (hiện trên màn hình SHIP).** Production phải phục vụ file văn bản `https://<đúng host đã nhập>/.well-known/shipmate.txt` chứa token lấy từ `ownership-token` (một dòng; file chứa nhiều token, mỗi dòng một cái, cũng được). Token cố định suốt đời workspace, nên chỉ cần thêm file một lần. Không có bước này thì ai cũng ship được URL của người khác.

**Readiness** (`GET readiness`):

```json
{
  "version": 2, "canShip": false,
  "blockers": ["SHIP_FEATURES_NOT_APPROVED", "SHIP_VERIFY_INCOMPLETE"],
  "lockedFeatures": 3, "approvedFeatures": 2,
  "unapprovedFeatures": [{ "featureId": "…", "name": "Hồ sơ bệnh án" }],
  "missingVerificationItems": ["basic_crud"],
  "governanceSuspended": false, "auditChainBrokenAt": null, "shipCardId": null
}
```

`blockers` là danh sách mã lỗi theo đúng thứ tự `POST attempts` kiểm; rỗng thì `canShip = true`. `version` là `null` trước lần Lock đầu. Đã ship thì có `shipCardId`.

**Kết quả một lần thử** (`POST attempts` và `recheck`, luôn `200` khi đã chạy kiểm tra, kể cả khi trượt):

```json
{
  "attempt": {
    "id": "…", "snapshotVersion": 2, "url": "https://nhakhoa.example/",
    "status": "ChecksFailed", "failureCode": "SHIP_OWNERSHIP_UNVERIFIED",
    "ping": { "passed": true, "statusCode": 200, "error": null },
    "ssl": { "valid": true, "error": null, "expiresAt": "2027-02-01T00:00:00Z" },
    "ownership": { "verified": false, "error": "FILE_NOT_FOUND" },
    "createdByUserId": "…", "checkedAt": "…"
  },
  "card": null
}
```

`status` là `ChecksFailed` hoặc `Shipped`; khi `Shipped` thì `card` là thẻ vừa cấp. `url` đã được chuẩn hóa (chữ thường, bỏ phần `#…`). Một lần kiểm mất tối đa khoảng 30 giây: hiện spinner, không gọi lại khi chưa có kết quả.

| `failureCode` (bước trượt đầu tiên) | Lỗi chi tiết có thể gặp | Gợi ý hiển thị |
|---|---|---|
| `SHIP_URL_NOT_PUBLIC` | `ping.error = HOST_NOT_PUBLIC` | "Địa chỉ trỏ vào mạng nội bộ" (localhost, IP private, chuyển hướng vào trong...) |
| `SHIP_PING_FAILED` | `ping.error`: `HOST_NOT_FOUND`, `CONNECTION_FAILED`, `TIMEOUT`, `TOO_MANY_REDIRECTS` (quá 3), `REDIRECT_NOT_ALLOWED` (chuyển sang `http`, cổng khác...), `UNEXPECTED_STATUS` (kèm `statusCode`, phải là 200) | Hiện mã HTTP nếu có |
| `SHIP_SSL_INVALID` | `ssl.error`: `CERTIFICATE_EXPIRED`, `NAME_MISMATCH`, `UNTRUSTED`, `NOT_PROVIDED`, `INVALID` | `NOT_CHECKED` nghĩa là chưa tới được bước bắt tay TLS |
| `SHIP_OWNERSHIP_UNVERIFIED` | `ownership.error`: `FILE_NOT_FOUND`, `TOKEN_MISMATCH`, `REDIRECTED_TO_OTHER_HOST`, `UNREACHABLE` | Nhắc đặt file token (mục trên) |

**Lỗi của request** (không chạy kiểm tra nào, không tính vào giới hạn):

| Mã lỗi | HTTP | Khi nào |
|---|---|---|
| `SHIP_URL_INVALID` | 400 | `details.reason`: `NOT_HTTPS`, `NOT_DEFAULT_PORT`, `HAS_CREDENTIALS`, `LOCAL_HOST`, `NOT_ABSOLUTE`, `TOO_LONG`, `EMPTY` |
| `SHIP_WORKSPACE_ARCHIVED` | 409 | Workspace đã lưu trữ |
| `SHIP_NOT_LOCKED` | 409 | Chưa Lock lần nào |
| `NOT_FOUND` | 404 | `snapshotVersion` không tồn tại, hoặc không phải thành viên |
| `SHIP_VERSION_NOT_LATEST` | 409 | Version cũ hơn version mới nhất (`details.latestVersion`). Thường do có Feature Challenge vừa được duyệt: tải lại |
| `SHIP_ALREADY_SHIPPED` | 409 | Version này đã có thẻ (kể cả khi hai người bấm cùng lúc) |
| `SHIP_GOVERNANCE_SUSPENDED` | 409 | App ShipMate bị gỡ khỏi repo: nhắc cài lại App, rồi submit code một lần |
| `SHIP_REPO_NOT_LINKED` | 409 | Đã gỡ repo: nhắc Manager gắn lại repo rồi mới SHIP |
| `SHIP_FEATURES_NOT_APPROVED` | 409 | `details.features`: feature đã khóa mà code mới nhất chưa được duyệt ở BUILD |
| `SHIP_MAIN_NOT_CHECKED` | 409 | Nhánh `main` đang được kiểm: bảo người dùng thử lại sau một phút. Có thể gặp cả khi `canShip = true` |
| `SHIP_FEATURE_NOT_MERGED` | 409 | `details.features`: code đã duyệt chưa nằm trong `main` của repo đang gắn. Nhắc merge; nếu vừa đổi repo thì dev phải sửa một chút, nộp và duyệt lại (nộp nguyên code cũ sẽ bị `NOTHING_TO_SUBMIT`). Cũng có thể gặp khi `canShip = true` |
| `SHIP_VERIFY_INCOMPLETE` | 409 | `details.missingItems`: checklist VERIFY chưa xong |
| `SHIP_AUDIT_CHAIN_BROKEN` | 409 | Lịch sử audit đã bị sửa (`details.brokenAtSequence`); không cấp thẻ được |
| `SHIP_RATE_LIMITED` | 429 | Quá 10 lần thử trong một giờ; `details.retryAfter` là lúc thử lại được |
| `WORKSPACE_PERMISSION_DENIED` | 403 | Không phải Manager |
| `VALIDATION_FAILED` | 400 | Thiếu `url`, hoặc `snapshotVersion` ≤ 0 |

**Ship Card** (`card`, `GET cards`, `GET cards/{id}`):

```json
{
  "id": "…", "productName": "Nha Khoa", "version": 2, "url": "https://nhakhoa.example/",
  "shippedAt": "…", "shippedByUserId": "…", "timeToShipSeconds": 259200,
  "score": 71, "maxScore": 100, "scoreFormulaVersion": "v0",
  "scoreBreakdown": [
    { "key": "scope_volatility", "count": 1, "deduction": 3, "cap": 15, "outOf": null },
    { "key": "remove_and_replace", "count": 1, "deduction": 10, "cap": 10, "outOf": 1 }
  ],
  "verificationChecklistId": "…", "verificationCompletedAt": "…",
  "auditAnchorSequence": 3, "auditAnchorHash": "…",
  "shipAttemptId": "…", "isPublic": false, "publicSlug": "hZ2EpGqf58_ue6jug9xA4A"
}
```

- `scoreBreakdown` luôn có đủ 7 phần theo thứ tự: `scope_volatility`, `scope_bypass`, `governance_dilution`, `open_drift`, `remove_and_replace`, `deadline_overrun`, `direct_push`. Hiện "−deduction/cap" cho từng phần. `governance_dilution` là số lần Manager **hạ ngưỡng cảnh báo lệch phạm vi**, mỗi lần trừ 10 điểm, tối đa 20, tính trên toàn bộ lịch sử workspace. `remove_and_replace` là tỉ lệ nên có `outOf` (tổng số challenge thêm hoặc thay); các phần khác `outOf = null`.
- `timeToShipSeconds` tính từ lần **Lock đầu tiên** của workspace, không phải từ lúc version này ra đời.
- Thẻ công khai (`GET /api/ship-cards/{publicSlug}`) có cùng các trường **trừ** `id`, `shippedByUserId`, `verificationChecklistId`, `shipAttemptId`, `isPublic`, `publicSlug`. Thẻ riêng tư trả 404 ở địa chỉ công khai. Đường link chia sẻ do FE tự dựng từ `publicSlug`.

**Xác minh** (`verify`): `{ "valid": true, "reason": null, "anchorSequence": 3, "anchorHash": "…", "checkedAt": "…" }`. Khi `valid = false`, `reason` là `AUDIT_CHAIN_BROKEN`, `ANCHOR_MISMATCH`, `CARD_RECORD_MISSING` hoặc `CARD_RECORD_MISMATCH` (thẻ bị sửa trong DB). Không trả nội dung audit nào. Bản ghi audit thêm **sau** khi cấp thẻ không làm thẻ mất hiệu lực.

**Next Best Action** có thêm `ShipVersion` (kèm `snapshotVersion`), **chỉ cho Manager**, khi mọi feature đã khóa đã được duyệt, checklist đã xong và version chưa có thẻ. Developer lúc đó nhận `NoAction`.

**SignalR:** sự kiện `ShipCardMinted` gửi tới mọi thành viên: `{ "cardId", "version", "score", "timeToShipSeconds" }`. Tải lại `readiness` và `cards` khi nhận.

### 2.13. Admin: tài khoản, cấu hình nền tảng, báo cáo (có thay đổi phá API cũ)

Mọi route dưới `/api/admin`, chỉ tài khoản `Administrator` gọi được (Developer nhận 403). Admin **chỉ thấy số tổng hợp**, không xem được nội dung workspace nào. Chi tiết nghiệp vụ ở `docs/flows/06-admin.md`.

**Tài khoản Admin là tài khoản riêng.** Không đăng ký hay nâng quyền được: Admin được tạo lúc khởi động backend từ cấu hình `AdminSeed` (mục 4.5). Tài khoản Admin **không có màn hình workspace**: không tạo, không được mời, không mở được workspace nào.

#### Thay đổi ảnh hưởng mọi màn hình

| Thay đổi | Frontend cần làm |
|---|---|
| **Tài khoản bị khóa giữa phiên:** mọi request với access token cũ trả **401**, kết nối SignalR bị cắt ngay | Khi gặp 401, thử refresh. Refresh bằng token của tài khoản đã bị khóa hoặc xóa trả **`403 ACCOUNT_LOCKED`**, kể cả khi token đã bị thu hồi lúc khóa hay đã hết hạn: về trang đăng nhập và báo tài khoản bị khóa. `400 INVALID_OR_EXPIRED_TOKEN` thì về trang đăng nhập và báo phiên đã hết |
| Đăng nhập sai mật khẩu luôn trả `INVALID_CREDENTIALS`, kể cả khi tài khoản bị khóa. `ACCOUNT_LOCKED` chỉ trả khi mật khẩu đúng | Không cần đổi gì nếu đã xử lý theo `errorCode` |
| Đăng nhập GitHub, xác minh email với tài khoản bị khóa trả `403 ACCOUNT_LOCKED`. Refresh cũng trả `403 ACCOUNT_LOCKED` (xem dòng "Tài khoản bị khóa giữa phiên" ở trên) | Hiện thông báo tài khoản bị khóa |
| `GET /api/workspaces/{id}/members` có thêm `accountLocked` (true khi tài khoản bị khóa hoặc đã xóa) | Hiện nhãn "đã khóa" cho Manager, gợi ý xóa thành viên đó |
| Mời một email đã bị khóa hoặc là Admin trả **404** như email không tồn tại | Không cần đổi gì |
| `POST /api/workspaces` bằng tài khoản Admin trả `403 ADMIN_CANNOT_USE_WORKSPACES` | Ẩn mọi lối vào workspace khi người dùng là Admin |

#### API

| Method | Route | Việc |
|---|---|---|
| GET | `users?page&pageSize&search&role&status` | Danh sách user. `page ≥ 1`, `pageSize` 1–100 (mặc định 20), `search` tìm theo email hoặc tên (≤ 100 ký tự), `role` = `Developer`/`Administrator`, `status` = `Active`/`Locked`/`Removed`. Mỗi dòng có thêm `gitHubUsername` |
| PATCH | `users/{id}/status` | Body `{ "status": "Locked" }`. Khóa thì thu hồi mọi phiên và gửi email cho người đó |
| ~~PATCH~~ | ~~`users/{id}/role`~~ | **Đã xóa** (trả 404). Bỏ nút đổi role |
| GET | `users/{id}/activity` | Như cũ |
| GET | `action-logs?page&pageSize&action&adminUserId` | Nhật ký thao tác của Admin, mới nhất trước. `action` = `StatusChanged`/`RoleChanged`/`SettingsChanged`. Dòng đổi cấu hình có `targetUserId = null` và `subject` là tên trường |
| GET | `settings` | Cấu hình nền tảng, kèm `revision` và `limits` (chỉ đọc) |
| PUT | `settings` | Gửi **đủ** các trường cùng `revision` vừa đọc |
| GET | `ai/usage?from&to` | Số lần gọi AI theo ngày và luồng (mặc định 30 ngày gần nhất, tối đa 365 ngày, giờ UTC) |
| GET | `monitoring/overview` | Số đếm của cả nền tảng |

**Quy tắc đổi trạng thái tài khoản:**

| Trường hợp | Kết quả |
|---|---|
| Đổi trạng thái của chính mình | `400 SELF_ACTION_NOT_ALLOWED` |
| Đổi trạng thái của một tài khoản Admin khác | `403 ADMIN_ACCOUNT_PROTECTED` (ẩn nút với dòng có `role = Administrator`) |
| Đổi sang đúng trạng thái đang có | `400 NO_CHANGE` |
| Đổi trạng thái của tài khoản `Removed` | `409 ACCOUNT_REMOVED_FINAL` (`Removed` là vĩnh viễn; `Locked` mở lại được) |

#### Cấu hình nền tảng (`settings`)

```json
{
  "complexityBudgetPerDeveloper": 10,
  "defaultDriftThreshold": 0.75,
  "maintenanceCommitPatterns": ["fix typo", "refactor", "bump version", "format code"],
  "revision": 0,
  "updatedAt": null,
  "updatedByUserId": null,
  "limits": {
    "minBudgetPerDeveloper": 5, "maxBudgetPerDeveloper": 50,
    "minPatterns": 1, "maxPatterns": 30, "minPatternLength": 3, "maxPatternLength": 50,
    "driftThresholdHardFloor": 0.65, "driftThresholdMin": 0.7, "driftThresholdMax": 0.85,
    "managerMaxThresholdChanges": 3, "managerThresholdCooldownDays": 7
  }
}
```

- **Chỉ workspace tạo sau khi lưu mới nhận giá trị mới.** Workspace có sẵn giữ nguyên ngân sách và ngưỡng của nó. Nên ghi rõ điều này cạnh nút Lưu.
- Ngân sách là số điểm cho **mỗi** dev; tổng ngân sách của workspace vẫn đọc ở `GET .../lock/check` (`budget`). **Đừng viết cứng 10** ở màn hình nào.
- `limits` dùng để giới hạn ô nhập. Sàn 0.65, khoảng 0.70–0.85 và 3 lần/7 ngày là luật của Manager: chỉ hiện, Admin không sửa được.
- Mẫu commit được lưu đã cắt khoảng trắng và đổi thành chữ thường. Một message khớp khi **chứa** mẫu (không phân biệt hoa thường), nên mẫu ngắn như `fix` khớp cả "prefix"; nên ghi chú cạnh ô nhập. BUILD chỉ bỏ qua AI khi mọi message khớp **và** mọi file là config, tài liệu hoặc chỉ đổi khoảng trắng và comment.
- **Lỗi khi lưu:** `409 SETTINGS_CHANGED_BY_OTHER` khi `revision` đã cũ (Admin khác vừa lưu): tải lại rồi cho sửa tiếp. `400 NO_CHANGE` khi không có gì khác. `400 VALIDATION_FAILED` khi ngân sách ngoài 5–50, ngưỡng ngoài 0.70–0.85 hoặc quá 2 chữ số thập phân, hoặc mẫu sai luật (1–30 mẫu, mỗi mẫu 3–50 ký tự, không trùng).

#### Báo cáo

**`ai/usage`:** mỗi dòng là một ngày (UTC) và một luồng có gọi AI.

```json
{
  "from": "2026-10-24T22:44:00Z", "to": "2026-11-23T22:44:00Z",
  "rows": [{
    "day": "2026-11-22T00:00:00Z", "purpose": "BuildAnalysis",
    "calls": 3, "succeeded": 2, "rateLimited": 1, "providerUnavailable": 0, "invalidOutput": 0, "cancelled": 0,
    "inputTokens": 150, "outputTokens": 30, "thinkingTokens": 10, "averageDurationMs": 2100
  }]
}
```

`purpose` là `DefineAnalysis`, `ComplexityScoring`, `PersonaConflict` hoặc `BuildAnalysis`. `from`/`to` nhận ngày (`2026-11-01`) hoặc thời điểm, coi là UTC; `from` phải trước `to`, khoảng tối đa 365 ngày (sai thì `400 VALIDATION_FAILED`). Không có nội dung prompt hay câu trả lời của AI.

**`monitoring/overview`:**

```json
{
  "generatedAt": "…",
  "usersByRole": { "Developer": 4, "Administrator": 1 },
  "usersByStatus": { "Active": 5, "Locked": 0, "Removed": 0 },
  "newUsersLast30Days": 2,
  "workspacesByStatus": { "Active": 4, "Archived": 17 },
  "submissionsByStatus": { "Analyzing": 0, "Superseded": 0, "InScope": 0, "Drift": 0, "SkippedMaintenance": 0, "Approved": 0, "Failed": 0 },
  "submissionsStuckAnalyzing": 0,
  "driftAlertsByStatus": { "Unresolved": 0, "Acknowledged": 0, "Overridden": 0, "Resolved": 0 },
  "auditRecordsByType": { "GOVERNANCE_DILUTION": 6, "SCOPE_BYPASS": 5, "SOLO_OVERRIDE_LOGGED": 2, "DIRECT_PUSH_DETECTED": 4, "SYSTEM_ALERT": 2 }
}
```

Mọi trạng thái luôn có mặt (giá trị 0 nếu không có), nên bảng hiển thị có số dòng cố định. `submissionsStuckAnalyzing` là số lần submit vẫn đang phân tích sau hơn 10 phút: nên tô đỏ khi khác 0.

### 2.14. Refresh và đăng xuất: mỗi refresh token chỉ đổi được một lần (có thay đổi hành vi)

Đường dẫn và dữ liệu của `POST /api/auth/refresh` và `POST /api/auth/logout` **không đổi**. Mỗi lần đăng nhập tạo một **phiên** riêng. Mỗi lần refresh thành công, phiên đó nhận refresh token mới (qua cookie) và token cũ hết hiệu lực ngay.

| Tình huống | Backend trả về | Điều Frontend cần biết |
|---|---|---|
| Refresh thành công | `200`, kèm access token và cookie mới | Lần refresh sau phải dùng cookie mới |
| Nhiều request dùng **cùng một refresh token** (ví dụ nhiều tab refresh cùng lúc) | Nhiều nhất một request nhận `200`; các request còn lại nhận `400 INVALID_OR_EXPIRED_TOKEN` | **Phiên đó kết thúc, kể cả khi một request đã nhận `200`.** Cần tránh để các tab gửi cùng một token. Gửi lại request bị `400` không khôi phục được phiên |
| Dùng lại refresh token đã được đổi | `400 INVALID_OR_EXPIRED_TOKEN` | Chỉ phiên của token đó kết thúc. Các lần đăng nhập và thiết bị khác vẫn hoạt động (trước đây mất mọi phiên) |
| Gửi lại refresh token đã bị thu hồi vì đăng xuất, đổi hoặc đặt lại mật khẩu | `400 INVALID_OR_EXPIRED_TOKEN` | Không ảnh hưởng phiên nào khác (trước đây mất mọi phiên) |
| Gửi lại refresh token của tài khoản đã bị khóa hoặc xóa | `403 ACCOUNT_LOCKED` | Báo tài khoản bị khóa. Mọi phiên của tài khoản đã bị thu hồi lúc khóa |
| Đăng xuất | `200` | Cả phiên đó kết thúc, kể cả khi đang có request refresh chạy cùng lúc. Access token đã cấp **vẫn dùng được tới khi hết hạn**, nên Frontend vẫn phải xóa |

- Cookie là `httpOnly`: Frontend không đọc được refresh token, trình duyệt tự lưu cookie mới. Refresh bị từ chối không gửi cookie mới.
- Backend **không cho dùng lại token cũ trong vài giây**. Nếu mất phản hồi sau khi backend đã đổi token (ví dụ đóng tab hoặc mất mạng), phiên có thể kết thúc ở lần refresh sau.
- Đổi mật khẩu, đặt lại mật khẩu và Admin khóa hoặc xóa tài khoản thu hồi mọi phiên, **kể cả phiên được tạo bởi request đăng nhập hoặc refresh chạy cùng lúc**.
- Đổi hoặc đặt lại mật khẩu thành công cũng **hủy mọi mã và ticket đặt lại chưa dùng**. Ticket cũ trả `400 INVALID_OR_EXPIRED_TOKEN`.
- Nếu mật khẩu vừa thay đổi trong lúc request đang chạy, đăng nhập trả `401 INVALID_CREDENTIALS`, còn đổi mật khẩu trả `401 INCORRECT_PASSWORD`. Nếu hai request dùng cùng một ticket đặt lại, chỉ một request thành công; request còn lại trả `400`.

### 2.15. Mã OTP: giới hạn nhập sai, chỉ mã mới nhất dùng được (có thay đổi hành vi)

Áp dụng cho `POST /api/auth/verify-email` và `POST /api/auth/verify-reset-code`. Đường dẫn, dữ liệu gửi lên và phản hồi thành công **không đổi**.

| Tình huống | Backend trả về | Điều Frontend cần biết |
|---|---|---|
| Nhập sai mã, trước khi bị chặn | `400 INVALID_OR_EXPIRED_TOKEN` | Như cũ. Hai API **dùng chung một bộ đếm** cho mỗi tài khoản. Nhập đúng sẽ đặt bộ đếm về 0 |
| Đã sai 5 lần trong 1 giờ (tính từ lần sai đầu tiên) | `400 INVALID_OR_EXPIRED_TOKEN`, **giống hệt nhập sai** | **Nhập đúng cũng bị từ chối** cho tới khi hết 1 giờ. Nhập thêm không kéo dài thời gian chặn. Frontend không biết chắc tài khoản có đang bị chặn không: nếu trả lỗi riêng, người ngoài sẽ biết email nào có tài khoản |
| Xin mã mới khi đang bị chặn | Như cũ | Có thể vẫn nhận được mail, nhưng **mã mới không mở chặn** |
| Có nhiều mã còn hạn | Chỉ **mã mới nhất** được chấp nhận | Nhập mã cũ bị tính là một lần sai |
| Không có mã, hoặc mã mới nhất đã hết hạn hay đã dùng | `400 INVALID_OR_EXPIRED_TOKEN` | Không tính là lần sai |
| Đã có `resetTicket`, sau đó có người xin mã mới | – | Ticket **vẫn dùng được** tới khi hết hạn hoặc mật khẩu thay đổi. Nếu dùng **cùng mã đó** để lấy ticket mới, ticket cũ hết hiệu lực (như cũ) |

### 2.16. Giới hạn số request theo địa chỉ IP: lỗi mới `429 RATE_LIMITED`

Mỗi địa chỉ IP có hạn mức riêng cho từng nhóm. Các API trong cùng nhóm **dùng chung hạn mức**:

| Nhóm | API | Hạn mức mặc định |
|---|---|---|
| Đoán mật khẩu hoặc mã | `POST /api/auth/login`, `verify-email`, `verify-reset-code`, `POST /api/users/me/change-password` | 30 request mỗi 5 phút |
| Gửi mail | `POST /api/auth/register`, `resend-verification`, `forgot-password` | 10 request mỗi 10 phút |

Vượt hạn mức, backend trả `429` (`application/problem+json`) và **không xử lý request đó**:

```json
{
  "title": "Too Many Requests",
  "status": 429,
  "detail": "Too many requests. Please try again later.",
  "instance": "/api/auth/login",
  "errorCode": "RATE_LIMITED",
  "details": { "retryAfter": "2026-12-01T08:05:00.0000000Z" }
}
```

- `details.retryAfter` (giờ UTC) là thời điểm **muộn nhất** hạn mức mở lại, nên có thể thử lại thành công **sớm hơn**. Mỗi lần bị từ chối, giá trị này được tính lại từ lúc đó, nên có thể **lùi về sau**. Có thêm header `Retry-After` (giây), nhưng trang gọi từ origin khác không đọc được header này; hãy dùng `details.retryAfter`.
- **Không tự gửi lại liên tục khi gặp 429.** Mọi request trong hạn mức đều được tính, **kể cả khi thành công hoặc có dữ liệu sai**. Request `OPTIONS` của CORS không được tính.
- Các API khác, gồm `refresh`, `logout`, `reset-password` và GitHub, không thuộc hai nhóm này. Giới hạn của SHIP (`SHIP_RATE_LIMITED`) không đổi.
- Giới hạn này tách biệt với giới hạn nhập sai mã ở mục 2.15. Nếu bị chặn nhập mã nhưng chưa vượt hạn mức IP, API vẫn trả `400`.
- **Nhiều người dùng chung một IP thì dùng chung hạn mức**, ví dụ cùng mạng trường hoặc cùng truy cập qua một máy chạy Vite. Cách tăng hạn mức khi test hoặc demo nằm ở mục 4.3. Khởi động lại backend sẽ xóa bộ đếm.

### 2.17. Giới hạn số lần gọi AI theo người dùng: `429 RATE_LIMITED` (BE-1)

Các API làm AI chạy dùng **chung một hạn mức cho mỗi người dùng đã đăng nhập** (không theo IP, nên người khác cùng mạng không bị ảnh hưởng):

| API | Luồng |
|---|---|
| `POST /api/workspaces/{id}/product-definition/analyze` | DEFINE |
| `POST /api/workspaces/{id}/product-definition/questions` | DEFINE |
| `POST /api/workspaces/{id}/product-definition/complexity/propose` | LOCK |
| `POST /api/workspaces/{id}/challenges` (AI chấm độ phức tạp khi nộp) | Feature Challenge |
| `POST /api/workspaces/{id}/challenges/draft` (mục 2.30) | Feature Challenge |
| `POST /api/workspaces/{id}/challenges/{challengeId}/replacement-check` | Feature Challenge |

- Mặc định **10 request mỗi 10 phút mỗi người**, cửa sổ cố định (quanh ranh giới hai cửa sổ có thể gọi liền khoảng 20 lần). Đổi bằng `RateLimits:Ai` (mục 4.3). `PUT .../challenges/{challengeId}/complexity` (xác nhận điểm bằng tay) không gọi AI nên không bị tính.
- Vượt hạn mức: `429` với `errorCode: "RATE_LIMITED"` và `details.retryAfter`, **cùng khuôn với mục 2.16**. Mọi request đều được tính, kể cả khi lỗi.
- Khác với `429 AI_RATE_LIMITED`: mã đó là **Gemini** từ chối (hết hạn mức của khóa AI), không phải giới hạn của ShipMate.
- **DEFINE tự thử lại khi Gemini quá tải.** Gemini trả lỗi máy chủ (500, 502, 503, 504) thì backend tự chờ 10 giây rồi thử lại, nếu vẫn lỗi thì chờ thêm 30 giây và thử lần cuối. Hết lượt mới trả `503 AI_UNAVAILABLE` như trước. Các lần tự thử lại **không tính vào hạn mức**. Hết thời gian chờ (timeout), `AI_RATE_LIMITED` và lỗi kết quả không đọc được thì **không** thử lại. LOCK, Challenge, BUILD và VERIFY không thử lại.

### 2.18. Tiêu chí chấp nhận (AC) của tính năng (BE-2a, có migration `AddAcceptanceCriteria`)

Mỗi tính năng có thêm `acceptanceCriteria` (chuỗi, tối đa 1000 ký tự, `null` khi chưa có). Trường này **luôn có trong JSON**, giá trị `null` khi chưa có.

| Chỗ | Trường |
|---|---|
| `FeatureDto` (DEFINE) | `acceptanceCriteria` |
| `SnapshotFeatureDto` (LOCK, `GET .../snapshot`) | `acceptanceCriteria`, chép từ tính năng lúc khoá và chép sang mỗi phiên bản mới của Feature Challenge |
| `VerificationFeatureDto` (VERIFY) | `acceptanceCriteria`, để người xác nhận đối chiếu |
| `FeatureContentSnapshot` (lịch sử thay đổi) | `acceptanceCriteria` |
| `ProductDefinitionReadinessDto` (Report, lỗi `PRODUCT_DEFINITION_NOT_READY`) | `featuresWithoutAcceptanceCriteria`: tính năng chưa bị loại mà chưa có AC. **Chỉ là cảnh báo**, không đổi `isReady` |

Sửa AC:
- Tính năng AI: `PATCH .../product-definition/features/{featureId}` với `acceptanceCriteria`. Tính năng đã chốt với khách: `POST .../features/{featureId}/change-requests` (`action: "Edit"`), gửi **chỉ** `acceptanceCriteria` cũng hợp lệ.
- Không gửi (hoặc `null`) thì giữ nguyên; gửi chuỗi rỗng hoặc toàn khoảng trắng thì **xoá** AC. Backend cắt khoảng trắng hai đầu.
- Đổi AC **không** xoá điểm độ phức tạp (khác với đổi mô tả hay phạm vi).
- Quá 1000 ký tự: `400 VALIDATION_FAILED`, lỗi ở trường `AcceptanceCriteria`.
- Gộp hai tính năng trùng: tính năng giữ lại chưa có AC thì nhận AC của tính năng bị gộp.
- Hash của snapshot cũ (chưa có AC) không đổi.

### 2.19. Phân tích DEFINE: AC do AI viết và câu hỏi làm rõ (BE-2b)

**Kết quả phân tích có AC.** Mỗi tính năng AI đề xuất có `acceptanceCriteria`, mỗi ý một dòng bắt đầu bằng `- `, dòng tiếng Việt mở đầu bằng `Khi`, dòng tiếng Anh bằng `When` (ví dụ `- Khi tôi chọn giờ trống và bấm đặt, tôi thấy mã lịch hẹn.`). Dữ liệu lưu trước đây còn `When` ở câu tiếng Việt, frontend đổi thành `Khi` lúc hiển thị. Thường là một dòng, có thể thêm một dòng tình huống biên (không có gì để hiện, hoặc thứ đó đã bị người khác lấy). Hiển thị bằng `white-space: pre-line`.
- Tính năng người dùng đã quyết định: AI **chỉ điền AC khi đang trống**, không bao giờ ghi đè AC đã có (kể cả AC người dùng tự sửa). Tính năng đã chốt với khách mà người dùng chưa quyết định: AC đã có chỉ được viết lại khi có câu trả lời liên quan tới nó.
- Tính năng AI đề xuất mà người dùng chưa đụng tới: phân tích lại thì AC được viết lại như mọi nội dung khác.
- Có thể có tính năng không có AC (`null`), ví dụ AI viết quá dài. Report liệt kê ở `featuresWithoutAcceptanceCriteria` (mục 2.18).

**Hỏi trước lần phân tích đầu.** Khi sản phẩm chưa phân tích lần nào, gọi `POST .../product-definition/questions` (chỉ Manager, cùng giới hạn AI, body như `analyze`, chỉ dùng `instruction`). Response `{ "clarifyingQuestions": [...] }`, tối đa 5 câu, **không lưu gì** (câu trả lời chỉ được lưu khi `analyze` thành công). Sau đó gọi `analyze` với `answeredQuestions` (câu đã trả lời) và `skippedQuestions` (nội dung các câu bỏ qua, tối đa 5, mỗi câu 300 ký tự). Câu trả lời có thể sinh thêm tính năng. Phân tích lại thì không gọi `/questions`.

**Điểm chưa rõ sau khi phân tích.** `clarifyingQuestions` của `analyze` và `GET` giờ là danh sách **chỉ để đọc**: mỗi mục có thêm `assumption` (AI tạm chọn gì, có thể `null`). Không hiện ô trả lời; người dùng tự sửa tiêu chí nếu cần.

**Định dạng.** `GET .../product-definition` cũng trả `clarifyingQuestions` của lần phân tích thành công gần nhất (các endpoint khác trả `null`). `POST .../product-definition/analyze` trả thêm `clarifyingQuestions` (luôn có, có thể rỗng):

```json
"clarifyingQuestions": [
  { "id": "q1", "question": "Bệnh nhân được đặt trước tối đa bao lâu?", "featureName": "Đặt lịch khám online", "suggestedAnswers": ["7 ngày", "14 ngày", "30 ngày"], "assumption": "Tối đa 14 ngày." },
  { "id": "q2", "question": "Có cần tài khoản để đặt lịch không?", "featureName": null, "suggestedAnswers": ["Có", "Không, chỉ cần số điện thoại"] }
]
```

- Tối đa 5 câu. `featureName` là `null` khi hỏi về cả sản phẩm. `suggestedAnswers` có từ 0 tới 4 gợi ý, mỗi gợi ý dưới 60 ký tự; khi không có gợi ý, người dùng vẫn tự gõ câu trả lời được. `question` không quá 300 ký tự nên gửi lại nguyên văn được.
- Câu hỏi đọc lại được bằng `GET` (lần phân tích thành công gần nhất). Câu đã trả lời và câu bỏ qua được backend lưu khi `analyze` thành công (tối đa 20 câu mới nhất) và tự gửi lại cho AI ở lần phân tích sau, frontend không phải gửi lại. Câu trả lời cũ chỉ để AI tham khảo: không viết lại tiêu chí đã có của tính năng được giữ và không xuất hiện trong `unappliedAnswers`. API không trả ra danh sách này. Người dùng đổi ý và muốn **bỏ một tính năng** thì loại nó (`PATCH .../product-definition/features/{featureId}/status`, `status` = `Excluded`): lần phân tích lại không đổi trạng thái của tính năng người dùng đã quyết định. Đừng chỉ ghi vào ô yêu cầu (`instruction`): yêu cầu không được lưu trong khi câu trả lời cũ vẫn được gửi cho AI, nên lần sau tính năng có thể quay lại.

**Gửi câu trả lời.** Gọi `analyze` với `answeredQuestions` (dùng cùng lúc với `instruction` được):

```json
{
  "instruction": "Ưu tiên dùng trên điện thoại",
  "answeredQuestions": [
    { "question": "Bệnh nhân được đặt trước tối đa bao lâu?", "answer": "14 ngày", "featureName": "Đặt lịch khám online" }
  ]
}
```

- Tối đa 5 câu; `question` và `answer` bắt buộc, mỗi trường tối đa 300 ký tự; `featureName` tuỳ chọn (tối đa 200). Sai thì `400 VALIDATION_FAILED` với lỗi ở `AnsweredQuestions`, `AnsweredQuestions[0].Answer`…
- AI coi mỗi câu trả lời là **đã quyết**: không hỏi lại chủ đề đó, viết AC của tính năng liên quan theo câu trả lời. Backend cũng bỏ câu hỏi mới nào trùng nguyên văn câu vừa trả lời. Lưu ý: tính năng người dùng đã quyết định và đã có AC **giữ nguyên AC**.

**Câu trả lời không được áp dụng.** Response phân tích có `unappliedAnswers` (luôn có, có thể rỗng, `GET` không trả):

```json
"unappliedAnswers": [
  { "question": "Cần tài khoản không?", "answer": "Có", "featureName": null,
    "keptFeatures": [{ "id": "…", "name": "Đặt lịch" }] }
]
```

- `keptFeatures` có phần tử: các tính năng đó đã được quyết định nên AC giữ nguyên, người dùng tự sửa nếu cần.
- `keptFeatures` rỗng: chưa thấy AC nào thể hiện câu trả lời. Đây không phải lỗi.
- Câu trả lời làm AI bỏ một đề xuất của chính nó (người dùng chưa đụng tới) cũng tính là đã áp dụng.
- Việc câu trả lời nằm ở AC nào là do AI khai, backend không kiểm được về nghĩa.

### 2.20. DEFINE không còn chia Frontend/Backend (BE-2c, có thay đổi hành vi)

Một tính năng giờ là **một việc người dùng làm**, viết bằng lời người dùng, không tách thành cặp "màn hình" và "API".
- AI không trả `layer` nữa: tính năng mới có `layer: null`. Trường `layer` **vẫn có** trong mọi DTO (dữ liệu cũ vẫn có giá trị); FE hiển thị khi có, không bắt buộc chọn.
- `ProductDefinitionReadinessDto` **bỏ** `featuresWithoutLayer`; "Sẵn sàng niêm phong" không còn đòi chọn Frontend/Backend.
- LOCK: chấm độ phức tạp (`complexity/propose` và `PUT .../complexity`) chạy được với tính năng không có `layer`; **mã lỗi `FEATURE_LAYER_MISSING` không còn**. Tính năng không có `layer` được chấm cho cả phần giao diện lẫn phần máy chủ.
- Feature Challenge: `layer` trong `POST .../challenges` giờ **tuỳ chọn** (gửi thì phải là `Frontend` hoặc `Backend`).
- Đếm "việc cốt lõi" (Report): mỗi tính năng không có `layer` tính là một việc; cặp Frontend/Backend của dữ liệu cũ vẫn tính là một.
- Tên nhánh Git của tính năng không có `layer` không có tiền tố `fe-`/`be-`.

### 2.21. Deadline lúc khoá và tóm tắt trên Ship Card (BE-3, BE-4, có migration `AddDeadlineAndDeliverySummary`)

**Deadline.** `WorkspaceDto.lockedDeadline` là deadline tại lần LOCK đầu tiên (`null` khi chưa khoá, hoặc lúc khoá chưa đặt deadline). Sau lần khoá đầu, mỗi lần `PATCH /api/workspaces/{id}` đổi `launchDeadline` sang **giá trị khác** thì backend đếm thêm 1 và ghi audit `DEADLINE_CHANGED`. Gửi lại đúng deadline cũ không tính. Đổi trước lần khoá đầu thì không tính.

**Tự bỏ qua cảnh báo (Self-Override).** Manager bỏ qua (override) cảnh báo drift của **chính lần nộp do mình làm** thì backend ghi audit `SELF_OVERRIDE_LOGGED`, ở mọi cỡ nhóm (nhóm một người vẫn ghi thêm `SOLO_OVERRIDE_LOGGED` như cũ). Điểm Scope Discipline **không đổi**.
- `BuildSubmissionDto.selfOverride` (`GET .../build/submissions/{id}`, `POST .../approve`): `true` khi cảnh báo của lần nộp đó bị chính người nộp bỏ qua.
- `DriftAlertDto.submittedByUserId`: người nộp code gây ra cảnh báo.

**Ship Card** (`ShipCardDto`, `PublicShipCardDto`) có thêm các trường, chép lúc phát hành và không đổi sau đó:

| Trường | Ý nghĩa |
|---|---|
| `lockedDeadline` | Deadline lúc LOCK lần đầu |
| `launchDeadlineAtShip` | Deadline lúc phát hành |
| `deadlineChangeCount` | Số lần đổi deadline sau khi khoá |
| `noDeadlineAtLock` | `true` khi lúc khoá chưa đặt deadline |
| `approvedFeatureCount` | Số tính năng đã duyệt BUILD của phiên bản (là mọi tính năng khoá, vì thiếu thì không phát hành được) |
| `confirmationCount` | Số lượt xác nhận **được tính** trên checklist VERIFY lúc phát hành |
| `selfOverrideCount` | Số lần `SELF_OVERRIDE_LOGGED` trong lịch sử tới điểm neo của thẻ |

- Thẻ cấp **trước** bản này: cả bảy trường là `null`. FE ẩn phần tương ứng.
- Các trường này nằm trong bản ghi audit `SHIP_CARD_MINTED`, nên sửa trong DB thì `verify` báo `CARD_RECORD_MISMATCH` như các trường khác.
- Workspace đã khoá trước bản này: migration lấy deadline hiện tại làm `lockedDeadline` (không còn cách biết giá trị lúc khoá), và các lần đổi trước đó không được đếm.

### 2.22. VERIFY: báo tính năng "Không đạt" (BE-5, có migration `AddVerificationNeedsFix`)

Thành viên báo một tính năng **không chạy như đã duyệt**. Cờ gắn với **tính năng và commit đã duyệt hiện tại**, không theo phiên bản checklist (đường dẫn **không có** `checklists/{version}`).

| API | Ai | Body | Kết quả |
|---|---|---|---|
| `POST /api/workspaces/{id}/verify/features/{featureId}/needs-fix` | Thành viên | `{ "note": "10–500 ký tự" }` | `201`, `NeedsFixDto` |
| `DELETE .../needs-fix` | Chỉ người đã báo | – | `204` |
| `POST .../needs-fix/dismiss` | Manager | `{ "reason": "10–500 ký tự" }` | `200`, `NeedsFixDto` (đã gỡ) |

`NeedsFixDto = { reportedByUserId, note, reportedAt, approvedSha, dismissedByUserId, dismissedReason, dismissedBySelf }`. `VerificationFeatureDto.needsFix` **luôn có khoá**, giá trị `null` khi không có báo cáo nào về commit đang được duyệt.

Luật:
- Chỉ báo được trên tính năng có trong checklist **phiên bản mới nhất, chưa ship**, và đang có commit được duyệt. Sai thì: `VERIFY_FEATURE_UNKNOWN`, `VERIFY_FEATURE_NOT_APPROVED`, `VERIFY_VERSION_SHIPPED`; chưa LOCK thì `404`.
- Cờ **đang hiệu lực** (chưa gỡ, cùng commit) thì: báo thêm lần nữa bị `409 VERIFY_NEEDS_FIX_ACTIVE`; xác nhận tính năng (`PUT .../confirmation`) bị `409 VERIFY_NEEDS_FIX_ACTIVE`; tính năng **không tính là xong** (`done: false`) dù đủ xác nhận, nên checklist chưa hoàn tất và SHIP bị chặn (`SHIP_VERIFY_INCOMPLETE`).
- Rút: chỉ người báo, người khác bị `403 VERIFY_NEEDS_FIX_NOT_REPORTER`. Sau khi rút, `needsFix` là `null`. Không có cờ đang hiệu lực thì `404`.
- Gỡ: chỉ Manager (`403 WORKSPACE_PERMISSION_DENIED`). `dismissedBySelf: true` khi Manager gỡ là tác giả của code đã duyệt. Cờ đã gỡ **vẫn được trả** (có `dismissedByUserId`), không chặn gì nữa.
- Có **commit mới được duyệt** cho tính năng thì cờ cũ hết ý nghĩa: `needsFix` thành `null`, và báo cáo mới được phép. Báo mới cũng thay cho cờ đã gỡ.
- Checklist đã ship: `needsFix` luôn `null`.
- Hai người báo cùng lúc: một người được, người kia `409 VERIFY_NEEDS_FIX_ACTIVE` (hoặc `409 VERIFY_CHECKLIST_CONFLICT`); tải lại rồi xem.
- Rút hoặc gỡ cờ cuối cùng làm checklist hoàn tất thì backend ghi `VERIFY_COMPLETED` như khi tick.
- Realtime: sự kiện `VerificationNeedsFixUpdated` với `{ featureId }` sau mỗi lần báo, rút, gỡ. Audit: `NEEDS_FIX_REPORTED`, `NEEDS_FIX_WITHDRAWN`, `NEEDS_FIX_DISMISSED`.

### 2.23. Workspace đã lưu trữ chỉ được đọc (BE-6, có thay đổi hành vi)

Sau `DELETE /api/workspaces/{id}` (lưu trữ), mọi API **thay đổi** dữ liệu của workspace trả `409 WORKSPACE_ARCHIVED`: DEFINE (sửa, phân tích, chốt), LOCK, nhận việc, Feature Challenge, BUILD (nộp, duyệt, xử lý cảnh báo, đổi ngưỡng), VERIFY (tick, xác nhận, "Không đạt"), đổi thông tin workspace, mời và đổi vai trò thành viên, khai báo kỹ năng, liên kết repo, và **nhận lời mời** vào workspace đó.

Vẫn dùng được:
- Mọi API **đọc**.
- Gọi lại `DELETE /api/workspaces/{id}`.
- Thu hẹp quyền truy cập: **xoá thành viên**, **bỏ liên kết repo**, **từ chối lời mời**, **huỷ lời mời** (mục 2.24). Lý do: ai còn ở trong workspace lưu trữ có repo thì không đổi được tài khoản GitHub, nên Manager phải còn cách gỡ họ ra.
- Đổi chế độ công khai của Ship Card (thẻ đã cấp vẫn dùng để chia sẻ). Phát hành mới vẫn bị chặn bằng `SHIP_WORKSPACE_ARCHIVED` như trước.

Người ngoài workspace vẫn nhận `404` như cũ; Developer gọi API của Manager vẫn nhận `403` trước, `409 WORKSPACE_ARCHIVED` chỉ đến sau hai kiểm tra đó.

### 2.24. Huỷ lời mời (BE-7)

`DELETE /api/workspaces/{id}/invitations/{memberId}` (Manager), trong đó `memberId` là `WorkspaceMemberDto.id` của dòng đang `Invited` (không phải `userId`). Trả `204`.
- Lời mời đã được chấp nhận, từ chối hoặc huỷ: `409 INVITATION_NOT_PENDING`. Không có dòng đó trong workspace: `404`.
- Sau khi huỷ, người đó không còn trong danh sách thành viên và lời mời biến khỏi `GET /api/workspaces/invitations` của họ; Manager mời lại được như sau khi từ chối.
- Dùng được cả trên workspace đã lưu trữ (mục 2.23).
- Xoá thành viên (`DELETE .../members/{userId}`) nhả các tính năng họ nhận. Từ mục 2.27, tính năng đã duyệt cũng được nhả.

### 2.25. Push lên nhánh staging là tự nộp (không đổi API)

Developer `git push` lên `staging/...` của tính năng mình đang giữ thì backend **tự nộp** commit đó, giống hệt bấm Nộp (`POST .../build/submissions`): cùng mọi kiểm tra, cùng phân tích AI. Nút Nộp vẫn giữ nguyên và vẫn nên có.

Frontend **không phải đổi gì** để tính năng này chạy. Cần biết:
- Bài tự nộp hiện trong các API đọc giống hệt bài nộp tay (tiến độ BUILD, xem bài nộp), không có trường nào phân biệt hai loại.
- Lúc tự nộp cũng phát `SubmissionCreated`, rồi `AnalysisCompleted` khi phân tích xong (như bài nộp tay). Vẫn nên tải lại khi người dùng quay lại tab, phòng lúc mất kết nối.
- Backend **không** tự nộp khi: người push không phải người đang giữ tính năng (so theo tài khoản GitHub đã kết nối), tài khoản bị khoá, commit đó đã nộp rồi (trừ khi lần trước phân tích lỗi), hoặc nhánh không có gì mới so với nhánh chính. Những lỗi mà nút Nộp trả về (ví dụ `WORKSPACE_ARCHIVED`) thì tự nộp cũng bị từ chối; lý do lần gần nhất nằm ở `build.autoSubmitIssue` (mục 2.28).
- `POST /api/webhooks/github` chỉ dành cho GitHub (xác thực bằng chữ ký, không dùng token ShipMate). **FE không gọi endpoint này.**

### 2.26. Kiểm nhánh `main` khi có push hoặc pull request được merge (không đổi API, có thay đổi hành vi)

Code vào nhánh mặc định của repo mà không qua ShipMate (push thẳng, hoặc merge PR không có check "Scope check passed") được ghi audit `DIRECT_PUSH_DETECTED` ngay khi GitHub báo, không còn phải đợi tới lần ai đó bấm Nộp.

Frontend **không phải đổi gì**. Cần biết:
- Bản ghi xuất hiện **sau vài giây**, kể cả khi do nộp bài: lúc nộp, backend chỉ xếp việc kiểm `main` vào hàng đợi chứ không kiểm ngay như trước. Commit trên `main` chưa có PR (`reason: "NO_PULL_REQUEST"`) chỉ được ghi sau khoảng **30 giây**, để GitHub kịp gắn commit với PR vừa merge. Màn hình đang hiện audit hoặc điểm Ship Card thì tải lại để thấy, chưa có sự kiện realtime.
- Chỉ kiểm workspace **đã Lock**, chưa lưu trữ, chưa bị đình chỉ. Trước lần Lock đầu, push thẳng vào `main` là bình thường, không bị ghi.
- Lần kiểm đầu tiên của một workspace chỉ đánh dấu điểm bắt đầu. Nếu lần đó do push vào `main` thì chính push đó cũng được kiểm.
- Cần bật thêm sự kiện `pull_request` cho App (mục 4.11). Không bật thì vẫn chạy, vì merge PR nào cũng kèm một sự kiện `push` vào `main`.

---

### 2.27. Vá các chỗ hở của luồng (có migration `ProductDefinitionStatusConcurrencyToken`, có thay đổi hành vi)

- Lỗi mới `PRODUCT_DEFINITION_CHANGED` (409) ở các thao tác ghi của DEFINE: hiện "Dữ liệu vừa được thay đổi, tải lại rồi thử lại". Phân tích AI chạy xong sau khi đã Lock thì nhận `PRODUCT_DEFINITION_LOCKED`.
- Lỗi mới `SHIP_REPO_NOT_LINKED` (409, cũng nằm trong `blockers` của `ship/readiness`): nhắc Manager gắn repo.
- Loại audit mới `REPO_UNLINKED`.
- Bấm SHIP có thể trả thêm `SHIP_MAIN_NOT_CHECKED`, `SHIP_FEATURE_NOT_MERGED` hoặc `GITHUB_REQUEST_FAILED`, kể cả khi `ship/readiness` báo `canShip`.
- Tính năng đã duyệt của người bị xóa có `assignee: null`: vẫn hiện nút "Nhận" (cần khi VERIFY báo "Không đạt"). Trang chủ không gợi ý tính năng đã duyệt, trừ khi VERIFY đang báo "Không đạt".
- Người nhận lại tính năng mà bản đã duyệt nằm sẵn trong `main`, còn lần nộp mới nhất chưa được duyệt: đẩy commit đầu của `main` lên nhánh tạm rồi bấm Nộp vẫn được, không bị `NOTHING_TO_SUBMIT` (trừ khi VERIFY đang báo "Không đạt": khi đó phải sửa code).

### 2.28. Lịch sử bản nộp, realtime, chặng hiện tại, lý do không tự nộp (có migration `AddAutoSubmitIssue`)

**Danh sách workspace (`GET /api/workspaces`)** có thêm:
- `myRole`: `Manager` hoặc `Developer`, vai của chính người gọi trong workspace đó.
- `currentStage`: `Define`, `Lock`, `Build`, `Verify` hoặc `Ship`. Xét theo thứ tự: chưa niêm phong thì `Lock` nếu định nghĩa đã sẵn sàng để niêm phong, còn lại `Define`; phiên bản mới nhất đã có Ship Card, hoặc mọi tính năng đang khoá đã duyệt và checklist đã xong thì `Ship`; mọi tính năng đang khoá có bản nộp **mới nhất** đã duyệt thì `Verify`; còn lại `Build`. `Ship` không có nghĩa là bấm SHIP sẽ qua ngay: xem `ship/readiness`.
- `lockedFeatures`, `approvedFeatures`: cả hai là `null` trước khi niêm phong.

Các API khác trả `WorkspaceDto` như cũ (không có bốn trường này).

**Lời mời:** `invitedAt` là lần mời gần nhất (trước đây là lần mời đầu tiên).

**Lịch sử bản nộp:** `GET /api/workspaces/{workspaceId}/build/submissions?featureId=&page=1&pageSize=20`
- Mọi thành viên gọi được, kể cả workspace đã lưu trữ. Mới nhất trước. `page` từ 1, `pageSize` từ 1 đến 50; ngoài khoảng trả `400`.
- Trả `{ items, totalCount, page, pageSize }`. Mỗi dòng: `id, featureId, submittedByUserId, submittedByName, stagingBranch, headSha, snapshotVersion, status, failureCode, createdAt, analyzedAt, approvedSha, approvedAt`. Kết quả phân tích xem ở `GET .../submissions/{id}`.

**`GET .../assignments`, trong `build` có thêm:**
- `latestSubmittedByUserId`: người nộp bản mới nhất. Nút duyệt chỉ hiện khi `state = ReadyToApprove`, **và** `assignee.userId` là người đang đăng nhập, **và** `latestSubmittedByUserId` cũng là người đó.
- `autoSubmitIssue`: `{ code, commitSha, at }` hoặc `null`, chỉ của lần push gần nhất bị từ chối; lần nộp thành công kế tiếp xoá nó. `code` là `PUSHED_BY_OTHER` (người push không khớp tài khoản GitHub của người giữ, **kể cả khi người giữ chưa kết nối GitHub**), `NOTHING_TO_SUBMIT`, `NOT_FOUND`, hoặc `errorCode` của nút Nộp (trừ `COMMIT_NOT_IN_STAGING`, không được ghi). `NOTHING_TO_SUBMIT` ở đây nghĩa là push không có gì mới so với `main` nên không **tự** nộp; nút Nộp vẫn có thể được nhận (ví dụ tính năng đã từng được duyệt), nên đừng khoá nút. Không ghi gì khi: tài khoản người giữ bị khoá, nhiều workspace cùng khớp nhánh, commit đã bị push mới hơn thay thế, hoặc không xác nhận được commit còn là đầu nhánh (GitHub không trả lời). Không có sự kiện realtime riêng cho trường này. Lý do cũ có thể còn hiện sau khi đổi repo, cho tới lần nộp sau.

**Sự kiện SignalR mới** (gửi mọi người đang kết nối workspace, sau khi đã lưu; nhận xong thì gọi lại API):

| Sự kiện | Nội dung | Khi nào |
|---|---|---|
| `SubmissionCreated` | `{ submissionId, featureId }` | Có bản nộp mới (nộp tay hoặc tự nộp) |
| `FeatureClaimed` | `{ featureId, claimedBy }` | Có người nhận tính năng (nhận tính năng dự phòng vẫn gửi thêm `BackupFeatureClaimed` như cũ) |
| `ScopeLocked` | `{ version }` | Niêm phong phạm vi |
| `FeatureChallengeChanged` | `{ challengeId, status }` (`status` là chữ) | Gửi, chốt điểm, duyệt, từ chối yêu cầu đổi phạm vi. Duyệt tạo phiên bản mới: tải lại cả phạm vi |
| `VerificationUpdated` | `{ version }` | Checklist đổi (tick, xác nhận, đánh dấu áp dụng, AI xếp nhóm) |

### 2.29. Trả lại tính năng đã nhận (không có migration)

`DELETE /api/workspaces/{workspaceId}/assignments/{featureId}` trả `204`. Chỉ **người đang giữ** gọi được.

- `403 NOT_FEATURE_HOLDER`: không phải người giữ, hoặc đã trả rồi.
- `409 FEATURE_ALREADY_APPROVED`: bản nộp mới nhất đã duyệt. Vẫn trả được khi VERIFY đang báo tính năng đó "chưa chạy đúng".
- `409 WORKSPACE_ARCHIVED`: workspace đã lưu trữ.
- Nhánh trên GitHub được giữ. Chính người đó nhận lại thì làm tiếp; người khác nhận thì có nhánh mới từ `main`, **không kế thừa code chưa merge**.
- Bản nộp và cảnh báo lệch phạm vi giữ nguyên. Ghi nhật ký `FEATURE_RELEASED`.
- Sự kiện `FeatureReleased` `{ featureId, releasedBy }` gửi cả workspace.

### 2.30. Đề xuất thay đổi: AI viết giúp, và ngân sách tính lại sau khi phát hành (có migration `AddChallengeScopeAndCriteria`)

- **Endpoint mới** `POST /api/workspaces/{id}/challenges/draft`: gửi `{ name, description, answeredQuestions?: [{ question, answer }] }` (`description` tối đa 2000, tối đa 3 câu trả lời). Nhận `{ clarifyingQuestions, description, scope, acceptanceCriteria }`. Không lưu gì. Chỉ một vòng hỏi: gửi kèm câu trả lời thì `clarifyingQuestions` rỗng. Lượt hai gửi lại đúng câu người dùng đã gõ, không gửi bản nháp.
- **Gửi đề xuất** nhận thêm `scope` và `acceptanceCriteria` (tối đa 1000), đều không bắt buộc. `FeatureChallengeDto` trả thêm hai trường này (`null` với đề xuất cũ).
- **Ngân sách:** sau khi phát hành, tính năng đã nằm trên Ship Card mới nhất không còn chiếm điểm khi duyệt đề xuất. Không đổi DTO. `GET .../lock/check` chỉ dùng trước lần khoá đầu nên không đổi.
- Số liệu AI của Admin có thêm `purpose` `ChallengeDraft`.

## 3. Luồng GitHub (OAuth) cho Frontend

Hai luồng dùng **cùng một GitHub OAuth App và cùng callback**:

### 3.1. Đăng nhập bằng GitHub

1. FE gọi `GET https://localhost:7138/api/auth/github/login-url` với `credentials: 'include'`. Nhận `{ "url": "https://github.com/login/oauth/authorize?..." }`.
2. FE điều hướng cả trang (`window.location.href = url`). **Không** mở trong iframe, **không** dùng popup chặn cookie.
3. Người dùng bấm Authorize trên GitHub. GitHub gọi `https://localhost:7138/api/auth/github/callback`, rồi backend chuyển hướng về FE:
   - Thành công: `http://localhost:3000/oauth-callback?handoff=<mã dùng một lần>`
   - Lỗi: `http://localhost:3000/login?error=<errorCode>` (ví dụ `invalid_state`, `GITHUB_EMAIL_UNAVAILABLE`)
4. Trang `/oauth-callback` đọc `handoff` và gọi `POST /api/auth/github/exchange` với body `{ "handoffCode": "<mã>" }` và `credentials: 'include'`. Nhận cùng dạng dữ liệu như `login` (`accessToken`, ...) và cookie refresh token được đặt.

### 3.2. Kết nối (hoặc kết nối lại) GitHub cho tài khoản đang đăng nhập

1. Gọi `GET /api/auth/github/connect-url` với `Authorization: Bearer ...` **và** `credentials: 'include'`. Nhận `{ "url": ... }`.
2. Điều hướng cả trang tới `url`.
3. Callback chuyển hướng về FE:
   - Thành công: `http://localhost:3000/settings?github=connected`
   - Lỗi: `http://localhost:3000/settings?error=<errorCode>` (ví dụ `GITHUB_ACCOUNT_ALREADY_LINKED`)
4. FE hiển thị kết quả dựa vào query này rồi xóa query khỏi URL.

Lưu ý: nếu người dùng đã cấp quyền cho ShipMate trước đó, GitHub **tự chấp nhận**, không hiện màn hình Authorize. Việc kết nối lại vẫn diễn ra bình thường.

### 3.3. Chọn và liên kết repo (Manager)

1. `GET /api/workspaces/{id}/github/repos` trả danh sách: `[{ "owner", "name", "isPrivate", "defaultBranch" }]`.
2. `POST /api/workspaces/{id}/github/link` với `{ "owner", "name" }`.
3. Lỗi thường gặp: `GITHUB_NOT_CONNECTED` (chưa kết nối hoặc token hết hạn), `GITHUB_APP_NOT_INSTALLED` (mở `details.installUrl`), `GITHUB_REPO_NOT_ACCESSIBLE`.

**Token GitHub hết hạn sau khoảng 8 giờ nhưng backend tự làm mới** bằng refresh token (hiệu lực khoảng 6 tháng), nên người dùng hiếm khi phải kết nối lại. Chỉ khi refresh token hết hạn hoặc bị thu hồi thì các lời gọi cần GitHub trả `GITHUB_NOT_CONNECTED`; lúc đó FE nên hiện nút "Kết nối lại GitHub" (mục 3.2) thay vì báo lỗi chung.

---

## 4. Chạy backend ở máy local và test GitHub

Mục này đi từ máy trống tới lúc test được GitHub. Làm theo thứ tự. Mỗi bước có cách kiểm tra "đã đúng chưa".

### 4.0. Tổng quan: cần gì cho từng mức

| Mức | Test được gì | Cần |
|---|---|---|
| **Mức 0** | Gọi API, đăng nhập bằng email, workspace, DEFINE, LOCK (không AI thì không chạy được bước AI) | Mục 4.1 đến 4.5 |
| **Mức 1** | Đăng nhập bằng GitHub, kết nối GitHub, ngắt kết nối, lỗi `invalid_state` | Mức 0 + một GitHub OAuth App của riêng bạn (mục 4.6) |
| **Mức 2** | Liệt kê và liên kết repo, nhận feature (bot tạo nhánh), mời và gỡ thành viên khỏi repo, BUILD | Mức 1 + GitHub App `shipmate-bot-dev` và khóa riêng `.pem` + quyền vào repo thử (mục 4.7) |

Phần lớn việc của FE (đăng nhập, kết nối, màn hình cài đặt GitHub) **chỉ cần Mức 1**. Mức 2 chỉ cần với người làm màn hình liên kết repo, nhận feature và BUILD.

### 4.1. Cài công cụ

| Công cụ | Ghi chú |
|---|---|
| .NET 8 SDK trở lên | Kiểm tra: `dotnet --version` |
| PostgreSQL | Chạy ở `localhost:5432`. Backend dùng PostgreSQL (README còn ghi InMemory là đã lỗi thời) |
| Công cụ `dotnet-ef` | `dotnet tool install --global dotnet-ef`. Kiểm tra: `dotnet ef --version` |
| `git`, trình duyệt Chrome hoặc Edge | |

### 4.2. Tạo database và bảng

Backend **không tự tạo bảng**. Làm hai việc:

1. Tạo một database rỗng tên `shipmate` trong PostgreSQL (bằng pgAdmin, DBeaver hoặc `createdb`).
2. Tạo bảng bằng migration, chạy ở thư mục gốc của repo:

```bash
dotnet ef database update --project ShipMate.Infrastructure --startup-project ShipMate.API
```

**Mỗi lần lấy code có migration mới, phải chạy lại lệnh trên trước khi bật backend.** Ví dụ, nếu thiếu `AddOtpAttemptLimit`, các truy vấn tài khoản (gồm đăng nhập) sẽ lỗi vì thiếu cột `otp_failed_attempts`.

Kiểm tra: chạy lệnh dưới, kết quả phải liệt kê các migration (cuối danh sách là `AddAutoSubmitIssue`) và không có dòng nào ghi `(Pending)`:

```bash
dotnet ef migrations list --project ShipMate.Infrastructure --startup-project ShipMate.API
```

Lỗi hay gặp: "password authentication failed" nghĩa là sai mật khẩu trong chuỗi kết nối ở mục 4.3.

### 4.3. Tạo file cấu hình

Repo có file mẫu `ShipMate.API/appsettings.Development.example.json` (không chứa bí mật). Sao chép thành `ShipMate.API/appsettings.Development.json`. File này **bị gitignore**, không bao giờ commit.

```bash
cp ShipMate.API/appsettings.Development.example.json ShipMate.API/appsettings.Development.json
```

Điền các giá trị:

| Khóa | Cách có giá trị | Bắt buộc |
|---|---|---|
| `ConnectionStrings:DefaultConnection` | Đổi `Password=` thành mật khẩu PostgreSQL của bạn | Có |
| `Jwt:Secret` | Tự tạo: `openssl rand -base64 48` (chuỗi từ 32 ký tự trở lên). **Mỗi máy tự tạo, không cần dùng chung** | Có |
| `Encryption:Key` | Tự tạo: `openssl rand -base64 32` (đúng 32 byte, dạng base64). **Mỗi máy tự tạo.** Dùng để mã hóa token GitHub lưu trong DB của bạn | Có |
| `Resend:ApiKey` | Khóa gửi email (mã xác minh đăng ký, đặt lại mật khẩu). Có thể để trống nếu bạn đăng nhập bằng GitHub (xem 4.5) | Chỉ khi đăng ký bằng email |
| `Gemini:ApiKey` | Khóa AI. Lấy miễn phí ở Google AI Studio. Thiếu khóa thì các bước AI của DEFINE, LOCK, BUILD báo lỗi | Chỉ khi test bước AI |
| `RateLimits:AuthGuess`, `RateLimits:AuthMail` | Số request tối đa mỗi IP cho hai nhóm ở mục 2.16 (mặc định `30` và `10`). Phải là số nguyên từ 1 trở lên, nếu không backend **không khởi động**. Tăng lên khi nhiều người test hoặc demo trên cùng mạng, ví dụ `"RateLimits": { "AuthGuess": 300, "AuthMail": 100 }` | Không |
| `RateLimits:Ai` | Số lần gọi AI tối đa của mỗi người dùng trong 10 phút (mục 2.17, mặc định `10`). Phải từ 1 trở lên, nếu không backend **không khởi động**. Ngày demo có thể tăng, ví dụ `"RateLimits": { "Ai": 30 }` | Không |
| `GitHub:ClientId`, `GitHub:ClientSecret` | Mục 4.6 | Mức 1 trở lên |
| `GitHubApp:AppId`, `Slug`, `PrivateKeyPath` | Mục 4.7 | Mức 2 |
| `GitHubApp:WebhookSecret` | Mục 4.11. Để trống thì backend từ chối mọi webhook (`401`), nút Nộp vẫn chạy bình thường | Chỉ khi thử tự nộp khi push |

Nếu không có `openssl` (Windows), dùng PowerShell: `[Convert]::ToBase64String([byte[]](1..32 | ForEach-Object { Get-Random -Maximum 256 }))` cho `Encryption:Key`.

`App:FrontendBaseUrl` mặc định là `http://localhost:3000`. Nếu FE của bạn chạy cổng khác, đổi giá trị này. CORS và đích chuyển hướng sau khi đăng nhập GitHub đều dùng giá trị đó.

**Tuyệt đối không dán khóa, secret hay file `.pem` vào chat chung, issue, commit hoặc ảnh chụp màn hình.**

### 4.4. Tin chứng chỉ HTTPS của .NET

GitHub gọi về `https://localhost:7138/...` và cookie chống giả mạo có cờ `Secure`, nên backend **phải chạy HTTPS** và trình duyệt phải tin chứng chỉ. Làm một lần mỗi máy:

```bash
dotnet dev-certs https --trust
```

Windows hiện hộp thoại xác nhận, bấm Yes. Sau đó **đóng hẳn rồi mở lại trình duyệt**. Lệnh chỉ thêm chứng chỉ cho `localhost` của máy bạn, không ảnh hưởng gì khác.

### 4.5. Chạy backend và tạo tài khoản đầu tiên

```bash
dotnet run --project ShipMate.API --launch-profile https
```

Kiểm tra: mở `https://localhost:7138/swagger` thấy Swagger, **không có cảnh báo chứng chỉ**. Profile `http` mặc định (cổng 5140) **không dùng được cho GitHub**: đăng nhập sẽ lỗi `invalid_state`.

DB mới thì rỗng, bạn cần một tài khoản:

- **Cách nhanh nhất (cần Mức 1): đăng nhập bằng GitHub.** Tài khoản được tạo và đã xác minh email ngay, **không cần Resend**.
- **Đăng ký bằng email:** cần `Resend:ApiKey` thật và một địa chỉ email thật, vì mã xác minh được gửi qua email. Không có khóa thì bước đăng ký lỗi.
- **Tài khoản Admin (để làm màn hình Admin):** điền mục `AdminSeed` trong `appsettings.Development.json` (`Email`, `Password` có ít nhất 8 ký tự, 1 chữ hoa, 1 chữ số, và `DisplayName` tùy chọn) rồi chạy lại backend. Tài khoản được tạo một lần, đã xác minh email; lần chạy sau không đổi mật khẩu. Email đó không được trùng với một tài khoản Developer có sẵn.

### 4.6. Mức 1: GitHub OAuth App của riêng bạn

Mỗi người tự tạo để **không phải dùng chung `ClientSecret`**. Mất khoảng 2 phút.

1. GitHub, **Settings**, **Developer settings**, **OAuth Apps**, **New OAuth App**.
2. Điền:
   - Application name: tùy ý (ví dụ `ShipMate local - <tên bạn>`).
   - Homepage URL: `http://localhost:3000`.
   - **Authorization callback URL: đúng `https://localhost:7138/api/auth/github/callback`** (sai một ký tự là callback hỏng).
3. Bấm **Register application**. Sao chép **Client ID**. Bấm **Generate a new client secret** và sao chép secret ngay (chỉ hiện một lần).
4. Dán vào `appsettings.Development.json`:
   - `GitHub:ClientId` là Client ID.
   - `GitHub:ClientSecret` là secret vừa tạo.
5. Khởi động lại backend.

Các quyền (`read:user user:email repo`) do backend tự đặt trong link, bạn không phải chọn.

**Kiểm tra Mức 1** (Swagger hoặc FE):
1. `GET https://localhost:7138/api/auth/github/login-url` trả `{ "url": "https://github.com/login/oauth/authorize?..." }`, và phản hồi đặt cookie `githubOAuthState`.
2. Mở `url` trong **cùng trình duyệt**, bấm **Authorize**.
3. Trình duyệt chuyển tới `http://localhost:3000/oauth-callback?handoff=...`. Trang này lỗi kết nối nếu FE chưa chạy, nhưng **thanh địa chỉ có `handoff=` nghĩa là backend đã làm đúng**.
4. Gọi `POST /api/auth/github/exchange` với `{ "handoffCode": "<giá trị handoff>" }`, phải nhận `accessToken`.

Giới hạn của OAuth App riêng: repo của **tổ chức** chỉ hiện trong danh sách repo nếu **chủ tổ chức duyệt** OAuth App của bạn. Với org thử `shipmate-test-org` việc này do Bảo làm, nên người cần Mức 2 hãy dùng mục 4.7.

### 4.7. Mức 2: liên kết repo, nhận feature, BUILD

Phần này cần hai thứ không tự tạo được, vì gắn với GitHub App `shipmate-bot-dev` và org thử:

1. **GitHub App `shipmate-bot-dev`**: xin Bảo `AppId` và `Slug`, cùng **file khóa riêng `.pem`** (qua kênh riêng, ví dụ gửi file trực tiếp). Lưu file ở ngoài repo, rồi đặt `GitHubApp:PrivateKeyPath` bằng đường dẫn đầy đủ tới file đó (ví dụ `C:/keys/shipmate-bot-dev.pem`). Nếu khóa bị lộ, nhờ Bảo thu hồi và tạo khóa mới.
2. **Quyền vào repo thử `shipmate-test-org/demo-app`** (đã cài sẵn App): nhờ Bảo thêm tài khoản GitHub của bạn vào org hoặc làm cộng tác viên của repo, và đảm bảo org cho phép OAuth App bạn đang dùng truy cập. Nếu việc duyệt OAuth App riêng của bạn là bất tiện, hãy xin Bảo dùng chung OAuth App đã được duyệt cho org thử (`ClientId` và `ClientSecret` qua kênh riêng).

**Kiểm tra Mức 2:**
1. Đăng nhập tài khoản ShipMate là **Manager** của một workspace, đã kết nối GitHub.
2. `GET /api/workspaces/{id}/github/repos` có `demo-app`.
3. `POST /api/workspaces/{id}/github/link` với `{ "owner": "shipmate-test-org", "name": "demo-app" }` trả 200.
4. `GET /api/workspaces/{id}/setup` có `repoLinked: true`, `appInstalled: true`, `mergeGateEnabled: true`.

Nếu bạn không muốn tự cấu hình Mức 2, cách khác là để **Bảo chạy backend** và FE nối vào địa chỉ đó (cần Bảo cấu hình CORS cho FE của bạn; nói riêng với Bảo).

### 4.8. Gọi từ Frontend

- Mọi lời gọi tới backend dùng `https://localhost:7138`, kèm `credentials: 'include'`.
- Trình duyệt phải là **một** trình duyệt từ lúc FE lấy link (`login-url` hoặc `connect-url`) tới lúc người dùng bấm Authorize. Cookie `githubOAuthState` lưu ở trình duyệt đã gọi; Authorize ở trình duyệt khác thì callback trả `invalid_state`.
- Cookie `githubOAuthState` sống 10 phút. Để trang chờ lâu hơn thì phải lấy link mới.
- Trình duyệt nhúng, cửa sổ ẩn danh hoặc trình duyệt khác với nơi gọi API đều có phiên đăng nhập GitHub riêng; hãy chắc người dùng đang đăng nhập đúng tài khoản GitHub.

### 4.9. Dữ liệu thử trên GitHub (Mức 2)

| Thứ | Giá trị |
|---|---|
| Org và repo thử | `shipmate-test-org/demo-app` |
| Bot | GitHub App `shipmate-bot-dev` (đã cài lên `demo-app`) |
| Tài khoản GitHub thử | Bảo cấp; mỗi tài khoản GitHub chỉ gắn được với **một** người dùng ShipMate |

Tài khoản mẫu cho DEFINE và LOCK nằm trong `define-demo-data.md` (file **không** commit, xin Bảo). Email của tài khoản mẫu là địa chỉ giả (`example.com`) nên email thông báo thật sự không gửi được; backend ghi cảnh báo rồi đi tiếp, không lỗi.

### 4.10. Lỗi thường gặp

| Hiện tượng | Nguyên nhân | Cách xử lý |
|---|---|---|
| Backend không khởi động, báo `Jwt:Secret is not configured` hoặc `Encryption:Key is not configured` | Thiếu khóa trong `appsettings.Development.json` | Điền ở mục 4.3 |
| Backend không khởi động, báo `RateLimits:... must be at least 1` hoặc không đổi được giá trị `RateLimits:...` sang số | Hạn mức trong cấu hình sai | Đặt số nguyên từ 1 trở lên, hoặc xóa khóa đó để dùng mặc định (mục 4.3) |
| Đăng nhập, đăng ký hoặc nhập mã trả `429 RATE_LIMITED` khi đang dev | Đã hết hạn mức của địa chỉ IP (mục 2.16) | Chờ, khởi động lại backend, hoặc tăng hạn mức (mục 4.3) |
| Backend báo lỗi base64 khi khởi động | `Encryption:Key` không phải base64 hợp lệ | Tạo lại bằng `openssl rand -base64 32` |
| Lỗi kết nối PostgreSQL, hoặc "relation ... does not exist" | Chưa chạy PostgreSQL, sai mật khẩu, hoặc chưa chạy migration | Mục 4.2 |
| `ERR_CERT_AUTHORITY_INVALID` khi mở `https://localhost:7138` | Chưa tin chứng chỉ dev | Mục 4.4, mở lại trình duyệt |
| Chuyển về `/login?error=invalid_state` | Backend chạy HTTP; hoặc Authorize ở trình duyệt khác; hoặc để trang quá 10 phút | Chạy profile `https`, dùng một trình duyệt, lấy link mới |
| GitHub báo "redirect_uri is not associated with this application" | Callback URL của OAuth App không khớp | Đặt đúng `https://localhost:7138/api/auth/github/callback` |
| `/settings?error=GITHUB_ACCOUNT_ALREADY_LINKED` | Tài khoản GitHub đang đăng nhập đã gắn với người dùng ShipMate khác | Đăng nhập GitHub bằng tài khoản khác (đăng xuất GitHub trước) |
| Trình duyệt dẫn tới `http://localhost:3000/...` mà trang lỗi kết nối | FE chưa chạy ở cổng 3000 | Chạy FE ở 3000 hoặc đổi `App:FrontendBaseUrl` |
| Gọi API từ FE báo lỗi CORS | FE không chạy ở `http://localhost:3000`, hoặc thiếu `credentials: 'include'` | Dùng đúng origin; thêm `credentials` |
| `GET /github/repos` thiếu repo của org | Org chưa duyệt OAuth App của bạn | Nhờ chủ org duyệt, hoặc dùng OAuth App đã duyệt (mục 4.7) |
| `GITHUB_NOT_CONNECTED` dù đã kết nối từ trước | Refresh token hết hạn hoặc bị thu hồi (hoặc GitHub App bị gỡ quyền của người dùng) | Gọi lại `connect-url` (mục 3.2) |
| `GITHUB_APP_NOT_INSTALLED` | Chưa cài App lên repo | Mở `details.installUrl`, chọn repo, cài |
| Lỗi 500 khi liên kết repo và log nhắc `GitHubApp:AppId` hoặc `PrivateKeyPath` | Chưa cấu hình GitHub App cho Mức 2 | Mục 4.7 |
| Đăng ký bằng email lỗi | Thiếu hoặc sai `Resend:ApiKey` | Dùng đăng nhập GitHub, hoặc cấu hình Resend |
| Chấp nhận lời mời bị `GITHUB_REQUIRED_TO_JOIN` | Người dùng chưa kết nối GitHub | Cho họ kết nối (mục 3.2) rồi chấp nhận lại |
| Recent Deliveries của App ghi `401` | Secret ở App và ở backend khác nhau, hoặc backend để trống `GitHubApp:WebhookSecret` | Đặt cùng một secret ở cả hai (mục 4.11) |
| Recent Deliveries ghi `307` | Tunnel trỏ vào `http://localhost:5140` trong khi backend chạy profile `https` | Trỏ tunnel vào `https://localhost:7138` |
| Recent Deliveries ghi `202` nhưng không có bài nộp | Push bị lọc hoặc bị từ chối (mục 2.25) | Xem `build.autoSubmitIssue` trong `GET .../assignments` (mục 2.28); không có thì tìm dòng `not submitting` trong log backend |


### 4.11. Thử webhook: tự nộp khi push, kiểm `main` (không bắt buộc)

Chỉ cần khi muốn thử mục 2.25 và 2.26. Không làm phần này thì mọi thứ khác vẫn chạy: phải bấm Nộp, và `main` chỉ được kiểm sau mỗi lần nộp.

**Thử trên máy, không cần GitHub.** Đặt `GitHubApp:WebhookSecret` (ví dụ `thu-tren-may`), chạy profile `http`, rồi gửi một `ping` đã ký bằng PowerShell:

```powershell
$secret = 'thu-tren-may'
$body = '{"zen":"test"}'
$hmac = [Security.Cryptography.HMACSHA256]::new([Text.Encoding]::UTF8.GetBytes($secret))
$sig = 'sha256=' + -join ($hmac.ComputeHash([Text.Encoding]::UTF8.GetBytes($body)) | ForEach-Object { $_.ToString('x2') })
Invoke-WebRequest -UseBasicParsing -Method Post -Uri http://localhost:5140/api/webhooks/github -ContentType 'application/json' -Body $body -Headers @{ 'X-Hub-Signature-256' = $sig; 'X-GitHub-Event' = 'ping' }
```

Đúng thì ra `200`. Sai secret thì ra `401`.

**Thử thật với GitHub.** GitHub phải gọi được tới backend của bạn, nên cần một tunnel (ví dụ ngrok, Cloudflare Tunnel) trỏ vào `https://localhost:7138` (profile `https`).
1. Tạo secret (32 byte ngẫu nhiên):

```powershell
$b = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); -join ($b | ForEach-Object { $_.ToString('x2') })
```

2. Người giữ App `shipmate-bot-dev` (Bảo) mở trang App, phần **Webhook**: bật Active, URL `https://<địa-chỉ-tunnel>/api/webhooks/github`, dán secret. Ở **Permissions & events**: quyền Contents và Pull requests là `Read-only` trở lên, và tick hai sự kiện **Push** và **Pull request**. Nếu phải thêm quyền mới, người cài App lên repo phải bấm duyệt thì quyền mới có hiệu lực.
3. Đặt cùng secret cho backend: `GitHubApp:WebhookSecret` trong `appsettings.Development.json`, hoặc biến môi trường `GitHubApp__WebhookSecret`. **Không commit secret.**
4. Push một commit lên `staging/...` của tính năng đang giữ: trong vài giây có bài nộp mới, và Recent Deliveries của App ghi `202`.
5. Push thẳng một commit vào `main` của repo thử (workspace đã Lock): khoảng 30 giây sau audit có `DIRECT_PUSH_DETECTED` với `NO_PULL_REQUEST`. Merge một PR đã có check "Scope check passed": không ghi gì.

Lưu ý:
- Một App chỉ có **một** URL webhook: khi URL trỏ vào máy bạn thì push của mọi người trên các repo đã cài App đều đi về máy bạn. Thử xong thì trả URL lại hoặc tắt webhook, và tắt tunnel (tunnel mở **cả API** ra internet).
- Sự kiện đang xếp hàng mất khi tắt backend, GitHub không tự gửi lại: bấm **Redeliver** trong Recent Deliveries, hoặc bấm Nộp.
- Lộ secret thì tạo secret mới và đổi ở **cả** App và backend.

---

## 5. Danh sách việc FE nên kiểm tra sau khi đọc file này

- [ ] Màn hình chấp nhận lời mời xử lý `GITHUB_REQUIRED_TO_JOIN` bằng cách dẫn tới kết nối GitHub rồi quay lại.
- [ ] Hiển thị `repoInvite` sau khi chấp nhận (đặc biệt `sent` và `failed`).
- [ ] Nút xóa thành viên xử lý `502 GITHUB_REVOKE_FAILED`: cho thử lại, và `?force=true` kèm cảnh báo.
- [ ] Bỏ liên kết hoặc đổi repo xử lý `502 GITHUB_REVOKE_FAILED`.
- [ ] Ngắt kết nối GitHub xử lý `GITHUB_DISCONNECT_BLOCKED_BY_LINKED_WORKSPACES` bằng lời giải thích.
- [ ] Mọi chỗ gặp `GITHUB_NOT_CONNECTED` có nút kết nối lại GitHub.
- [ ] Không dùng `title` để phân loại lỗi (đã đổi theo mã HTTP); chỉ dùng `errorCode`.
- [ ] Màn hình VERIFY (mục 2.10): danh sách version, tick từng mục, ghi chú, Manager đánh dấu "không áp dụng" kèm lý do; xử lý `VERIFY_CHECKLIST_CONFLICT` bằng cách tải lại.
- [ ] Next Best Action xử lý hành động `CompleteVerification` và `blockedReason` không kèm `blockedByFeatureId`.
- [ ] Màn hình SHIP (mục 2.12): vẽ từ `readiness`, hiện token và đường dẫn file cho Manager, kết quả từng bước kiểm, xử lý `SHIP_RATE_LIMITED` bằng `retryAfter`, và `SHIP_VERSION_NOT_LATEST` bằng cách tải lại.
- [ ] Ship Card: hiện 7 phần điểm, bật/tắt công khai, trang công khai theo `publicSlug` gọi `verify`.
- [ ] Next Best Action xử lý hành động `ShipVersion` (chỉ Manager nhận).
- [ ] 401 giữa phiên: thử refresh. Gặp `400 INVALID_OR_EXPIRED_TOKEN` thì về trang đăng nhập và báo phiên đã hết; gặp `403 ACCOUNT_LOCKED` thì về trang đăng nhập và báo tài khoản bị khóa (mục 2.13).
- [ ] Nhiều tab không gửi cùng một refresh token; refresh bị `400` thì coi là hết phiên, không gửi lại (mục 2.14).
- [ ] Trang nhập OTP: với `400`, không khẳng định chỉ do sai mã; nhắc người dùng dùng mã mới nhất và có thể phải chờ tới 1 giờ nếu đã nhập sai nhiều lần (mục 2.15).
- [ ] Các trang đăng nhập, đăng ký, quên mật khẩu, nhập OTP và đổi mật khẩu xử lý `429 RATE_LIMITED`: không tự gửi lại, báo người dùng thử lại sau (mục 2.16).
- [ ] DEFINE, LOCK và Feature Challenge xử lý `429 RATE_LIMITED` của hạn mức AI bằng `details.retryAfter`, phân biệt với `AI_RATE_LIMITED` của Gemini (mục 2.17).
- [ ] Hiện `acceptanceCriteria` ở DEFINE, LOCK và VERIFY; cảnh báo theo `featuresWithoutAcceptanceCriteria` (mục 2.18).
- [ ] Panel câu hỏi làm rõ gọi `/questions` trước lần phân tích đầu, gửi `answeredQuestions` và `skippedQuestions`, hiện `clarifyingQuestions` sau phân tích ở dạng chỉ đọc; hiển thị `unappliedAnswers` (mục 2.19).
- [ ] Không còn bắt chọn Frontend/Backend ở DEFINE, LOCK và Feature Challenge; bỏ xử lý `FEATURE_LAYER_MISSING` (mục 2.20).
- [ ] Ship Card hiện deadline lúc khoá và lúc phát hành, số lần đổi, số tính năng đã duyệt, số xác nhận và số lần tự bỏ qua cảnh báo; ẩn khi các trường là `null` (mục 2.21).
- [ ] VERIFY: nút báo "Không đạt", rút (người báo) và gỡ (Manager); xử lý `VERIFY_NEEDS_FIX_ACTIVE` và `VERIFY_NEEDS_FIX_NOT_REPORTER`; nghe `VerificationNeedsFixUpdated` (mục 2.22).
- [ ] Workspace `Archived`: khoá nút ghi, và vẫn xử lý `409 WORKSPACE_ARCHIVED` khi trạng thái đổi giữa chừng (mục 2.23).
- [ ] Huỷ lời mời gửi `member.id`, xử lý `409 INVITATION_NOT_PENDING` bằng cách tải lại danh sách (mục 2.24).
- [ ] Danh sách thành viên hiện nhãn khi `accountLocked = true`.
- [ ] Tài khoản Admin: không có màn hình workspace; bỏ nút đổi role; ẩn nút khóa với dòng là Admin (`ADMIN_ACCOUNT_PROTECTED`).
- [ ] Màn hình cấu hình: giới hạn ô nhập theo `limits`, gửi kèm `revision`, xử lý `SETTINGS_CHANGED_BY_OTHER` bằng cách tải lại, ghi rõ chỉ workspace mới nhận giá trị mới.
- [ ] Không viết cứng ngân sách 10 điểm/dev; đọc `budget` từ `GET .../lock/check`.
- [ ] Màn hình báo cáo: `ai/usage` theo ngày và luồng, `monitoring/overview`.
- [ ] Màn hình BUILD tải lại dữ liệu khi quay lại tab (hoặc định kỳ khi đang mở), phòng lúc mất kết nối realtime (mục 2.25).
- [ ] Nút trả lại tính năng cho người giữ, nghe `FeatureReleased` (mục 2.29).
- [ ] Nhận 5 sự kiện realtime mới, dùng `myRole`, `currentStage`, lịch sử bản nộp và `autoSubmitIssue` (mục 2.28).
