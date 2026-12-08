# GeZi v2.0.0 安全與品質審查報告

審查日期：2026-10-05  
審查基準提交：`b3e5a65692e192f7170c69feca80f39da73a61d8`

## 審查範圍

- WPF 主程式與核心下載器原始碼
- Cookie／帳號／設定／下載歷史的本機儲存
- Python 登入橋接與內嵌 CPython/OpenSSL 執行環境
- 外部程序及 Windows Shell 啟動
- HTTP 下載、續傳 metadata 與分片清理
- 倉庫內固化的 EXE、DLL、PYD、ZIP
- Windows Release 建置與啟動煙霧測試

## 已修正問題

### 1. DPAPI 失敗時可能將 Cookie 明文寫入磁碟（高）

原本 `SecretProtector.Protect()` 在 DPAPI 發生例外時直接回傳明文，設定與帳號儲存程式仍會把該值序列化到 XML。

修正後加密失敗會拋出 `CryptographicException`，儲存操作中止，不再以可用性為由靜默落盤明文。

### 2. Cookie／service ticket 暴露於子程序命令列（高）

原本 Python helper 的完整 Cookie 與 `service_ticket` 會出現在 `ProcessStartInfo.Arguments`，同使用者權限的其他程序可能觀察到命令列。

修正後敏感值只透過 redirected stdin 傳遞。helper 已拒絕舊的敏感命令列模式；`--selftest` 等非敏感參數仍可正常使用。

### 3. 設定、帳號與歷史檔不是原子更新（中）

原本採用「刪除舊檔，再移動暫存檔」，兩個操作之間若斷電或程序終止，可能遺失資料。

修正後統一使用同目錄暫存檔、`Flush(true)`、`File.Replace`，並保留 `.bak` 備份；讀取主檔失敗時會嘗試載入備份。

### 4. 帳號檔名正規化可能碰撞（中）

原本帳號 Key 移除非法字元並截短後直接作為檔名，不同 Key 可能對應到同一檔案。

修正後檔名加入原始 Key 的 SHA-256 前 12 個十六進位字元。讀取與刪除時也會核對檔案內容中的 Key，並保留舊格式檔案的遷移相容性。

### 5. Shell URL 未限制 URI scheme（中）

原本 `OpenUrl()` 會把任意字串交給 Windows Shell。修正後只接受絕對的 HTTP／HTTPS URL，並拒絕帶有 user-info 的 URL。

### 6. 內嵌 OpenSSL 版本註解不符合實際檔案（低）

原始註解宣稱 OpenSSL 3.5.7，實際 selftest 回報為 OpenSSL 3.0.21。已移除硬編碼版本宣稱，改以 helper 的 TLS selftest 作為功能判據。

## 驗證結果

- `.NET Framework 4.8` Release 建置：成功
- 編譯警告：0
- 編譯錯誤：0
- DPAPI 加解密 round-trip：成功
- Python helper 兩份副本 SHA-256：一致
- Python `py_compile`：成功
- stdin ticket 測試：成功，伺服器正常回報假 ticket 無效
- 舊敏感命令列模式：已拒絕
- 內嵌 Python TLS selftest：成功
- `GeZi.exe` GUI 啟動 5 秒煙霧測試：成功
- Microsoft Defender 原始碼掃描：未發現威脅
- Microsoft Defender Release 輸出掃描：未發現威脅

## 尚存風險與限制

1. 專案呼叫夸克網盤非公開 API，介面、風控或服務條款變更都可能令功能失效。
2. 倉庫直接固化 CPython、OpenSSL、ZXing 及多個原生 DLL／PYD。多數檔案沒有 Authenticode 簽章；本次 Defender 掃描未發現威脅，但這不能取代可重現建置或完整供應鏈證明。
3. 下載完成主要依賴 HTTP Range、回應範圍及最終大小驗證；若上游未提供可信雜湊，無法做端到端內容完整性驗證。
4. HTTP handler 允許自動重新導向。CookieContainer 會依網域規則處理 Cookie，但仍應持續限制 API 與下載連結的可信主機範圍。
5. 分片清理會依使用者設定的根目錄掃描符合命名規則的舊檔；使用 reparse point／junction 的特殊環境仍需額外小心。
6. 本次未使用真實夸克帳號登入，也未下載受版權保護內容；登入與大型檔案續傳僅能由使用者在合法授權前提下做整合測試。

