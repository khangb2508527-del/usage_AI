# AI Usage Monitor — OpenRouter

Ứng dụng Windows (WinForms, .NET 8) theo dõi usage/chi phí OpenRouter theo hướng
**local-first, portable, metadata-only**. Request đi qua một gateway loopback có xác
thực; key thật chỉ nằm trong vault. Ứng dụng không lưu prompt, completion hay nội
dung hội thoại.

## Tính năng chính

- **Gateway loopback** `http://127.0.0.1:8787/openrouter` tương thích OpenAI SDK.
  Gateway tự gắn key OpenRouter, stream response về client và đo token/cost.
- **Balance**: `/credits` (mua − đã dùng). Thử bằng management key nếu có, nếu không thì
  thử bằng chính API key (nhiều workspace cho phép); chỉ khi `/credits` trả 401/403 mới
  fallback về `/key` (`limit_remaining`).
- **Đối soát generation**: `/generation?id=...` lấy cost/token chính xác cho request
  đã đi qua gateway (retry khi OpenRouter trả 404 lúc generation chưa sẵn sàng).
- **Lịch sử 30 ngày**: `/activity` (cần **Management / Provisioning key**) trả các
  dòng aggregate theo UTC date + model + endpoint.
- **Model catalog**: `/models` để lấy giá tham khảo.
- Dashboard: KPI, xu hướng 24h/7d/30d, model nổi bật, danh sách request, providers,
  gateway, settings; overlay + tray; backup/export CSV.

## Chạy nhanh

### Bản đóng gói sẵn (không cần cài .NET)

```
dist\AiUsageOverlay-win-x64\AiUsageOverlay.exe
```

Lần đầu chạy, tạo vault bằng mật khẩu. Dữ liệu nằm trong `data\` cạnh file exe
(nếu thư mục không ghi được sẽ fallback về `%LOCALAPPDATA%\AiUsageOverlay\data`).

### Từ source

Yêu cầu .NET 8 SDK/Desktop Runtime trên Windows x64.

```powershell
dotnet build AiUsageOverlay.sln
dotnet run --project src/AiUsage.App/AiUsage.App.csproj
```

Tham số hữu ích:

- `--demo`: dữ liệu mẫu, không gọi mạng, không ghi DB thật.
- `--autostart`: chạy nền trong tray, không mở form mở khoá vault.
- `--show`: mở cửa sổ điều khiển (dùng khi app đã chạy).

## Cấu hình OpenRouter

1. Vào **Providers → OpenRouter → Kết nối / sửa**.
2. Nhập:
   - **API key**: key suy luận `sk-or-v1-...` (dùng cho gateway, `/key`,
     `/generation`, `/models`).
   - **Management key**: provisioning key `sk-or-v1-...` (tuỳ chọn; dùng cho
     `/credits` và `/activity` — lịch sử 30 ngày).
   - **Base URL**: mặc định `https://openrouter.ai/api/v1`.
   - Tick **Bật provider này**, bấm **Lưu**.
3. Mở **Gateway**, copy:
   - Base URL: `http://127.0.0.1:8787/openrouter`
   - API key: local token (gateway tự sinh, lưu trong vault)
4. Cấu hình client, ví dụ:

```python
from openai import OpenAI

client = OpenAI(
    base_url="http://127.0.0.1:8787/openrouter",
    api_key="<local-token-trong-Gateway-panel>",
)
```

5. Gửi request qua gateway. Dashboard tự cập nhật; scheduler định kỳ đối soát
   generation và balance.
6. `/activity` 30 ngày được **tự đối soát** khi bật *Tự đối soát 30 ngày* (tối đa mỗi
   30 phút, ngay sau khi lưu Management key). Nút **Đối soát lịch sử** ép chạy ngay.

### Các endpoint OpenRouter được dùng

| Endpoint | Key | Mục đích |
|---|---|---|
| `GET /credits` | Management key (hoặc API key nếu workspace cho phép) | tổng credit/usage → balance USD |
| `GET /key` | API key | limit/usage/remaining của key |
| `GET /generation?id=` | API key | cost + token chính xác của generation |
| `GET /activity` | Management key | aggregate 30 ngày theo ngày/model/endpoint |
| `GET /models` | API key | catalog + pricing |

## Overlay và cửa sổ điều khiển

App chỉ mở **hai cửa sổ**: overlay và một cửa sổ điều khiển duy nhất
(`AI Usage Monitor — Điều khiển`) chứa dashboard lẫn cài đặt overlay ở trang **Hiển thị**.

Overlay lấy đúng schema từ `config.json`, đổi checkbox là cột co giãn ngay, không cần restart.

- **Đọc overlay**: có hàng tiêu đề `NCC · Yêu cầu · Lần cuối · Token · Cache · Chi phí`,
  mỗi provider một dòng (`OR`, `ORCA`, `GO`) theo thứ tự cố định. Dòng `Mới nhất` ghi
  model + provider đã tự nhận; dòng `Số dư` ghi số dư và tuổi dữ liệu. Provider chưa
  cấu hình hiện `– chưa cấu hình` thay vì biến mất, nên luôn thấy mình đang theo dõi mấy API.
- **Provider trên overlay**: `overlay.modules.showOpenRouter` / `showOrcaRouter` / `showOpenCodeGo`.
  Nút **Chỉ OpenRouter** bật OR, tắt Orca/GO và dòng quota GO.
- **Dòng hiển thị**: `providers`, `lastRequest`, `balance`, `goQuota` (chỉ hiện checkbox GO quota khi bật OpenCode Go).
- **Chỉ số**: `overlay.metrics.requests` / `lastAge` / `tokens` / `cache` / `cost`.
  Mỗi chỉ số là một cột; tắt hết thì `cost` tự bật lại để overlay không trống.
