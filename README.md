# PaperLens 论文精读工作台

PaperLens 是一套可独立运行的 **.NET MAUI Windows 桌面系统**，将本对话中形成的“双时相遥感论文精读与多篇对比分析流程”产品化：导入论文 → 调用可配置的大模型（兼容 OpenAI Chat Completions 接口）→ 按内置模板一 / 模板二 / 自定义提示词完成单篇精读 → 对多篇单篇结果做跨论文对比 → 管理任务与历史结果，并导出 Markdown / Word / PDF。

- 版本：1.0.0（win-x64，自包含发布）
- 源码根目录：`E:\PyNumpyLearning\PaperLens`
- 可直接运行：`dist\PaperLens.exe`
- 离线演示：无需密钥，选择“离线演示（Mock · 无需密钥）”即可完整体验导入、分析、对比、任务与导出全流程

---

## 1. 功能模块一览

| # | 模块 | 主要能力 | 主要实现 |
|---|---|---|---|
| 1 | 模型配置 | API 地址、密钥、模型名称、温度、最大 Tokens、超时、单次输入上限；预设 OpenAI / DeepSeek / 阿里云百炼（通义千问兼容模式）/ 智谱 GLM（兼容模式）/ 自定义 / Mock；连接测试；保存与持久化；清除已保存密钥；恢复默认 | `ModelConfigView.cs`、`ConfigService.cs`、`LlmClient.cs` |
| 2 | 论文导入与解析 | 多选导入 `.pdf` / `.docx` / `.txt` / `.md` / `.markdown`；提取标题、作者、年份、DOI、arXiv、摘要、章节结构、正文与字数/字符数；保存原文副本；论文库列表、查看章节、定位原文件、删除 | `LibraryView.cs`、`PaperParsing.cs`、`PaperLibraryService.cs` |
| 3 | 单篇分析 | 选择论文与模板；**模板一**（数据集与基准、基础模型及改进方式、已知技术原理与实现、真实性验证、消融实验对照表、局限性与未来方向等 9 节）；**模板二**（在模板一基础上增加 Mermaid 模型架构图、各阶段输入输出与特征变化表，共 11 节）；**自定义提示词**；可为内置模板叠加补充要求；长论文自动分块 map-reduce；调用论文阅读技能 | `SingleAnalysisView.cs`、`AnalysisService.cs`、`TemplateService.cs`、`PromptComposer.cs` |
| 4 | 多篇对比 | 从单篇分析结果中勾选 2–10 份，复用本对话对比分析方法（统一口径 → 输入数据流 → 方法与训练 → 数据与基准 → 证据质量 → 共识与争议 → 结论与限制）；输出 9 节对比报告，保留关键差异表与原文依据索引；可附加对比要求 | `CompareView.cs`、`AnalysisService.CompareResultsAsync`、`Resources/Templates/compare.md` |
| 5 | 任务管理 | 后台串行执行队列；实时进度（百分比 + 阶段说明）、状态（排队中/执行中/已完成/失败/已取消）、错误信息；失败或已取消任务重试；排队中或执行中任务取消；重启后恢复中断任务；`tasks.json` 持久化与损坏备份 | `TasksView.cs`、`TaskService.cs` |
| 6 | 结果管理 | 历史记录列表与详情查看（内置 HTML 预览）；删除；导出 Markdown、Word（.docx）、PDF；默认导出到数据目录 `exports\`，重名自动追加序号不覆盖；打开导出目录或文件 | `ResultsView.cs`、`ResultService.cs`、`DocumentExport.cs`、`DocxExporter.cs` |
| 7 | 界面与技能扩展 | 侧边栏 7 个视图 + 底部状态栏；技能中心扫描内置技能、数据目录技能、额外目录技能与本机已安装技能（`~/.workbuddy-ai/skills`、`~/.codebuddy/skills`）；支持停用/启用、重新扫描、查看提示词；技能分 prompt（提示词注入）与 process（外部进程 JSON stdin/stdout）两种模式，单个技能失败仅记“未生效”不阻断主流程 | `MainPage.cs`、`SettingsView.cs`、`SkillService.cs`、`builtin-skills/*` |

---

## 2. 技术方案概览

### 2.1 分层结构

```text
┌──────────────────────────── PaperLens.App（.NET MAUI · WinUI 3）────────────────────────────┐
│ MainPage（导航 / 状态栏）  Views ×7：ModelConfig / Library / SingleAnalysis / Compare         │
│                                  Tasks / Results / Settings                                │
│ AppServices（手工依赖注入容器，单例生命周期）   Ui.cs（统一控件样式）   BaseView / IAppHost     │
└───────────────────────────────────────────┬───────────────────────────────────────────────┘
                                            │ 仅通过服务接口调用
┌──────────────────────────── PaperLens.Core（net8.0 类库，无 UI 依赖）─────────────────────────┐
│ ConfigService(DPAPI)  TemplateService  PaperParsing + PaperLibraryService  SkillService      │
│ LlmClient(OpenAI 兼容 + 重试)  PromptComposer  MarkdownProcessing  MockResponder            │
│ AnalysisService(单篇/对比编排)  TaskService(队列/持久化/恢复)  ResultService                   │
│ ExportService + DocumentComposer + DocxExporter(纯 OpenXML) + HtmlDocumentBuilder + PdfExporter│
│ AppPaths / FileLog                                                                         │
└───────────────────────────────────────────┬───────────────────────────────────────────────┘
                                            ▼
                     数据目录（默认 %LOCALAPPDATA%\PaperLens，可重定向）
     config.json  papers/  results/  tasks.json  exports/  skills/  builtin-skills/  templates/  logs/
```

- **界面层**：MAUI 8 + WinUI 3，非打包（`WindowsPackageType=None`）、Windows App SDK 自包含，代码式构建视图（不使用 XAML 页面），单窗口 1340×880（最小 1120×720）。
- **核心层**：纯 .NET 8 类库 `PaperLens.Core`，可被冒烟测试直接引用；所有耗时操作 `async`，分析任务在后台线程串行执行，UI 通过 `IDispatcher` 回到主线程刷新。
- **LLM 接入**：`POST {BaseUrl}/chat/completions`（OpenAI 兼容，非流式）。`mock://` 前缀走内置 `MockResponder`，按任务类型/模板/阶段生成结构化演示文本，不访问网络。对 408/429/5xx/网络异常按 `1.5s × 2ⁿ` 退避重试；对 400 且提示 `temperature` / `max_tokens` 不兼容的服务自动降级重发；错误统一翻译为中文提示。
- **单篇分析流程**：加载运行期配置 → 校验模型可用 → 读取论文 → 解析模板与补充要求 → （可选）执行匹配的论文阅读技能 → 正文未超过 `maxInputChars` 则单次调用；否则按章节切块（不超过 `maxChunks`）逐块抽取证据笔记，再 reduce 归并 → 清理外围代码围栏 → 保存结果记录（耗时、模型、Token、技能使用情况）。
- **多篇对比流程**：仅接受 2–10 份单篇结果 → 组装对比提示词（内置 9 节对比方法 + 各单篇结果）→ （可选）执行匹配的 `compare` 技能 → 单次调用模型 → 保存对比结果并记录 `SourceResultIds`。
- **持久化**：全部为数据目录下的 JSON 与文件；写入采用“临时文件 + 原子替换”；标识符必须为 32 位小写十六进制，杜绝路径穿越；外部输入拼接文件名前做非法字符清洗和长度截断。
- **安全**：API 密钥不硬编码、不明文落盘；通过 Windows DPAPI（CurrentUser）加密保存到 `apiKeyProtected`；界面密钥框留空保存会保留原密钥；日志对 `Bearer` 令牌脱敏。

### 2.2 关键设计取舍

| 议题 | 方案 | 原因 / 边界 |
|---|---|---|
| 模型接口 | 仅 OpenAI 兼容 Chat Completions | 覆盖主流国内外服务与本地网关；不实现各家私有协议 |
| Word 导出 | 内置纯 OpenXML 生成器 | 不依赖本机 Office / COM，离线可用；支持标题、段落、列表、引用、表格、代码块、元数据与中文字体 |
| PDF 导出 | 本机 Edge / Chrome 无头打印 | 无需额外 PDF 库；要求本机存在 Edge 或 Chrome（可用 `PAPERLENS_BROWSER` 指定） |
| Mermaid 架构图 | 以 Mermaid 源码输出（Markdown/Word/HTML 预览均为代码块，HTML 中为 `pre.mermaid`） | 不内置 Mermaid.js，不承诺离线渲染图为图片；可在支持 Mermaid 的编辑器或浏览器扩展中渲染 |
| 技能执行 | 串行调用，单个失败只记警告 | 技能是增强项而非关键路径，不因外部脚本/Python 缺失阻断分析 |
| 任务执行 | 单后台 worker 串行 | 控制并发与 API 限流风险，任务状态简单可恢复 |

---

## 3. 目录结构

```text
E:\PyNumpyLearning\PaperLens
├─ README.md                        本文件
├─ .gitignore                       忽略构建产物、本地数据目录、config.json 等
├─ config/
│  ├─ config.example.json           config.json 结构示例（Mock 默认值，无密钥）
│  └─ README.md                     配置字段、预设服务、环境变量、损坏恢复说明
├─ docs/
│  ├─ 系统功能模块与技术方案.md
│  ├─ 源码结构说明.md
│  ├─ 依赖清单.md
│  ├─ 运行与打包.md
│  ├─ Skills扩展指南.md
│  └─ 论文对比分析方法说明.md
├─ examples/skills/citation-check/  process 模式示例技能（skill.json + SKILL.md + check_citations.py）
├─ scripts/
│  ├─ publish.ps1                   可复现发布脚本 → dist\PaperLens.exe
│  └─ smoke-test.ps1                构建并运行核心冒烟测试
├─ src/
│  ├─ PaperLens.Core/               核心业务库（模型、服务、内嵌模板与技能）
│  └─ PaperLens.App/                .NET MAUI Windows 应用（视图、容器、资源、清单）
├─ tools/PaperLens.SmokeTest/       控制台冒烟测试（207 项断言）
└─ dist/                            发布产物（PaperLens.exe 及 540 个依赖文件，约 221 MB）
```

各源文件职责详见 `docs/源码结构说明.md`。

---

## 4. 运行方式

### 4.1 环境要求（运行 `dist\PaperLens.exe`）

| 要求 | 说明 |
|---|---|
| 操作系统 | Windows 10 1809（10.0.17763）及以上，x64 |
| 运行时 | **无需安装 .NET 或 Windows App SDK**（发布包自包含） |
| WebView2 Runtime | 结果详情预览使用 WebView2；Windows 11 已内置，Windows 10 若缺失请安装 Evergreen WebView2 Runtime |
| Edge 或 Chrome | 仅 PDF 导出需要（自动探测，也可用 `PAPERLENS_BROWSER` 指定）；Word / Markdown 导出不受影响 |
| Python 3（可选） | 仅执行 `.py` 外部技能时需要（`python` 在 PATH，或设置 `PAPERLENS_PYTHON`） |

### 4.2 启动

```powershell
# 默认数据目录：%LOCALAPPDATA%\PaperLens
.\dist\PaperLens.exe

# 指定数据目录（便于测试或多套配置隔离）
.\dist\PaperLens.exe --data-dir "D:\PaperLensData"

# 便携模式：在 PaperLens.exe 同级目录放一个空的 portable.flag，数据写入 exe 同级 data\
New-Item -ItemType File -Path .\dist\portable.flag
```

数据目录解析优先级：`--data-dir <目录>` / `--data-dir=<目录>` ＞ 环境变量 `PAPERLENS_DATA_DIR` ＞ exe 同级存在 `portable.flag` 时使用 `<exe目录>\data` ＞ `%LOCALAPPDATA%\PaperLens`。

### 4.3 首次使用（离线演示，约 3 分钟）

1. **模型配置**：预设选择“离线演示（Mock · 无需密钥）”，点击“保存配置”，再点“测试连接”，应提示连接成功（Mock 演示模式）。
2. **论文导入**：切换到“论文库”，点击“导入论文”，选择一个或多个 `.pdf/.docx/.txt/.md` 文件；导入完成后可查看识别出的标题、作者、年份、DOI/arXiv、摘要、章节结构与原文备注。
3. **单篇分析**：切换到“单篇分析”，选择论文与模板（建议先试“模板二 · 深度精读 + 架构重绘”），可在“补充要求/自定义提示词”中填写额外关注点；点击“开始分析”后自动跳转到“任务中心”查看进度。
4. **查看与导出**：“任务中心”中成功的任务点击“查看结果”进入“结果管理”，右侧预览正文；点击“导出 Markdown / 导出 Word / 导出 PDF”即可导出到数据目录 `exports\`，并显示导出路径，可点击“打开导出目录”/“打开导出文件”。
5. **多篇对比**：先完成至少 2 篇单篇分析，再进入“多篇对比”，左侧勾选 2–10 份单篇结果，右侧可填写补充要求，点击“开始对比”；完成后在“结果管理”查看 9 节对比报告。
6. **技能设置**：进入“系统设置”，可查看当前识别到的技能（3 个内置 + 本机已安装的 `arxiv-reader` 等）、启停技能、添加额外技能目录、调整分析选项。

### 4.4 接入真实模型

在“模型配置”中选择预设或“自定义”，填写 API 地址、密钥与模型名称，点击“保存配置”后再“测试连接”。密钥保存后经 DPAPI 加密写入数据目录 `config.json`；也可不保存密钥，改用环境变量 `PAPERLENS_API_KEY`（同时支持 `PAPERLENS_BASE_URL` 作为地址兜底）。可用服务与字段说明见 `config/README.md`。

---

## 5. 数据目录与持久化

```text
<数据目录>\
├─ config.json            模型/分析/技能配置；API 密钥为 DPAPI 密文（apiKeyProtected）
├─ tasks.json             任务队列快照（schemaVersion + tasks[]）
├─ papers\<id>\           paper.json（解析结果与全文）+ 原始论文副本
├─ results\<id>\          meta.json（模型、耗时、Tokens、技能、来源结果等）+ content.md（分析正文）
├─ exports\               默认导出目录（Markdown / docx / pdf）
├─ skills\                用户技能（与内置技能同 Id 时覆盖内置）
├─ builtin-skills\        由内嵌资源释放的内置技能副本（只读参考，可复制后修改）
├─ templates\             默认模板文件（template1.md / template2.md / compare.md），同名文件可覆盖内嵌模板
└─ logs\app-yyyyMMdd.log  运行日志（自动对 Bearer 令牌脱敏）
```

| 异常场景 | 处理策略 |
|---|---|
| `config.json` 损坏 | 备份为 `config.json.corrupt-yyyyMMddHHmmss`，回退默认配置并记录日志 |
| `config.json` 中密钥密文无法解密（如换了 Windows 账户） | 忽略密钥并提示重新填写，不影响其他配置 |
| `tasks.json` 损坏 | 备份为 `tasks.json.corrupt-yyyyMMddHHmmss` 并忽略损坏队列 |
| 上次退出时有“运行中”任务 | 重启后恢复为“失败（已中断）”，步骤标注“被中断”，可点击“重试” |
| 论文解析失败（损坏、加密、纯扫描件等） | 抛出中文 `PaperImportException`，不写入论文库 |
| 模型请求失败 | 中文错误提示（401 认证失败、429 限流并给出建议等待秒数、404/422/5xx 等），任务标记失败并保留错误信息，可重试 |
| 外部技能失败/超时/输出为空 | 仅记录“未生效：技能名（原因）”，分析继续执行 |
| 导出失败（路径不可写、浏览器缺失等） | 抛出中文 `ExportException`，界面提示原因，不影响已有结果 |

---

## 6. 配置示例

见 `config/config.example.json`（字段说明见 `config/README.md`）：

```json
{
  "schemaVersion": 1,
  "model": {
    "presetId": "mock",
    "baseUrl": "mock://demo",
    "model": "mock-analyst",
    "apiKeyProtected": "",
    "temperature": 0.2,
    "maxTokens": 4096,
    "timeoutSeconds": 180,
    "maxInputChars": 48000
  },
  "analysis": { "useSkills": true, "maxChunks": 8, "retryCount": 2 },
  "skills": { "enableInstalledSkills": true, "disabledSkillIds": [], "extraRoots": [] }
}
```

**不要手工填写 `apiKeyProtected`**；该字段只由应用在保存配置时写入 DPAPI 密文。

---

## 7. 技能（Skills）扩展机制

- **扫描来源与优先级**：`builtin`（内嵌 3 个，优先级 10/20/30）→ `user-data`（数据目录 `skills\`，可覆盖内置）→ `extra`（`skills.extraRoots` 自定义目录）→ `installed`（本机 `~/.workbuddy-ai/skills`、`~/.codebuddy/skills`，受 `enableInstalledSkills` 开关控制，不覆盖已有同 Id 技能）。
- **选中条件**：`enabled = true`、判定为论文阅读技能（`paperReading: true` 或名称/描述/标签命中论文关键词）、且 `appliesTo` 匹配当前任务；按 `priority` 升序、来源顺序、名称排序依次执行。
- **两种模式**：`prompt` 把 `SKILL.md`（或 `skill.json` 的 `prompt` 字段）正文注入系统提示词；`process` 以子进程运行外部命令，经 stdin 传入任务 JSON、从 stdout（或 `outputFile`）读取 Markdown 输出。支持 `.py` / `.ps1` / `.cmd` / `.bat` / 可执行文件，并按需通过 `passLlmEnv` 注入 `LLM_API_KEY` / `LLM_BASE_URL` / `LLM_MODEL`。
- 内置技能：`builtin.benchmark-focus`（数据集与基准对齐核查）、`builtin.evidence-audit`（实证核验与开源审查）、`builtin.architecture-mapper`（架构图与张量流重绘，仅模板二）。
- 完整字段、`appliesTo` 规则、stdin/stdout 协议与可运行示例见 `docs/Skills扩展指南.md` 与 `examples/skills/citation-check/`。

---

## 8. 导出说明

| 格式 | 行为 |
|---|---|
| Markdown | 输出 `# 标题`、`> **元信息**：…`、`> **注意**：…`、`---` 与正文；保留 Mermaid 代码块 |
| Word（.docx） | 纯 OpenXML 生成；含标题、元信息表、注意提示、标题层级、段落、列表、引用、表格（`<w:tbl>`）、代码块、中文字体 Microsoft YaHei；Mermaid 块前附说明段“模型架构图（Mermaid 源码；可在支持 Mermaid 的 Markdown 编辑器中渲染）”；写入 `core.xml` 标题 |
| PDF | 由内置 HTML 打印样式通过本机 Edge / Chrome 无头打印生成（A4、页码样式、中文字体） |

- 未指定路径时导出到 `<数据目录>\exports\{安全化标题}_{yyyyMMdd_HHmmss}.{md|docx|pdf}`，重名自动追加 `_2`、`_3`…，不覆盖已有文件。
- Mock 模式结果的元信息与导出文件中会明确标注“离线演示（Mock）”。

---

## 9. 异常处理、日志与安全

- 日志位于 `<数据目录>\logs\app-yyyyMMdd.log`，记录启动/退出、配置读写、导入、技能执行、模型调用耗时与错误、任务状态变化与导出结果；`Bearer` 令牌自动脱敏为 `Bearer ***`。
- 所有面向用户的错误信息为中文，包含可操作原因（例如“未找到 Microsoft Edge 或 Google Chrome，无法生成 PDF……”“尚未配置 API 密钥……”）。
- 密钥仅存在于内存、DPAPI 密文与用户自行设置的环境变量中；仓库内不含任何真实密钥或密钥占位以外的凭据；`.gitignore` 排除了 `config.json`、`data/`、`dist/`、日志与导出产物。

---

## 10. 已验证结果与已知限制

已验证（本机 Windows，.NET SDK 8.0.428 + `maui-windows` 8.0.100 工作负载）：

| 项目 | 结果 |
|---|---|
| 核心冒烟测试 `scripts\smoke-test.ps1` | **207 项通过，0 失败，0 跳过**（配置/DPAPI、模板、TXT/MD/DOCX/PDF 解析、论文库 CRUD、技能扫描与 prompt/process 调用、单篇模板一/二/自定义/叠加/分块/关闭技能、多篇对比、结果库、回环 HTTP 模拟的 LLM 客户端成功与各类错误重试分支、任务入队/进度/失败/重试/取消/重启恢复、Markdown/Word/PDF 导出与重名保护） |
| 应用构建 | Debug 与 Release 构建成功（0 警告 0 错误） |
| 应用发布 `scripts\publish.ps1` | 成功生成 `dist\PaperLens.exe`（272,896 字节），共 541 个文件，约 221 MB |
| 发布版启动实测 | `dist\PaperLens.exe --data-dir …` 启动成功，进程响应，主窗口标题为“PaperLens 论文精读工作台”，数据目录（config 以外全部子目录与模板/内置技能/日志）自动初始化；关闭窗口时日志记录“应用窗口关闭，正在停止后台任务…”。受当前自动化环境限制（前台被其他窗口占据、窗口在无人值守下被外部关闭），**未完成逐页 UI 交互截图核验**，界面交互路径以代码审查与核心层测试为准 |

已知限制与注意事项：

1. **纯扫描版 PDF** 无文本层，解析会给出中文提示，需先 OCR；加密 PDF 需先解除密码。
2. **DOCX 无固定页数**，解析记录中页数为 0，属预期行为；PDF 页数由解析器统计。
3. **Mermaid 架构图** 以源码形式输出与保存，不内置 Mermaid 渲染引擎；在支持 Mermaid 的 Markdown 编辑器、浏览器扩展或后续接入的渲染服务中可转成图形。
4. **PDF 导出** 依赖本机 Edge/Chrome；无浏览器时请使用 Markdown/Word 导出，或设置 `PAPERLENS_BROWSER`。
5. **离线演示（Mock）** 仅用于验证流程，不产生真实模型分析结论；结果中已标注“离线演示（Mock）”。
6. 仅支持 Windows x64；不支持 macOS/Linux 或 ARM64（需在对应 RID 下自行发布）。
7. 长论文分块采用“逐块证据抽取 + 归并”，块数受 `maxChunks` 限制；超长论文可能截断，应在结果元信息的输入字符数与块数中留意。
8. 任务队列为单 worker 串行，长时间分析会依次排队执行。

---

## 11. 可复现的打包步骤

完整说明与前置条件见 `docs/运行与打包.md`，以下为最小步骤（PowerShell）：

```powershell
# 前置：.NET 8 SDK（8.0.x）已安装并在 PATH 中
dotnet --version
dotnet workload install maui-windows

cd E:\PyNumpyLearning\PaperLens

# 方式一：脚本发布（推荐；加 -Clean 可在发布前清空输出目录）
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\publish.ps1

# 方式二：等价的原始命令
dotnet publish src\PaperLens.App\PaperLens.App.csproj `
  -c Release -f net8.0-windows10.0.19041.0 -r win-x64 `
  --self-contained true -p:WindowsPackageType=None -p:WindowsAppSDKSelfContained=true `
  -o dist

# 验证
.\dist\PaperLens.exe --data-dir "$env:TEMP\PaperLens-verify"
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\smoke-test.ps1
```

发布产物 `dist\` 可直接整体拷贝到其他 Windows 10 1809+ x64 机器运行（需自备 WebView2 Runtime 与用于 PDF 导出的 Edge/Chrome）。

---

## 12. 文档索引

| 文档 | 内容 |
|---|---|
| `docs/系统功能模块与技术方案.md` | 7 大功能模块逐项说明、总体架构、数据流、持久化格式、异常处理设计 |
| `docs/源码结构说明.md` | 每个源码文件/资源文件的职责与关键类型 |
| `docs/依赖清单.md` | .NET SDK、工作负载、NuGet 包、运行时依赖与可选工具 |
| `docs/运行与打包.md` | 运行模式、环境变量、打包与验证步骤、可复现性说明 |
| `docs/Skills扩展指南.md` | 技能发现与选择规则、`skill.json` 字段、prompt/process 协议、示例 |
| `docs/论文对比分析方法说明.md` | 内置对比模板的 9 节方法、证据等级与可比性审查口径 |