## v2.3.1 繁體中文版整合審查（2026-10-29）

整合上游 v2.3.1（含其後的 `f9a6c31`）時，針對上游改動重新檢視了本分支既有的安全強化。

### 保留並確認仍有效

- `SecretProtector`：DPAPI 加密失敗仍會擲出 `CryptographicException`，不降級為明文。
- `ShellLaunch.OpenUrl`：仍只接受 HTTP／HTTPS，並拒絕含 user-info 的 URL。
- `AccountStore`：仍使用含 SHA-256 前 12 碼的檔名與 `AtomicFile` 原子寫入。
- `Settings`、`HistoryStore`：上游改回「刪除舊檔再搬移」的寫法，已重新套用 `AtomicFile`（同目錄暫存、`Flush(true)`、`File.Replace`、保留 `.bak`），讀取主檔失敗時改讀備份。

### 新發現並修正：OpenSSL 登入通道未驗證伺服器憑證（高）

上游以 P/Invoke 直接呼叫內建 OpenSSL 3.5.7 取代 CPython，但 `OpenSslTls` 以 `SSL_VERIFY_NONE` 連線，Cookie 與 `service_ticket` 會送往未經驗證的對象，攻擊者若能攔截連線即可取得登入資料。本分支原有的 Python helper 使用 `ssl.create_default_context()`，會驗證憑證，因此照單全收上游會是安全性倒退。

修正方式：握手完成後、**送出任何請求之前**執行 `VerifyServerCertificate`：

1. 以 OpenSSL `X509_check_host` 比對憑證的 SAN／CN 與目標主機名稱。
2. 將伺服器憑證轉為 DER，交給 .NET `X509Chain` 以 Windows 憑證庫驗證到受信任的根憑證，並要求 serverAuth 用途；伺服器送來的中繼憑證僅作為候選。
3. 任一步驟失敗即擲出例外並中斷，不送出 Cookie。

為了保持上游設計的 TLS ClientHello 特徵（用於通過 `pan.quark.cn` 的前置過濾），OpenSSL 的 ClientHello 設定未變動，驗證完全發生在握手之後。

不做線上撤銷查詢（`X509RevocationMode.NoCheck`），以避免額外連線與延遲。

### 驗證結果

- `pan.quark.cn`：連線成功（HTTP 200），確認未破壞原本能通過前置過濾的行為。
- 自簽憑證（`self-signed.badssl.com`）：拒絕，`UntrustedRoot`。
- 過期憑證（`expired.badssl.com`）：拒絕，`NotTimeValid`。
- 不受信任的根（`untrusted-root.badssl.com`）：拒絕，`UntrustedRoot`。
- 主機名稱不符（`wrong.host.badssl.com`）：拒絕。
- 以 IP 位址連線 `pan.quark.cn`：拒絕（憑證與主機名稱不符）。

### 因上游改動而失效或變更的項目

- 「Cookie／ticket 僅經 stdin 傳給 Python helper」：Python helper 已被上游移除，改由行程內呼叫，不再有子程序命令列暴露問題；此項由上述 TLS 驗證取代。
- 內建 CPython 已移除，供應鏈上少了一整組 Python 執行環境與標準庫。OpenSSL DLL 與 VC++ 執行階段 DLL 仍為固化的二進位檔，未經 Authenticode 簽章，風險同前。

### 新增功能的審查

- **檢查更新**：只對 `api.github.com` 發出唯讀請求，來源已改為本分支（`den13501/gezi-quark-downloader`），不再指向上游簡體版。不會自動下載、覆蓋或重新啟動；「前往下載」透過已限制 scheme 的 `OpenUrl` 開啟瀏覽器。請求遵循「跟隨系統代理」設定（預設直連）。
- **版本比較**：解析器只接受純數字版本與 `-zh-Hant.N` 後綴，其他後綴一律視為無法解析，避免誤報；修訂號納入比較，使繁中版修正版也能被通知。

