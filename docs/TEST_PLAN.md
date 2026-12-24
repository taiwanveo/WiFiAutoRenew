# 測試計畫與結果

結果日期：2026-12-24。環境：Windows Server 2025 x64、.NET SDK 10.0.405。這台機器沒有 Wi-Fi 網卡。

## 已執行

| 類別 | 內容 | 結果 |
|---|---|---|
| 單元與整合測試 | 141 項，指令 `dotnet run --project src/WiFiAutoRenew.Tests -c Release` | 全數通過 |
| 變異檢查 | 刻意破壞 6 處關鍵邏輯（信任檢查、導向、VLAN 0、連線確認、停用、到期探測） | 6 處都被測試抓到 |
| 端對端 | `scripts/Test-EndToEnd.ps1`，以發佈的 EXE 對模擬入口執行 | 首次登入、到期後自動重登、單一執行個體、Log 遮蔽皆通過 |
| 介面 | 以 UI Automation 操作 EXE：首次設定、欄位驗證、密碼遮蔽、儲存、選單、紀錄視窗、從選單結束 | 通過，無殘留程序 |
| 套件漏洞 | `dotnet list package --vulnerable --include-transitive` | 無已知漏洞 |

整合測試涵蓋：正常 Internet、導向登入頁、登入成功與失敗、Cookie、Session 過期、VLAN ID 改變、新增隱藏欄位、CAPTCHA、表單消失、未知主機、表單送往其他主機、302/307/308 導向未知主機、無效 TLS 憑證、HTTP 500/403、DNS 失敗、Internet 中斷、登入後未恢復連線。

登入頁解析已用正式入口的頁面結構驗證（`Fixtures/portal-login.html`，節錄並移除地點資訊），模擬入口也採用相同結構。成功頁同樣以正式結構驗證（`Fixtures/portal-success.html`），帳號、密碼、Token、MAC 與組織資訊均為假值。

變異檢查與介面測試是在改用正式頁面結構之前執行；之後只更動頁面解析、導向判斷、錯誤訊息判斷、Log 遮蔽與模擬入口，介面程式未變。

## 尚未執行

下列項目需要在您授權的實際 Wi-Fi 環境進行，目前**不得視為已通過**。

| 項目 | 做法 | 預期 |
|---|---|---|
| Windows 10 與 11 執行 | 在實機執行 EXE | 顯示系統列圖示，不需安裝 .NET |
| 真實入口首次登入 | 認證到期時按「自動偵測」、確認主機、按「測試認證」 | 顯示認證成功並能上網 |
| 手動重新認證 | 已登入時按「立即重新認證」 | 提示目前可以上網，不重複登入 |
| 完整 8 小時週期 | 保持執行到到期 | 自動重登，紀錄有第二次 `Authentication Successful` |
| Wi-Fi 短暫中斷與切換 | 關閉再開啟 Wi-Fi | 恢復後自動重新判斷 |
| 睡眠與喚醒 | 睡眠數分鐘後喚醒 | 紀錄有 `System Resumed`，並重新檢查 |
| 重新啟動 Windows | 勾選自動啟動後重開機 | 自動啟動且能讀取帳密 |
| 密碼錯誤 | 只測一次，避免帳號鎖定 | 通知並停止自動登入 |
| 通知顯示 | 觀察登入成功的通知 | 出現 Windows 通知 |

失敗時請保留當天的 Log，並記下 `Login Page Parsing Failed`、`Authentication Rejected` 或 `Script-assigned Fields Left Empty` 所在的行。
