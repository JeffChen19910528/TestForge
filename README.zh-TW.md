# TestForge

[English](README.md) · **繁體中文**

以離線為優先的本機平台：自動找出、執行、分析並彙整你各個專案的自動化測試，
並用本機管線完成建置、封裝與部署。不需要雲端服務、帳號，也沒有任何遙測。
網頁介面與命令列是同一個執行檔；介面提供繁體中文與英文。

![繁體中文介面](docs/screenshots/zh-tw.png)

## 支援範圍

| 領域 | 支援內容 |
| --- | --- |
| .NET | xUnit、NUnit、MSTest（`dotnet test`、TRX），行、分支與類別覆蓋率 |
| Python | pytest、unittest、Coverage.py（含類別覆蓋率） |
| JavaScript / TypeScript | Vitest、Jest（含覆蓋率）、既有的 Playwright Test 套件 |
| API | HTTP/REST 套件（斷言與 JSON schema）、匯入 Postman、以 OpenAPI 作為起點 |
| 瀏覽器 | 儲存的 Playwright 工作流程（Chromium；可選 Firefox、WebKit） |
| 訊息佇列 | RabbitMQ、Redis Streams、Kafka 的發佈／接收測試 |
| 模擬環境 | HTTP mock 相依服務；可拋棄的 SQLite、PostgreSQL、SQL Server 資料庫（後兩者需要 Docker） |
| CI/CD | YAML 管線與圖形化設計器、git／檔案／排程／webhook 觸發、產物管理、本機部署 |
| 分析 | 回歸比較、不穩定測試偵測、失敗分群、品質關卡 |
| 報告 | HTML、JSON、JUnit XML、CSV |
| 平台 | Windows x64 與 Linux x64（[實際驗證範圍](docs/releases/RELEASE_1.1.0_ACCEPTANCE_REPORT.md)） |

只需要安裝專案實際用到的工具。限制請見[已知限制](docs/guides/KNOWN_LIMITATIONS.md)。

## 快速開始

用 `TestForge-Setup-1.1.0.exe` 安裝（[Windows](docs/guides/INSTALLATION.md)、[Linux](docs/guides/LINUX_INSTALLATION.md)），
啟動 **TestForge** 後加入專案資料夾。也可以用命令列：

```
testforge project scan C:\code\my-app
testforge test run my-app --all --trust
testforge serve --open
```

`--trust` 只需要一次：執行測試等於執行該專案的程式碼。請先閱讀 [SECURITY.md](SECURITY.md)。
網頁介面需要權杖：用 `testforge open` 自動登入，或貼上 `testforge token` 的輸出。
語言切換在左側選單上方。

## 從原始碼建置

需要 .NET SDK 10 以上、Node.js 22+；跑測試還需要 Python 3.9+ 與 `pytest`、`coverage`。

```
powershell -ExecutionPolicy Bypass -File scripts\build.ps1      # 自含式程式輸出到 artifacts\publish
powershell -ExecutionPolicy Bypass -File scripts\package.ps1    # 安裝程式與免安裝 zip
bash scripts/linux/package.sh                                   # 在 Linux 上：tar.gz、.deb、AppImage
```

測試方式與所需服務請見[建置與封裝](docs/guides/BUILD_AND_PACKAGE_GUIDE.md)。

## 文件

說明文件目前以英文撰寫。

| | |
| --- | --- |
| 使用 | [使用手冊](docs/guides/USER_GUIDE.md) · [命令列](docs/guides/CLI_GUIDE.md) · [疑難排解](docs/guides/TROUBLESHOOTING.md) |
| 本機 CI/CD | [指南](docs/guides/LOCAL_CICD_GUIDE.md) · [YAML 參考](docs/guides/PIPELINE_YAML_REFERENCE.md) · [設計器](docs/guides/PIPELINE_DESIGNER_GUIDE.md) · [Git](docs/guides/GIT_INTEGRATION.md) · [部署](docs/guides/DEPLOYMENT_GUIDE.md) |
| 測試環境 | [訊息佇列](docs/guides/MESSAGE_QUEUE_ADAPTERS.md) · [資料庫](docs/guides/DATABASE_TEST_ENVIRONMENTS.md) |
| 安全性 | [政策](SECURITY.md) · [本機驗證](docs/guides/SECURITY_AND_LOCAL_AUTH.md) |
| 開發 | [架構](docs/development/ARCHITECTURE.md) · [Adapter](docs/development/ADAPTER_DEVELOPMENT.md) · [資料庫結構](docs/development/DATABASE_SCHEMA.md) · [程式碼簽章](docs/development/CODE_SIGNING.md) |
| 版本 | [變更紀錄](CHANGELOG.md) · [1.1.0 版本說明](docs/releases/RELEASE_1.1.0_NOTES.md) · [1.1.0 驗收報告](docs/releases/RELEASE_1.1.0_ACCEPTANCE_REPORT.md) |
