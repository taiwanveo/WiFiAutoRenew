# WiFiAutoRenew

Windows 系統列常駐程式。當 Wi-Fi 的網頁認證（Captive Portal）到期時，用**您自己的帳號**依正常流程自動重新登入，不必再手動開瀏覽器輸入帳密。

適用於以 HTML 表單登入、欄位為 `username`、`password`、`vlan_id` 的 RADIUS 認證入口。

> **目前狀態：1.0.0，尚未在真實 Wi-Fi 上驗證。** 自動化測試與模擬入口的端對端測試已通過；真實入口與完整 8 小時週期尚待實測，詳見 [測試計畫](docs/TEST_PLAN.md)。

## 特色

- 平常只被動讀取 Windows 網路狀態，不發送 keepalive。
- 確認入口真的要求登入才送出帳密；確認 Internet 恢復才算成功。
- 帳密以 Windows DPAPI 加密，只有同一個 Windows 使用者能解密。
- 帳密只送往您指定的入口主機，遇到未知主機、無效 TLS 憑證、CAPTCHA 或 OTP 一律停止並通知。
- 密碼被拒後停止自動登入，避免帳號被鎖定。
- Log 會遮蔽密碼、Cookie、Token、IP、MAC 與 Query String。

本程式不會修改伺服器的 Session 期限，也不會略過任何認證政策。

## 使用

需要 Windows 10 或 11（x64），不需要安裝 .NET，也不需要系統管理員權限。操作方式見 [使用說明](docs/USER_GUIDE.md)。

## 開發

需要 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) 與 PowerShell 7。

```powershell
dotnet run --project src/WiFiAutoRenew.Tests   # 單元與整合測試
scripts\Publish.ps1                            # 測試並產生 publish\WiFiAutoRenew.exe
scripts\Test-EndToEnd.ps1                      # 以發佈的 EXE 對模擬入口驗證
```

| 專案 | 用途 |
|---|---|
| `src/WiFiAutoRenew.Core` | 網路監控、入口偵測、表單解析、認證、排程 |
| `src/WiFiAutoRenew.App` | 系統列與設定介面 |
| `src/WiFiAutoRenew.PortalSimulator` | 本機模擬入口，僅供測試 |
| `src/WiFiAutoRenew.Tests` | 單元與整合測試 |

文件：[需求](docs/REQUIREMENTS.md)・[架構](docs/ARCHITECTURE.md)・[測試計畫](docs/TEST_PLAN.md)・[使用說明](docs/USER_GUIDE.md)
