# 架構

```mermaid
flowchart LR
    Tray[TrayIconManager] --> Ctx[MainApplicationContext]
    Ctx --> Engine[RenewalEngine]
    Engine --> Net[NetworkMonitor]
    Engine --> Det[CaptivePortalDetector]
    Engine --> Auth[AuthenticationService]
    Engine --> Gate[RetryGate]
    Det --> Sess[PortalSessionManager]
    Auth --> Parser[PortalHtmlParser]
    Auth --> Trust[PortalTrust]
    Auth --> Status[SessionStatusManager]
    Engine --> Store[CredentialManager / ConfigurationManager]
```

## 流程

1. `RenewalEngine` 每 30 秒讀取一次介面、Gateway 與 Windows Network List Manager 狀態，不發送封包。
2. 只有下列情況才做 HTTP 探測：啟動、網路改變、喚醒或解鎖、手動要求、Windows 回報沒有 Internet、接近預估到期、低頻保底檢查。
3. 任一探測點回傳預期內容即為正常。被導向或直接回應登入頁才視為入口；全部連線失敗則為 DNS 異常或 Internet 中斷。
4. 登入沿用取得登入頁時的同一組 Cookie。提交後必須再次探測成功，才記為認證成功。

整個檢查與登入流程由同一個鎖保護，不會同時執行兩次。

## 關鍵決定

**保底檢查（預設 30 分鐘）。** 原始規格只列出四種探測時機，但 Session 若是先用瀏覽器登入，程式不知道到期時間，而 Windows 不一定會立刻察覺認證失效。因此加上低頻檢查，間隔刻意大於 20 分鐘的閒置參數，以免變成 keepalive。設為 0 可停用。

**信任主機。** `PortalTrust` 比對主機、連接埠與（有指定時的）通訊協定。登入頁、表單目標與提交後的每次導向都要通過；拒絕 HTTPS 降為 HTTP。入口若走 HTTP，仍無法防範冒用相同主機名稱的假基地台。

**不執行 JavaScript。** `vlan_id` 以靜態方式讀取常值指派，略過註解。值為 0、缺漏或互相矛盾時停止提交。其他由腳本計算、無法取得的隱藏欄位會在 Log 留下欄位名稱。

**表單歸屬。** 入口把 `<form>` 直接包在表格列之間，解析後輸入框不會是表單的子元素。`FormOwnership` 以原始碼位置重建歸屬，範圍為 `<form>` 到 `</form>`。

**拒絕的處理。** 明確指出帳密錯誤時立即停用，並寫入 `state.json`，重新開機後仍有效。原因不明的拒絕每 30 分鐘最多再試一次，累計三次即停用。

**到期時間。** 依序採用 `time_leftcount`、`expiretime`、`sessionlength`。都無法判讀時視為未知，不假設 8 小時。`sessiontime` 是總時長而非已用時間，不參與計算。

**不碰登出網址。** 成功頁的腳本含有 `logoff.shtml` 與 `1.1.1.1`，成功頁與任何登出網址都不會被當成導向跟隨。

## 資料

位於 `%LOCALAPPDATA%\WiFiAutoRenew`：`settings.json`、`credentials.dat`（DPAPI CurrentUser）、`state.json`、`logs\`。

`settings.json` 另有兩個未出現在介面的選項：`RequireWifiAdapter`（設為 `false` 可用於有線網路）與 `ProbeEndpoints`（探測網址，限 HTTP）。環境變數 `WIFIAUTORENEW_DATA_DIR` 可改變資料夾位置，供測試使用。

## 備援方案

若真實入口必須執行 JavaScript 才能登入，再評估 WebView2。判斷依據是 Log 中的 `Login Page Parsing Failed`、`Script-assigned Fields Left Empty` 與 `Authentication Rejected`。