### 尚存風險與限制（新增）

1. 本次未使用真實夸克帳號登入，也未實測大型檔案下載；上游宣稱的下載引擎修正僅經建置與啟動驗證。
2. 憑證驗證依賴 Windows 根憑證庫；若使用者環境的根憑證庫被竄改，驗證也會受影響。
3. 部分來自 `GeZi.Core` 的錯誤訊息仍為簡體字，屬於後續在地化盤點範圍，不影響安全性。

## 防毒軟體偵測事件記錄（2026-10-29）

v2.3.1-zh-Hant.1 發布當天，有使用者回報 Windows Defender 在下載時封鎖了發布包。以下僅記錄已觀察到的事實與已做的比對，**結論尚未確定**。

### 觀察到的事實

- **Microsoft Defender**：偵測名稱 `Trojan:Script/Wacatac.H!ml`，被標記對象為 `GeZi-v2.3.1-zh-Hant.1-win64.zip`，動作為「已移除」，時間為 2026-10-29 11:35（使用者本機時間）。名稱結尾 `!ml` 一般代表機器學習／雲端啟發式判定，而非已知惡意程式的特徵碼比對。
- **VirusTotal**：發布包 ZIP（SHA-256 `cc841b5419e7578fa175406f6edf171e643964fd404c9fe75377de9ec317ec4d`）為 13／68 家標記，該雜湊於 2026-10-29 03:05 UTC 首次提交。標記名稱皆為泛用類型（如 `Gen:Variant.Yogi.93433`、`Win32:MalwareX-gen [Misc]`、`TR/W32.Agent`）。多家廠商共用同一引擎，實際獨立判定數少於 13。ZIP 內 10 個檔案逐一查詢，僅 `GeZi.exe`（SHA-256 `56c973dd202182bc03e3b4bc7092b73e27bf1af60b609e286cb72771f4e04eca`）被標記。
- **沙箱行為報告**（VirusTotal 上的 CAPE Sandbox、Zenbox）：Detections 與 IDS Rules 皆為 NOT FOUND；Mitre 簽章最高為 Medium；Sigma 規則有 3 條 Medium：`Rundll32 Spawned Via Explorer.EXE`、`Unsigned DLL Loaded by Windows Utility`、`New Root or CA or AuthRoot Certificate to Store`。網路活動僅 1 筆 HTTP、1 筆 DNS、1 個 IP。
- **完整性**：本機發布包 ZIP 的 SHA-256 與 GitHub Release 附件的 digest 一致；ZIP 內 10 個檔案與 VirusTotal Relations 列出的 10 個雜湊一一對應，沒有多出或缺少的檔案。ZIP 內不含任何腳本檔（`.ps1`、`.js`、`.vbs`、`.bat`），與偵測名稱的 `Script` 前綴不符。
- **簽章**：`GeZi.exe`、`GeZi.Core.dll`、`zxing.dll` 與兩個 OpenSSL DLL 皆未經 Authenticode 簽章；`vcruntime140.dll`、`vcruntime140_1.dll` 為有效的 Microsoft 簽章。
- **處理**：已於 2026-10-29 向 Microsoft 提交誤判申訴（類別：Incorrectly detected as malware），結果待定。

### 原始碼比對（關鍵字搜尋，非完整審查）