- **OpenRouter card**: thu thập, poll giây, ngưỡng cảnh báo số dư (`alerts.lowBalanceUsd`),
  tự đối soát 30 ngày, trạng thái key, đối soát lịch sử.
- **Thêm key**: Providers → **Thêm key** → dán key vào ô đầu; key `sk-or-v1-…` được nhận
  diện là OpenRouter và tự điền Base URL. Chọn tay provider bằng hàng chip nếu key không
  khớp tiền tố. Management key (tuỳ chọn) chỉ dùng cho `/activity` 30 ngày.

## Chạy với key thật khi phát triển

`tools/SeedTestData` tạo `data/config.json` + vault (khoá bằng DPAPI của user hiện tại) để app
poll provider ngay, không phải nhập key qua UI:

```powershell
dotnet run --project tools/SeedTestData -- `
  --base src/AiUsage.App/bin/Debug/net8.0-windows --key-file <file-chua-key> --poll 60
```

Công cụ không in key; vault chỉ mở được bằng DPAPI trên đúng máy/tài khoản đã tạo.
Xoá `data/` sau khi test để không giữ key trong thư mục build.

## Thiết kế dữ liệu

- SQLite (`data\usage.db`), WAL, migration tự động.
- `request_events` lưu metadata chuẩn hóa: token, cache, cost, cost basis, thời gian,
  capture source, raw usage JSON (đã redact).
- Dòng `/activity` được lưu thành một `UsageEvent` tổng hợp với `request_count > 1`
  và `provider_request_id = activity:<date>:<model>[:<endpoint>]`, nhờ đó import lại
  sẽ upsert chứ không nhân đôi.
- Các aggregate dùng `SUM(request_count)` thay vì `COUNT(*)`.
- **Chống double count**: dòng `/activity` là nguồn chuẩn cho đúng UTC day + model mà
  nó phủ. Khi import, mọi dòng gateway cùng day+model bị đánh dấu `is_superseded=1`
  (giữ trên đĩa để audit, loại khỏi mọi aggregate/trend/danh sách) thay vì bỏ dòng
  activity. Nhờ vậy usage direct (không qua gateway) vẫn được cộng đúng một lần, còn
  traffic gateway không bị tính hai lần.
- **Coverage**: `UsageSnapshot.Coverage` / `ProviderUsage.Coverage` nói rõ dữ liệu phủ
  từ đâu đến đâu (`Source` = `activity` | `gateway` | `key` | `none`), có phải một
  phần (`IsPartial`) không, có thiếu Management key (`NeedsManagementKey`) không và
  `Reason` giải thích. Dashboard không được hiển thị 0 trơn khi `IsPartial = true`.
  Trạng thái lần import gần nhất được lưu trong bảng `data_coverage`.
- **Key-level stats**: `/key` được parse thành `KeyUsageSnapshot` (usage daily/weekly/
  monthly, limit, remaining, `limit_reset`, free-model requests, label, last4,
  `is_management_key`) và lưu trong payload snapshot `balance`; đây là số liệu theo
  key, không trộn với tổng workspace của `/activity`.
- Gateway event được đối soát tại chỗ bằng `/generation`, giữ nguyên capture source
  `local_gateway` và được đánh dấu `reconciled_at_ms`.

## Bảo mật

- Key nằm trong `data\secrets.vault` (PBKDF2 + AES-GCM); có thể mở khoá tự động bằng
  DPAPI trên cùng tài khoản Windows.
- Local token của gateway là secret riêng, không trùng key provider.
- Log redact Authorization/API key/token.
- Chỉ metadata usage; không lưu nội dung prompt/completion.

## Build, test, publish

```powershell
dotnet build AiUsageOverlay.sln
dotnet test AiUsageOverlay.sln
dotnet publish src/AiUsage.App/AiUsage.App.csproj -c Release -r win-x64 `
  --self-contained true -o dist/AiUsageOverlay-win-x64
```

Test hiện có (39): parser JSON/SSE, activity rollups (kể cả `date` dạng `YYYY-MM-DD HH:MM:SS`), vault, DB upsert + request_count,
gateway/activity overlap (supersede, không double count), cache hit rate theo token,
cost/giá blended $/1M chính xác, cửa sổ ngày UTC và biên GMT+7, coverage khi thiếu
Management key, parse `/key`, adapter HTTP với mock server (gồm balance theo
management/API key), gateway proxy OpenRouter end-to-end, và overlay metrics.

## Giới hạn đã biết

- `/activity` là dữ liệu tổng hợp theo ngày/model/endpoint, không thể tái tạo từng
  request riêng lẻ.
- `/activity` chỉ trả **các ngày UTC đã kết thúc**, nên usage của hôm nay (giờ VN) chỉ
  xuất hiện sau 07:00 sáng hôm sau; số của "Hôm nay" vì vậy là của ngày UTC đang mở và
  sẽ khớp dần khi OpenRouter chốt ngày.
- `/generation` có thể trả 404 trong vài giây đầu; scheduler sẽ thử lại ở chu kỳ sau.
- Management key cần cho `/activity`; `/credits` có thể đọc bằng chính API key (tùy
  workspace) và chỉ fallback `/key` khi bị 401/403. Gateway, `/key`, `/generation`,
  `/models` chỉ cần API key.
- OpenRouter không có quota cuộn kiểu OpenCode Go; UI hiển thị balance USD (và key
  limit nếu có) thay vì phần trăm quota.