- 未發現處理序注入相關呼叫（`VirtualAllocEx`、`WriteProcessMemory`、`CreateRemoteThread`、`SetWindowsHookEx`）、`Assembly.Load`，也未發現修改 Defender 設定或排除清單的程式碼。
- `app.manifest` 要求層級為 `asInvoker`，不要求系統管理員權限。
- 原始碼中的登錄檔存取只有讀取：`PlayerLocator` 讀取 `LocalMachine` 以尋找 VLC，`ThemeManager` 讀取 `CurrentUser` 以判斷主題。未找到寫入登錄檔或註冊開機自動啟動的程式碼。
- `ShellLaunch.OpenUrl` 先以 `ShellExecute` 開啟網址，**僅在失敗時**才以 `rundll32.exe url.dll,FileProtocolHandler` 作為備援。推測這與沙箱的 `Rundll32 Spawned Via Explorer.EXE` 規則有關，但尚未驗證。
- `OpenSslTls.VerifyServerCertificate` 以 `X509Chain` 驗證憑證鏈，原始碼中沒有任何新增根憑證到系統憑證庫的呼叫。`New Root or CA or AuthRoot Certificate to Store` 的成因尚未查明。
- `GeZi.exe` 的型別與成員名稱可讀，建置檔中也沒有混淆工具。

### 已知限制與未解事項

1. 本節的原始碼比對是關鍵字搜尋加局部閱讀，**不等同完整審查**，也不能保證不存在未被搜尋到的行為。
2. 沙箱標籤 `calls-wmi`、`checks-network-adapters`、`detect-debug-environment`、`long-sleeps`、`obfuscated`，以及 Process Injection、Process Discovery 等項目，在原始碼中找不到對應的呼叫，成因尚未查明（可能與 .NET／WPF 執行環境或沙箱判定方式有關，目前沒有證據確認）。
3. `Unsigned DLL Loaded by Windows Utility` 所指的 DLL 與載入程序尚未確認。
4. Microsoft 及其他廠商的申訴結果尚未出爐，**不得將此事件記為「已確認誤報」**。
5. 在取得簽章或累積下載信譽前，新發布且未簽章的執行檔仍可能再次被啟發式規則攔截。

## v2.4.4 繁體中文版整合審查（2026-11-25）

整合上游 `v2.4.4`（含五層架構重構、四網盤支援與 `AGPL-3.0` 授權轉換）時，逐項檢視上游安全改動、新模組風險與本分支既有的安全強化。

### 上游已內建並經確認有效的安全機制

- **`OpenSslTls` 與 `OpenSslChunkTransport`**：上游已將原本的 `SSL_VERIFY_NONE` 改為 `SSL_VERIFY_PEER` + `SSL_set1_host(ssl, host)` + `SSL_get_verify_result(ssl) == X509_V_OK`，從 Windows 憑證庫（`LocalMachine`／`CurrentUser` 的 `Root` 與 `CertificateAuthority`）匯出 `cacert.pem` 供 OpenSSL 驗證，且明確註記絕不降級為 `SSL_VERIFY_NONE`；`Send`、`DownloadTo` 與 `OpenChunk` 均統一經由 `OpenTls` 握手驗證。
- **`SecretProtector`**：上游改採 `CurrentUser` DPAPI 搭配獨立金鑰檔 `%LOCALAPPDATA%\GeZi\secret.key`（32 位元組隨機數，透過 `FileSecurity` 將 ACL 收緊至目前使用者，並保留舊版內建熵作為解密相容退路）；加密失敗時擲出 `SecretProtectionException`，維持 fail-closed 不降級為明文。
- **`AbstractDownloadService`**：已將原本會覆寫全域 `ServicePointManager.ServerCertificateValidationCallback` 的行為改為受 `Options.ApplyGlobalServicePointSettings`（預設 `false`）保護，避免放行過期或自簽憑證。
- **`LogRedactor`**：於日誌寫盤前遮罩簽章查詢參數（`Signature`、`sign`、`auth_key`、`__puus` 等）、授權標頭與 JWT。
- **`AccountStore`**：依網盤分資料夾隔離（`accounts/quark|uc|aliyun|xunlei/`），並以穩定裝置識別／長效欄位計算帳號指紋避免重複建檔或覆蓋。

### 重新套用本分支的安全強化與差異維護

- **`ShellLaunch.OpenUrl`**：上游仍未限制 URI scheme；已重新套用白名單驗證，僅允許絕對 `http://` / `https://` 網址且拒絕含 `UserInfo`（帳密片段）的 URL。
- **`.bak` 備份與損毀自動復原**：上游在 `Settings`、`HistoryStore`、`FavoriteStore`、`AdvisorStore` 與 `AccountStore` 雖改用唯一暫存檔 + `Flush(true)` + `File.Replace`，但備份參數均傳 `null`。本分支重新在 `AtomicFile`、`Settings`、`HistoryStore`、`FavoriteStore` 與 `AccountStore` 保留 `.bak` 備份，並於主檔讀取失敗時自動嘗試從 `.bak` 載入復原（`AccountStore.Remove` 亦同步清理 `.bak`）。
- **檢查更新（`GitHubReleaseChecker`、`UpdateVersion`、`UpdateService`）**：
  - `RepoOwner` / `RepoName` 指向本分支 `den13501/gezi-quark-downloader`，遵循 `NetworkOptions.ApplyTo(request)`（「跟隨系統代理」設定）。
  - `GitHubReleaseChecker.Parse` 新增 `IsSafeHttpsUrl` 過濾 `html_url` 與 `browser_download_url`（僅接受絕對 `https://` 且不含 `UserInfo`）。
  - `UpdateVersion` 保留第 4 段與 `-zh-Hant.N` 修訂號比較，拒絕 `-beta` 等未知後綴，並新增 `ToDisplayString()` 供 UI 顯示 `v2.4.4-zh-Hant.1`。
- **打包腳本（`tools/package_release.py`）**：支援輸出 `GeZi-v2.4.4-zh-Hant.1-win-x64.zip`、將 SBOM 授權修訂為 `AGPL-3.0-or-later`、隨包納入 `SECURITY-AUDIT.md`，並於 `FORBIDDEN` 檢查額外封鎖 `GeZi.favorites.json`、`GeZi.advisor.json`、`*.bak` 與 `*.broken-*`。

### 新增功能與依賴模組審查摘要

- **WebView2 內嵌登入（`WebLoginWindow`、`XunleiCaptchaFetcher`、`Microsoft.Web.WebView2 1.0.3351.48`）**：
  - 全專案目前唯一 NuGet 依賴（僅隨包分發託管 DLL 與 `WebView2Loader.dll`，不含 Runtime），所有專案皆已固定為 `x64`（`Prefer32Bit=false`）。
  - `WebLoginWindow` 使用隔離的 `userDataFolder`，並停用 DevTools、預設右鍵選單、密碼自動儲存、自動填表與 `AreHostObjectsAllowed`；未自訂憑證忽略邏輯，沿用系統／Edge TLS 驗證。
- **迅雷簡訊登入（`XunleiLoginWindow`）**：電話號碼記錄時經 `MaskMobile` 遮罩（僅保留前三後四碼）。
- **匯出憑證包／診斷包（`CookieExportPack`、`DiagnosticsPack`）**：`CookieExportPack` 由使用者主動觸發匯出敏感憑證 zip；`DiagnosticsPack` 僅收集環境資訊、脫敏設定與已過 `LogRedactor` 的執行記錄。
- **在地化隔離**：`tools/localize_zh_hant.py` 僅套用於 `src/GeZi/` WPF 介面層，刻意排除核心／引擎／網盤層與 `ErrorText.cs`、`XunleiCaptchaFetcher.cs`、持久化資料夾以及 `WebLoginWindow.cs` 內嵌 JS 指令碼。

### 驗證結果（2026-11-25）

- `.NET Framework 4.8` Release 建置（`dotnet build src/GeZi/GeZi.csproj -c Release`、`dotnet build tests/GeZi.SelfTest/GeZi.SelfTest.csproj -c Release`）：**0 錯誤**（`GeZi.csproj` 含 4 筆、其依賴專案 `GeZi.DownloadEngine` 含 1 筆來自上游既有非同步方法的 `CS1998` 警告：`WebLoginWindow.cs:680`、`MainWindow.Browse.cs:713`、`ConcurrentStream.cs:442`；本分支新增與修改的程式碼為 0 警告）。註：本機 `.NET SDK 8.0.425` 不支援 `.slnx` 格式（`MSB4068`），故直接建置兩個入口 `.csproj` 涵蓋全部 6 個專案。
- **`GeZi.SelfTest.exe`**：執行通過，結束代碼 0，輸出 `SELFTEST_OK`（含 DPAPI 加解密、日誌脫敏、下載引擎單元測試、`UpdateAsset` 含 `-zh-Hant.N` 檔名識別與 `UpdateVersion` 解析／比較測試）。
- **`OpenSslTls.Get` 即時 TLS 驗證（OpenSSL 3.5.7）**：
  - `pan.quark.cn`：HTTP 200（連線成功）。
  - `self-signed.badssl.com`：拒絕（`certificate verify failed`）。
  - 以 `pan.quark.cn` IP 位址（`203.119.175.188`）連線：拒絕（`certificate verify failed`）。
  - `untrusted-root.badssl.com`、`wrong.host.badssl.com`：於 TLS 握手階段拒絕（`SSL_get_error=5`）。
  - `expired.badssl.com`：連線至 `104.154.89.105:443` 逾時未回應（未接受連線；因本機網路無法連通該測試主機，未能獨立觀察到 `NotTimeValid` 錯誤碼）。
- **`GitHubReleaseChecker.Parse` 與 `ShellLaunch.OpenUrl` 測試**：驗證惡意 `http://user:pass@...` 與 `javascript:` URL 均被過濾或拒絕回傳 `False`。
- **乾淨發布包與 GUI 煙霧測試**：`GeZi-v2.4.4-zh-Hant.1-win-x64.zip` 內含 18 個白名單檔案 + `SHA256SUMS.txt` + `sbom.json`，無 PDB 或本機設定／Cookie／帳號資料；解壓至臨時目錄後啟動 `GeZi-download.exe` 持續運行 5 秒未崩潰。

### 尚存風險與限制

1. 本次未以真實帳號登入四家網盤，亦未實測大型檔案續傳與邊下邊播；多網盤 API 與新版下載引擎行為以上游實測與 `GeZi.SelfTest` 為準。
2. 發布包內的二進位執行檔與第三方 DLL（`zxing.dll`、OpenSSL DLL、`WebView2Loader.dll` 等）仍未經 Authenticode 簽章（除 Microsoft 簽章的 `vcruntime140*.dll` 與 WebView2 託管組件外）。
3. `GeZi.Core`、`GeZi.Providers`、`GeZi.DownloadEngine` 與 `GeZi.Application` 的錯誤訊息與日誌目前仍為簡體中文。

## v2.4.5 繁體中文版整合審查（2026-12-08）

整合上游 `v2.4.5`（提交 `3fbdc86`，自 `v2.4.4` `3a03237` 以來共 310 個提交）時，針對上游介面重構、HTTP/2 傳輸層預設啟用、加密直鏈快照、零空 `catch` 門禁與本分支安全強化進行覆核。

### 上游安全機制與新模組審查

- **`OpenSslTls`**：維持 `SSL_VERIFY_PEER` + `SSL_set1_host` + `SSL_get_verify_result(ssl) == X509_V_OK` 與 Windows 憑證庫匯出驗證，未見降級為 `SSL_VERIFY_NONE` 的路徑。
- **`SecretProtector`**：維持 `CurrentUser` DPAPI 搭配獨立金鑰檔 `%LOCALAPPDATA%\GeZi\secret.key`（ACL 收緊至目前使用者）與 fail-closed `SecretProtectionException`。
- **`LinkSnapshot`（`v2.4.5` 新增）**：於 `GeZi.Core/Support/LinkSnapshot.cs` 將續傳備援直鏈與請求頭（含 Cookie／Referer／UA／Origin）以 DPAPI（`SecretProtector.Protect`）加密後才隨 `PendingTask.LinkSnapshot` 寫入 `GeZi.state.json`；加密失敗時回傳空字串，不落盤明文憑證。
- **`H2ChunkTransport`（`v2.4.5` 預設啟用）**：使用 `System.Net.Http.WinHttpHandler` 進行 HTTP/2 多工傳輸，沿用 Windows 系統預設 TLS 憑證驗證，未設置 `ServerCertificateCustomValidationCallback` 放行無效憑證。
- **`FileLog`、`LogRedactor` 與 `PackRedactor`**：所有寫入 `GeZi.log` 與診斷包的資料統一收口至 `FileLog.Write`，並經 `LogRedactor`／`PackRedactor` 進行深層脫敏。
- **空 `catch` 與文件門禁**：上游新增 `tools/audit_empty_catch.py`（基線 `0` 處無說明空 `catch`）與 `tools/check_handoff.py`，已納入本分支打包檢查流程。

### 固化的 `lib/net48/*.dll` 供應鏈與簽章檢查（`v2.4.5` 新增）

為支援 .NET Framework 4.8 上的 HTTP/2 ALPN，上游於 `lib/net48/` 新增 5 個固化 DLL。經 PowerShell `Get-AuthenticodeSignature` 與 `Get-FileHash` 實測，**5 個檔案皆具備有效的 Microsoft Authenticode 簽章（`Status=Valid`）**：

| 檔案 | 簽章狀態 | SHA-256 |
|---|---|---|
| `System.Buffers.dll` | `Valid`（Microsoft Windows） | `accccfbe45d9f08ffeed9916e37b33e98c65be012cfff6e7fa7b67210ce1fefb` |
| `System.Memory.dll` | `Valid`（Microsoft Windows） | `bf3fb84664f4097f1a8a9bc71a51dcf8cf1a905d4080a4d290da1730866e856f` |
| `System.Net.Http.WinHttpHandler.dll` | `Valid`（Microsoft Corporation） | `055662f587a076e33c80487b44f9a12c711493fa134fae7a0870269b499c9449` |
| `System.Numerics.Vectors.dll` | `Valid`（Microsoft Corporation） | `1d3ef8698281e7cf7371d1554afef5872b39f96c26da772210a33da041ba1183` |
| `System.Runtime.CompilerServices.Unsafe.dll` | `Valid`（Microsoft Windows Hardware Compatibility Publisher） | `37768488e8ef45729bc7d9a2677633c6450042975bb96516e186da6CB9CD0DCF` |

### 重新套用本分支的安全強化與差異維護

- **`ShellLaunch.OpenUrl`**：保留絕對 `http://` / `https://` 白名單驗證，拒絕含 `UserInfo` 的網址。
- **`.bak` 備份與損毀自動復原**：在 `GeZi.Core.Storage.AtomicFile`、`GeZi.AtomicFile`、`SettingsStore`、`AccountStore`（含 `v2.4.5` 新增的 `UpdateAvatar` 寫入點與重複檔案清理）、`HistoryStore`（保留 `SanitizeShares`／`DecryptSecrets`）與 `FavoriteStore`（保留 `SanitizeItems`）全面保留 `.bak` 備份與損毀自動讀取復原，並於所有防禦性 `catch` 補上理由註解以維持 `0` 空 `catch`。
- **檢查更新與版本（`GitHubReleaseChecker`、`UpdateVersion`、`UpdatePromptWindow`、`AboutWindow`、`MainWindow.Misc`）**：指向 `den13501/gezi-quark-downloader`、遵循 `NetworkOptions.ApplyTo(request)`、以 `IsSafeHttpsUrl` 過濾連結、保留 `-zh-Hant.N` 解析／比較與 UI `ToDisplayString()` 顯示；5 個 `.csproj` 版本升至 `2.4.5.1`。
- **繁中在地化安全防護（`tools/localize_zh_hant.py`、`ErrorText.cs`）**：保護 WebView2 內嵌 JS、`ErrorText.cs`、`GeZi.Core`/`Providers`/`DownloadEngine`/`ShellReveal`/`FileLog` 的簡中比對關鍵字（`/* keep-zh-hans */`）與新 UI 元件（`MainWindow.Tips`、`HorizontalWheelPicker`、`UiSeams` 等）。
- **打包腳本（`tools/package_release.py`）**：整合上游 `H2_DEPENDENCIES`（5 個 H2 DLL）、頂層 `GeZi/` 目錄結構、`bindingRedirect` 檢查、過期產物檢查、zip 清單／時間戳自檢與倉庫健康門禁，同時保留 `-zh-Hant.N` 命名、CycloneDX `AGPL-3.0-or-later` SBOM、隨包附帶 `RELEASE-2.4.5.md` 與 `SECURITY-AUDIT.md`，以及 `FORBIDDEN` 封鎖 `*.bak` 與 `*.broken-*`。

### 驗證結果（2026-12-08）

- **`.NET Framework 4.8` Release 建置**（本機 .NET SDK `8.0.425`）：上游 `Directory.Build.props` 於 Release 啟用 `TreatWarningsAsErrors=true`；上游既有 3 處無 `await` 之 `async` 方法（`ConcurrentStream.cs:525`、`WebLoginWindow.cs:683`、`MainWindow.Browse.cs:740`）在 SDK `8.0.425` 下會觸發 `CS1998`（上游 CI 使用 SDK `11.0.100` 則未觸發）。在不改動引擎與上游 `CS1998` 方法的前提下，以 `-p:NoWarn=1998` 建置 `src/GeZi/GeZi.csproj`（`-t:Rebuild`）與 `tests/GeZi.SelfTest/GeZi.SelfTest.csproj`：**0 錯誤、0 C# 編譯器警告**（僅與上游 CI 相同之 1 筆 MSBuild `MSB3836` `System.Memory` 繫結重導向警告）。
- **`GeZi.SelfTest.exe`**：執行通過，結束代碼 `0`，輸出 **`PASS=1079 / SKIP=0 / FAIL=0`**，末行 `SELFTEST_OK`（含 DPAPI、`LinkSnapshot`、日誌脫敏、HTTP/2 預算、三網盤契約測試與 `-zh-Hant.N` 版本比較測試）。
- **倉庫門禁**：`py tools/audit_empty_catch.py --check` 通過（掃描 245 個檔案，空 `catch` 0 處）；`py tools/check_handoff.py` 通過（11 份文件、79 處路徑引用全數有效）。
- **發布包與 GUI 煙霧測試**：`py tools/package_release.py --from-build --out publish` 通過全部包內檢核，產出 `GeZi-v2.4.5-zh-Hant.1-win-x64.zip`（含 24 個白名單檔案 + `SHA256SUMS.txt` + `sbom.json`，無 `.pdb` 與任何使用者狀態檔）。將壓縮包解壓至獨立臨時目錄後啟動 `GeZi-download.exe` 持續運行 5 秒未崩潰，`GeZi.log` 正常寫入繁中就緒訊息與 `GeZi 2.4.5.1` 啟動記錄。

### 尚存風險與限制

1. 本次未使用真實帳號登入四家網盤，亦未實測大型檔案下載、HTTP/2 實網傳輸、續傳與邊下邊播；多網盤協定與下載引擎行為以上游實測與 `GeZi.SelfTest` 模擬測試為準。
2. 發布包內的二進位主程式與部分第三方 DLL（`zxing.dll`、OpenSSL DLL、`WebView2Loader.dll` 等）仍未經 Authenticode 簽章（除 Microsoft 簽章的 `vcruntime140*.dll`、WebView2 託管 DLL 與新增 5 個 `lib/net48/*.dll` 外）。
3. `GeZi.Core`、`GeZi.Providers`、`GeZi.DownloadEngine` 與 `GeZi.Application` 的內部訊息與部分日誌仍為簡體中文。

## 使用提醒

- 僅從可信來源取得建置包，並核對隨附 SHA-256。
- 不要將 `GeZi.config.xml`、`GeZi.state.json`、`GeZi.favorites.json`、`accounts/` 或匯出的直鏈／憑證檔分享給他人。
- 若要散布修改版，必須遵守 AGPL-3.0 並提供相應完整原始碼（含第 13 條之網路互動條款）。