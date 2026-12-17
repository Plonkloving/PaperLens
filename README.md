# PaperLens 论文精读工作台

PaperLens 是一套可独立运行的 **.NET MAUI Windows 桌面系统**，把“双时相遥感论文精读与多篇对比分析流程”产品化：导入论文 → 调用可配置的大模型（兼容 OpenAI Chat Completions 接口）→ 按 **CCFA-Skills v0.13.0** 改编的默认模板完成单篇精读 / 多篇对比 → 在分析结果上继续追问、评审并设计复现实验 → 用笔记与批注沉淀结论，并通过百度网盘在多设备间同步 → 支持应用内增量更新。

- 版本：**1.1.0**（win-x64，自包含发布；自 `v1.0.0` 起可在应用内增量更新）
- 许可证：MIT（`Copyright (c) 2026 Plonkloving`），第三方归因见 `THIRD_PARTY_NOTICES.md`
- 仓库：<https://github.com/Plonkloving/PaperLens>
- 源码根目录：`E:\PyNumpyLearning\PaperLens`
- 可直接运行：`dist\PaperLens.exe`（同目录附带 `dist\PaperLens.Updater.exe` 供应用内更新使用）
- 离线演示：无需任何密钥，选择“离线演示（Mock · 无需密钥）”即可体验完整流程（含笔记、追问与更新界面）

### v1.1.0 新增能力

| 能力 | 说明 |
|---|---|
| 本地工作区切换 | 可在“设置 → 工作区”把数据目录切换到任意本地目录；写引导文件 `%LOCALAPPDATA%\PaperLens\workspace.json` 后自动重启生效；支持“迁移当前数据（保留旧目录） / 使用已有目录 / 新建空工作区” |
| CCFA-Skills 默认提示词 | 默认模板一（9 节）、模板二（12 节）、对比（9 节）与追问/评审/复现设计 3 套提示词全部来源 `mikubaka88/CCFA-Skills` v0.13.0（MIT），编译为内置资源并在结果中记录所用技能 ID |
| Claude Desktop 风格 | 暖色纸感配色（背景 `#F7F6F2`、强调色 `#C96442`、侧栏 `#EFEDE6`）、衬线标题、圆角卡片与克制的分组导航 |
| 结果追问与复现实验设计 | 在“结果中心”选中任意分析结果即可继续提问（Ask）、批判审读（Critique）或填写约束生成复现实验设计（Repro）；会话持久化在 `chat.json`，复现设计可保存为独立结果或导入为笔记 |
| 笔记与批注 | 内置 Markdown 笔记与批注编辑器（定位锚点：论文/结果、页码、章节路径、原文引句）；支持乐观锁修订冲突检测、从结果导入、软删除墓碑 |
| 百度网盘同步 | 用户自备 AppKey / AppSecretKey 完成 OAuth 授权；首次全量、后续增量；冲突策略 `keepBoth`（默认，远端版本另存冲突副本）或 `latestWins`；失败自动重试退避、令牌自动刷新、离线与状态摘要 |
| 应用内增量更新 | 检查签名清单 `manifest.json`（RSA-PSS-SHA256）→ 优先下载与当前版本匹配的增量包 → 校验 SHA-256 → 独立 `PaperLens.Updater.exe` 关闭主程序后覆盖文件、按 `delete.txt` 删除废弃文件、失败自动回滚 |

---

## 1. 功能模块一览

| # | 模块 | 主要能力 | 主要实现 |
|---|---|---|---|
| 1 | 模型配置 | API 地址、密钥、模型名称、温度、最大 Tokens、超时、单次输入上限；预设 OpenAI / DeepSeek / 阿里云百炼（通义千问兼容模式）/ 智谱 GLM（兼容模式）/ 自定义 / Mock；连接测试；DPAPI 加密保存；清除已保存密钥；恢复默认 | `ModelConfigView.cs`、`ConfigService.cs`、`LlmClient.cs` |
| 2 | 论文库 | 多选导入 `.pdf` / `.docx` / `.txt` / `.md` / `.markdown`；提取标题、作者、年份、DOI、arXiv、摘要、章节结构、正文与字数；保存原文副本；查看章节、定位原文件、删除 | `LibraryView.cs`、`PaperParsing.cs`、`PaperLibraryService.cs` |
| 3 | 单篇分析 | 选择论文与模板：**模板一 · 审读与证据核验（9 节）**；**模板二 · 审读与复现蓝图（12 节，含 Mermaid 架构图、阶段输入输出表、复现实验蓝图）**；**自定义提示词 / 自定义模板**；内置模板下可追加补充要求；长论文按章节分块 map-reduce；可叠加阅读技能 | `SingleAnalysisView.cs`、`AnalysisService.cs`、`TemplateService.cs`、`CcfaPackService.cs`、`PromptComposer.cs` |
| 4 | 多篇对比 | 从单篇结果中勾选 2–10 份，按 CCFA 对比模板输出 9 节对比报告（冻结对比契约、主张—证据对齐、证据可比性矩阵、差异台账、置信度、启示与原文依据索引） | `CompareView.cs`、`AnalysisService.CompareResultsAsync`、`Resources/Templates/compare.md` |
| 5 | 结果中心 | 历史结果列表与 HTML 详情预览；删除；导出 Markdown / Word (.docx) / PDF；选中结果后打开右侧追问面板继续对话 | `ResultsView.cs`、`ResultService.cs`、`DocumentExport.cs`、`DocxExporter.cs` |
| 6 | 结果追问与复现实验 | 三种模式：`追问`（Ask）、`批判审读`（Critique）、`复现实验设计`（Repro，可填写数据集/算力/周期/约束等）；会话按结果保存在 `results/<id>/chat.json`；Repro 回复可“保存为独立结果”或“导入为笔记”；支持停止生成、清空会话（备份后清空） | `ChatPanel.cs`、`FollowUpService.cs`、`Resources/Prompts/*.md` |
| 7 | 笔记与批注 | 新建/编辑/删除 Markdown 笔记；标签（最多 20 个）；从分析结果导入（analysis / repro 笔记）；批注支持原文引句、论文/结果、页码、章节路径等定位锚点；乐观锁修订冲突提示；软删除墓碑 | `NotesView.cs`、`NoteService.cs`、`NoteStore.cs`、`Notes.cs` |
| 8 | 百度网盘同步 | OAuth 授权（授权链接 / 授权码、刷新令牌、清除授权）；全量/增量同步；`keepBoth` / `latestWins` 冲突策略；待同步 outbox 与失败保留；指数退避重试；令牌临期自动刷新、失效自动刷新一次；状态栏/设置页进度与摘要 | `SettingsView.cs`（同步卡片）、`SyncService.cs`、`BaiduAuthService.cs`、`BaiduNetdiskClient.cs` |
| 9 | 工作区管理 | 查看当前工作区与磁盘占用；切换目录（迁移 / 使用已有 / 新建空）；写入引导文件并重启生效；校验拒绝嵌套目录、磁盘根、危险目标、非空目录迁移与后台任务运行中切换 | `SettingsView.cs`（工作区卡片）、`WorkspaceService.cs`、`FolderPickerService.cs` |
| 10 | 应用内更新 | 启动时（可关）或手动检查更新；验证清单签名与指纹；自动选择增量或全量包；下载进度、大小与 SHA-256 校验；暂存 / 丢弃；确认后启动更新器重启应用 | `SettingsView.cs`（更新卡片）、`UpdateService.cs`、`UpdateCoordinator.cs`、`PaperLens.Updater` |
| 11 | 任务中心 | 后台串行执行队列；进度、状态（排队中/执行中/已完成/失败/已取消）、错误信息；重试失败/已取消任务；取消排队/执行中任务；重启恢复中断任务；`tasks.json` 持久化与损坏备份 | `TasksView.cs`、`TaskService.cs` |
| 12 | 设置与技能扩展 | 侧栏 8 个视图（分析：单篇分析 / 多篇对比 / 结果中心 / 笔记；资料：论文库；系统：任务中心 / 模型配置 / 设置）+ 底部同步状态与工作区入口；技能扫描（内置 CCFA 提示词包参考文件、数据目录技能、额外目录技能、本机已安装技能）；prompt / process 两种模式；CCFA 提示词包信息与模板恢复默认 | `MainPage.cs`、`SettingsView.cs`、`SkillService.cs` |

---

## 2. 技术方案概览

### 2.1 分层结构

```text
┌─────────────────────────── PaperLens.App（.NET MAUI · WinUI 3）───────────────────────────┐
│ MainPage（分组导航 / 工作区入口 / 同步状态 / 更新提示）                                       │
│ Views ×8：ModelConfig / Library / SingleAnalysis / Compare / Results(+ChatPanel) /           │
│           Tasks / Notes / Settings（工作区·同步·更新·提示词包·分析·技能·数据·关于）           │
│ AppServices（手工依赖注入容器）  Ui.cs（Claude Desktop 暖色板）  FolderPicker / UpdateCoordinator │
└──────────────────────────────────────────┬─────────────────────────────────────────────────┘
                                           │ 仅通过服务接口调用
┌─────────────────────────── PaperLens.Core（net8.0 类库，无 UI 依赖）─────────────────────────┐
│ ConfigService(DPAPI)  TemplateService  CcfaPackService  PromptComposer  MockResponder         │
│ PaperParsing + PaperLibraryService  SkillService  LlmClient(OpenAI 兼容 + 重试)               │
│ AnalysisService  FollowUpService  TaskService  ResultService  ExportService                   │
│ NoteService + NoteStore(笔记/批注/修订/索引/outbox)                                           │
│ WorkspaceService(工作区引导/迁移)                                                             │
│ BaiduAuthService(DPAPI)  BaiduNetdiskClient  SyncService(全量/增量/冲突/重试)                 │
│ UpdateService(验签/下载/暂存)  AppPaths / FileLog                                              │
└──────────────────────────────────────────┬─────────────────────────────────────────────────┘
                                           ▼
        数据目录（默认 %LOCALAPPDATA%\PaperLens；可切工作区或用 --data-dir / 引导文件重定向）
  config.json  papers/  results/  notes/  sync/  ccfa/  templates/  skills/  builtin-skills/
  exports/  backups/  updates-stage/  logs/  tasks.json
```

- **界面层**：MAUI 8 + WinUI 3，非打包（`WindowsPackageType=None`）、Windows App SDK 自包含；视图以 C# 代码构建；单窗口 1340×880（最小 1120×720）；Claude Desktop 暖色视觉风格（详见 `docs/Claude风格设计说明.md`）。
- **核心层**：纯 .NET 8 类库 `PaperLens.Core`；所有耗时操作 `async`；分析任务由后台单 worker 串行执行；同步与更新各自互斥串行。
- **LLM 接入**：`POST {BaseUrl}/chat/completions`（OpenAI 兼容，非流式）。`mock://` 走内置 `MockResponder`。对 408/429/5xx/网络异常按 `1.5s × 2ⁿ` 退避重试；对 400 且提示 `temperature` / `max_tokens` 不兼容的服务自动降级重发；错误统一翻译为中文。
- **CCFA 提示词包**：`mikubaka88/CCFA-Skills` v0.13.0 的审读/证据/实验设计/复现编排规则被编译为 `Resources/Templates/*.md` 与 `Resources/Prompts/*.md`，不把整仓 18 个技能塞进每次请求；结果元数据记录 `ccfaPackVersion` 与 `ccfaSkills`。
- **笔记与同步**：笔记采用“不可变修订（ULID 单调递增）+ 最新缓存 + 索引”结构；每次本地修改生成新修订并写入 `sync/outbox`；同步时与百度网盘中 `/apps/{AppName}/paperlens/v1/{notes|tombstones}/{noteId}/{revision}.json` 比对、合并或另存冲突副本。
- **应用内更新**：清单与签名从 GitHub Release 获取；公钥嵌入程序（指纹 `7a4cfff79c38699b`）；更新器为独立单文件 exe，支持全量/增量应用、备份、失败回滚与越界路径拒绝。
- **安全**：API 密钥、网盘 AppSecretKey、百度授权令牌均经 Windows DPAPI（CurrentUser）加密落盘；发布私钥永不进仓库；日志自动脱敏。

### 2.2 关键设计取舍

| 议题 | 方案 | 原因 / 边界 |
|---|---|---|
| 默认提示词 | 编译 CCFA-Skills 编排规则为内置资源 | 保留结构化证据纪律与 MIT 归因，同时避免每次请求注入整仓技能原文；用户可在工作区 `templates\` 覆盖 |
| 模型接口 | 仅 OpenAI 兼容 Chat Completions | 覆盖主流国内外服务与本地网关；不实现各家私有协议 |
| 工作区切换 | 写引导文件 + 自动重启 | 运行中切换数据目录无法安全迁移打开的文件/缓存，重启后由 `AppPaths` 统一解析 |
| 笔记同步 | 不可变修订文件 + outbox + 按修订合并 | 避免覆盖写冲突；离线可继续编辑；冲突可保留双方版本 |
| 冲突默认 | `keepBoth`（另存冲突副本） | 默认不丢内容；需要“最新修改优先”可在设置中切换 `latestWins` |
| 增量更新 | 独立更新器 exe + 签名清单 | 主程序退出后才能覆盖自身文件；更新器可备份与回滚 |
| Word / PDF 导出 | 纯 OpenXML 生成器；Edge/Chrome 无头打印 | 不依赖 Office / COM；PDF 需本机浏览器 |
| Mermaid 架构图 | 以 Mermaid 源码输出 | 不内置渲染引擎；在支持的编辑器中渲染 |
| 任务执行 | 单后台 worker 串行 | 控制并发与 API 限流风险，状态简单可恢复 |

---

## 3. 目录结构

```text
E:\PyNumpyLearning\PaperLens
├─ README.md                         本文件
├─ LICENSE                           MIT（Copyright (c) 2026 Plonkloving）
├─ THIRD_PARTY_NOTICES.md            第三方归因（含 CCFA-Skills v0.13.0）
├─ .gitignore                        忽略构建产物、dist/out、本地数据、密钥、handoff.md 等
├─ config/
│  ├─ config.example.json            config.json 结构示例（Mock 默认值，无密钥）
│  └─ README.md                      配置字段、预设服务、环境变量、损坏恢复说明
├─ docs/
│  ├─ 系统功能模块与技术方案.md
│  ├─ 源码结构说明.md
│  ├─ 依赖清单.md
│  ├─ 运行与打包.md
│  ├─ Skills扩展指南.md
│  ├─ 论文对比分析方法说明.md
│  ├─ CCFA提示词与技能包.md          v1.1.0 新增
│  ├─ 百度网盘同步与笔记.md          v1.1.0 新增
│  ├─ 工作区与增量更新.md            v1.1.0 新增
│  └─ Claude风格设计说明.md          v1.1.0 新增
├─ examples/skills/citation-check/    process 模式示例技能
├─ scripts/
│  ├─ build-ccfa-pack.py             从 CCFA-Skills 编译内置模板/提示词/清单
│  ├─ publish.ps1                    发布应用与更新器 → dist\
│  ├─ package-release.ps1            打包全量/增量包并签名 manifest.json → out\releases\
│  ├─ publish-github.ps1             上传 Release 资产到 GitHub
│  ├─ smoke-test.ps1                 构建并运行冒烟测试
│  └─ check-secrets.ps1              扫描仓库中意外包含的密钥/私钥
├─ src/
│  ├─ PaperLens.Core/                核心业务库（模型、服务、模板/提示词/CCFA 资源、更新公钥）
│  ├─ PaperLens.App/                 .NET MAUI Windows 应用
│  └─ PaperLens.Updater/             独立单文件更新器
├─ tools/PaperLens.SmokeTest/        控制台冒烟测试（Release 438 项断言）
├─ out/releases/                     本地产出：发布包、增量包、清单与签名（不提交）
└─ dist/                             发布产物：PaperLens.exe + PaperLens.Updater.exe + 依赖（约 232 MB，不提交）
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
| Edge 或 Chrome | 仅 PDF 导出需要（自动探测，也可用 `PAPERLENS_BROWSER` 指定） |
| Python 3（可选） | 仅执行 `.py` 外部技能时需要（`python` 在 PATH，或设置 `PAPERLENS_PYTHON`） |
| 网络（可选） | 接入真实大模型、百度网盘同步、检查更新时需要；离线演示与本地笔记不需要 |

### 4.2 启动与数据目录

```powershell
# 默认数据目录：%LOCALAPPDATA%\PaperLens
.\dist\PaperLens.exe

# 指定数据目录（优先于其他所有方式，便于测试或多套配置隔离）
.\dist\PaperLens.exe --data-dir "D:\PaperLensData"

# 便携模式：在 PaperLens.exe 同级目录放一个空的 portable.flag，数据写入 exe 同级 data\
New-Item -ItemType File -Path .\dist\portable.flag
```

数据目录解析优先级（自高到低）：

1. 命令行 `--data-dir <目录>` 或 `--data-dir=<目录>`
2. 环境变量 `PAPERLENS_DATA_DIR`
3. exe 同级存在 `portable.flag` → `<exe 目录>\data`
4. 引导文件 `%LOCALAPPDATA%\PaperLens\workspace.json` 中的 `workspaceRoot`（在应用内“设置 → 工作区”切换后自动写入）
5. 默认 `%LOCALAPPDATA%\PaperLens`

> 应用内切换工作区会写入引导文件并要求重启（`--data-dir` 等显式参数仍优先，不会被引导文件覆盖）。详见 `docs/工作区与增量更新.md`。

### 4.3 首次使用（离线演示，约 3 分钟）

1. **模型配置**：预设选择“离线演示（Mock · 无需密钥）”，点击“保存配置”，再点“测试连接”。
2. **论文导入**：进入“论文库”，点击“导入论文”，选择一个或多个 `.pdf/.docx/.txt/.md` 文件。
3. **单篇分析**：进入“单篇分析”，选择论文与模板（可试“模板二 · 审读与复现蓝图”），点击“开始分析”，任务进入“任务中心”。
4. **查看、导出与追问**：“任务中心”中成功的任务点击“查看结果”进入“结果中心”，右侧为正文预览与追问面板；可直接“追问 / 批判审读 / 复现实验设计”，或导出 Markdown / Word / PDF。
5. **多篇对比**：完成至少 2 篇单篇分析后，进入“多篇对比”勾选 2–10 份结果执行对比，生成 9 节报告。
6. **笔记**：进入“笔记”新建笔记，或在结果详情/追问面板点击“导入为笔记”；批注可填写引句、页码、章节等定位锚点。
7. **设置**：在“设置”中管理工作区、百度网盘授权与同步、应用内更新、CCFA 提示词包信息与模板恢复默认、分析选项、技能开关与额外技能目录。

### 4.4 接入真实模型

在“模型配置”中选择预设或“自定义”，填写 API 地址、密钥与模型名称，点击“保存配置”后再“测试连接”。密钥保存后经 DPAPI 加密写入 `config.json`；也可用环境变量 `PAPERLENS_API_KEY` 提供密钥（`PAPERLENS_BASE_URL` 作为空地址兜底）。字段说明见 `config/README.md`。

---

## 5. 数据目录与持久化

```text
<数据目录>\
├─ config.json            模型/分析/技能/笔记/同步/更新配置；密钥字段为 DPAPI 密文
├─ tasks.json             任务队列快照（schemaVersion + tasks[]）
├─ papers\<id>\           paper.json（解析结果与全文）+ 原始论文副本
├─ results\<id>\          meta.json（模型、耗时、Tokens、技能、CCFA 版本、来源结果等）+ content.md + chat.json（追问会话）
├─ notes\
│  ├─ index.json          笔记索引（摘要、修订号、标签、待同步标记）
│  └─ cache\<noteId>\<revision>.json   不可变笔记修订（含批注）
├─ sync\
│  ├─ outbox\<revision>.json           待上传修订队列
│  └─ state.json          同步状态（最近同步/全量/增量时间、上次上传/下载/冲突、最近错误）
├─ ccfa\                  CCFA 提示词包参考清单（ccfa-pack.json）与 LICENSE（由内置资源释放）
├─ templates\             默认模板（template1.md / template2.md / compare.md），同名文件可覆盖内嵌模板
├─ skills\                用户技能（与内置技能同 Id 时覆盖）
├─ builtin-skills\        由内嵌资源释放的 CCFA 参考技能文件（只读参考）
├─ exports\               默认导出目录（Markdown / docx / pdf）
├─ backups\               更新器备份目录（应用内更新默认写入）
├─ updates-stage\         更新包暂存目录（stage.json + 已校验的 zip）
├─ device.json            本机设备标识（用于同步来源记录）
└─ logs\app-yyyyMMdd.log  运行日志（自动对令牌、密钥、授权码脱敏）
```

| 异常场景 | 处理策略 |
|---|---|
| `config.json` 损坏 | 备份为 `config.json.corrupt-yyyyMMddHHmmss`，回退默认配置并记录日志 |
| 密钥密文无法解密（如换了 Windows 账户） | 忽略密钥并提示重新填写；不影响其他配置 |
| `tasks.json` 损坏 | 备份为 `tasks.json.corrupt-yyyyMMddHHmmss` 并忽略损坏队列 |
| 上次退出时有“运行中”任务 | 重启后恢复为“失败（已中断）”，可点击“重试” |
| 论文解析失败（损坏、加密、纯扫描件等） | 抛出中文 `PaperImportException`，不写入论文库 |
| 模型请求失败 | 中文错误提示，任务标记失败并保留错误信息，可重试 |
| 外部技能失败/超时/输出为空 | 仅记录“未生效：技能名（原因）”，分析继续执行 |
| `chat.json` 损坏 | 备份为 `chat.json.corrupt-yyyyMMddHHmmss` 并按空会话处理 |
| `notes/index.json` 或修订文件损坏 | 索引损坏备份后重建；修订读取失败给出中文提示 |
| 笔记并发编辑冲突 | 抛出 `NoteConflictException`，界面提示“已在本地被更新为其他修订，请刷新后再保存” |
| 同步未授权 / 授权失效 | 返回失败结果（不崩溃），状态摘要提示重新授权；`-6/111/401` 自动刷新一次令牌 |
| 同步网络中断 / 限流 | 按最大重试次数指数退避（默认 1.5s × 2ⁿ，上限 60s，±20% 抖动）；失败保留 outbox 供下次续传 |
| 更新清单验签失败 / 包被篡改 | 拒绝更新并给出“发布清单签名验证失败…/SHA-256 校验失败，已丢弃”提示 |
| 更新应用失败（文件占用、包损坏、越界路径） | 更新器回滚到更新前状态（退出码 4）并写日志 |

---

## 6. 配置示例

完整示例见 `config/config.example.json`，字段说明见 `config/README.md`。顶层结构：

```json
{
  "schemaVersion": 1,
  "model": { "presetId": "mock", "baseUrl": "mock://demo", "model": "mock-analyst", "apiKeyProtected": "", "temperature": 0.2, "maxTokens": 4096, "timeoutSeconds": 180, "maxInputChars": 48000 },
  "analysis": { "useSkills": true, "maxChunks": 8, "retryCount": 2 },
  "skills": { "enableInstalledSkills": true, "disabledSkillIds": [], "extraRoots": [] },
  "notes": { "autoSaveResultOnOpen": false, "maxTitleChars": 120 },
  "sync": {
    "enabled": false, "provider": "baidunetdisk", "appName": "PaperLens",
    "appKey": "", "appSecretKeyProtected": "", "redirectUri": "oob",
    "conflictPolicy": "keepBoth", "autoSync": true, "maxRetries": 4, "syncAfterAnalysis": false
  },
  "update": { "checkOnStartup": true, "repository": "Plonkloving/PaperLens", "manifestUrl": "" }
}
```

**不要手工填写 `apiKeyProtected` / `appSecretKeyProtected`**；这些字段只由应用保存配置时写入 DPAPI 密文。

---

## 7. 默认提示词、CCFA 与技能扩展

- **CCFA-Skills 归因**：默认模板与提示词改编自 CCFA-Skills v0.13.0（<https://github.com/mikubaka88/CCFA-Skills>，commit `1789695887b62e2a04226e26ff5e127ec6212625`，MIT，`Copyright (c) 2026 Chaoyue Li`）。清单 `src/PaperLens.Core/Resources/CcfaSkills/ccfa-pack.json` 记录 18 个技能、30 个文件及每个默认模板/提示词使用的技能 ID；应用启动时在 `<数据目录>\ccfa\` 写参考清单与许可证。
- **模板恢复默认**：旧 v1.0.0 默认模板首次升级时自动替换为 CCFA 版并备份为 `*.v1-backup.md`；用户在“设置 → CCFA 提示词包”点击“恢复默认”时，自定义版本备份为 `*.custom-backup-{时间戳}.md`。
- **v1.0.0 三个内置技能已移除**：`builtin.benchmark-focus` / `builtin.evidence-audit` / `builtin.architecture-mapper` 不再存在，启动时清理工作区 `builtin-skills\` 下对应旧目录；CCFA 规则已内置于默认模板中。
- **技能来源与优先级**：`builtin`（CCFA 参考技能，只读参考）→ `user-data`（`<数据目录>\skills\`）→ `extra`（`skills.extraRoots`）→ `installed`（本机 `~/.workbuddy-ai/skills`、`~/.codebuddy/skills`，受 `enableInstalledSkills` 控制）。
- **两种模式**：`prompt`（提示词注入）与 `process`（外部进程 JSON stdin/stdout，stdin/stdout 统一 UTF-8 无 BOM，子进程环境强制 `PYTHONIOENCODING=utf-8`、`PYTHONUTF8=1`）。
- 完整协议与示例见 `docs/Skills扩展指南.md`、`docs/CCFA提示词与技能包.md` 与 `examples/skills/citation-check/`。

---

## 8. 导出说明

| 格式 | 行为 |
|---|---|
| Markdown | `# 标题`、`> **元信息**：…`、`> **注意**：…`、`---` 与正文；保留 Mermaid 代码块 |
| Word（.docx） | 纯 OpenXML 生成；标题、元信息表、标题层级、段落、列表、引用、表格、代码块、中文字体 Microsoft YaHei；Mermaid 块前附说明；写入 `core.xml` 标题 |
| PDF | 由内置 HTML 打印样式通过本机 Edge / Chrome 无头打印生成（A4，中文字体） |

未指定路径时导出到 `<数据目录>\exports\{安全化标题}_{yyyyMMdd_HHmmss}.{md|docx|pdf}`，重名自动追加 `_2`、`_3`…，不覆盖已有文件。Mock 结果会标注“离线演示（Mock）”。

---

## 9. 异常处理、日志与安全

- 日志位于 `<数据目录>\logs\app-yyyyMMdd.log`；`FileLog.Redact` 对 `Bearer` 令牌、`access_token`/`refresh_token`/`client_secret`/`code`/`appkey`/`sign` 等参数及 JSON 字段自动替换为 `***`。
- 所有面向用户的错误信息为中文，包含可操作原因。
- **密钥管理**：
  - 模型 API 密钥、百度网盘 AppSecretKey 经 DPAPI（CurrentUser）加密后写入 `config.json`；界面留空保存会保留原密文。
  - 百度网盘授权令牌经 DPAPI 加密写入 `%LOCALAPPDATA%\PaperLens\secure\auth.dat`（`dpapi:` 前缀，不随工作区迁移共享）。
  - 发布签名私钥仅存本机 `%USERPROFILE%\.paperlens\keys\release_private.pem`（被 `.gitignore` 排除），仓库只包含公钥 `src/PaperLens.Core/Resources/Updates/release_public.pem`。
  - 百度网盘 AppKey / AppSecretKey 需用户自备，应用不内置。
- `.gitignore` 排除 `config.json`、`dist/`、`out/`、`**/data/`、`*.pem`、`auth.dat`、`**/chat.json`、`**/notes/`、`**/sync/`、`**/ccfa/`、`**/updates-stage/`、`**/backups/`、`handoff.md` 等；提交前运行 `scripts\check-secrets.ps1`。

---

## 10. 已验证结果与已知限制

本机环境：Windows x64，.NET SDK 8.0.428，`maui-windows` 8.0.100 工作负载，Python 3.13。

| 验证项 | 结果 |
|---|---|
| 核心冒烟测试（Debug） | **通过 422，失败 0，跳过 1**（仅“更新器端到端”因当时未发布 `dist\PaperLens.Updater.exe` 跳过） |
| 核心冒烟测试（Release，`scripts\smoke-test.ps1 -Configuration Release`） | **通过 438，失败 0，跳过 0**，退出码 0（配置/DPAPI、模板与 CCFA 包、解析、论文库、技能与 UTF-8 外部进程、单篇/对比、任务、导出、工作区、追问/复现、笔记/批注/冲突、网盘授权与同步回环（全量/增量/冲突/重试/离线/取消/重授权）、更新验签与下载暂存、更新器端到端全量/增量/回滚/越界拒绝） |
| 应用发布（`scripts\publish.ps1 -Configuration Release -Runtime win-x64 -Output dist`） | 成功：`dist\PaperLens.exe`（272,896 字节）+ `dist\PaperLens.Updater.exe`（10,694,230 字节），共 542 个文件、232.7 MB |
| 旧模板升级 | 首次启动将 v1.0.0 旧默认模板备份为 `*.v1-backup.md` 并替换为 CCFA 版（冒烟测试覆盖） |
| 发布打包（`scripts\package-release.ps1 -Version 1.1.0 -PreviousVersion 1.0.0`） | 全量包 `PaperLens-1.1.0-win-x64.zip` 91,052,424 字节；增量包 `PaperLens-1.1.0-delta-from-1.0.0.zip` 6,880,433 字节（53 个变化/新增文件 + `delete.txt` 167 项）；`manifest.json` 473 字节；`manifest.json.sig` 384 字节；签名指纹 `7a4cfff79c38699b` |
| 真实包端到端升级 | v1.0.0 全量包解压模拟旧安装 → 更新器应用真实增量包（退出码 0，写入 53、删除 167）→ 安装目录 542 个文件与 v1.1.0 发布暂存目录**逐字节一致**（缺失 0、多余 0、内容不同 0）；真实全量包应用后 542 个文件同样一致 |
| 清单验签 | 使用内嵌公钥 `openssl dgst -sha256 -sigopt rsa_padding_mode:pss -sigopt rsa_pss_saltlen:32 -verify` 返回 `Verified OK` |
| 仓库密钥扫描 `scripts\check-secrets.ps1` | 通过（165 个文本文件 / 831 个候选路径，未发现密钥或私钥） |

已知限制与注意事项：

1. **纯扫描版 PDF** 无文本层，解析会给出中文提示，需先 OCR；加密 PDF 需先解除密码。
2. **Mermaid 架构图** 以源码形式输出与保存，不内置渲染引擎。
3. **PDF 导出** 依赖本机 Edge/Chrome；无浏览器时请使用 Markdown/Word 导出或设置 `PAPERLENS_BROWSER`。
4. **离线演示（Mock）** 仅用于验证流程，不产生真实分析结论。
5. 仅提供 Windows x64 发布包；其他系统需自行按对应 RID 发布。
6. **百度网盘同步** 需要用户自行在百度网盘开放平台申请 AppKey / AppSecretKey 并完成授权；同步基于修订文件，冲突策略默认保留双方版本。
7. **应用内更新** 依赖 GitHub Release 上的 `manifest.json` 与 `manifest.json.sig`；自建发布需替换嵌入公钥并用自己的私钥签名（见 `docs/工作区与增量更新.md`）。
8. 长论文按 `maxChunks` 分块抽取并归并，超长论文可能截断；任务队列为单 worker 串行。
9. 界面交互路径以核心层冒烟测试与代码审查为准；自动化环境未完成逐页 UI 截图核验。

---

## 11. 可复现的打包与发布步骤

完整说明见 `docs/运行与打包.md` 与 `docs/工作区与增量更新.md`。最小步骤（PowerShell）：

```powershell
# 前置：.NET 8 SDK（8.0.428 已验证）与 maui-windows 工作负载
dotnet --version
dotnet workload install maui-windows

cd E:\PyNumpyLearning\PaperLens

# 1) 冒烟测试（Release，包含更新器端到端；需先有 dist\PaperLens.Updater.exe）
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\smoke-test.ps1 -Configuration Release

# 2) 发布应用与更新器到 dist\
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\publish.ps1 -Configuration Release -Runtime win-x64 -Output dist

# 3) 打包并签名发布资产到 out\releases\（需要本机私钥 %USERPROFILE%\.paperlens\keys\release_private.pem）
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\package-release.ps1 -Version 1.1.0 -PreviousVersion 1.0.0

# 4) 密钥扫描后提交、打标签并发布 GitHub Release
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\check-secrets.ps1
git add -A; git commit -m "release: v1.1.0"; git tag v1.1.0; git push origin main --tags
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\publish-github.ps1 -Version 1.1.0
```

> 也可使用 `scripts\publish.ps1` 的等价原始命令单独发布应用，详见 `docs/运行与打包.md`。

---

## 12. 文档索引

| 文档 | 内容 |
|---|---|
| `docs/系统功能模块与技术方案.md` | 模块划分、总体架构、数据流、持久化格式、异常处理与安全设计 |
| `docs/源码结构说明.md` | 各源码文件/资源文件职责与关键类型 |
| `docs/依赖清单.md` | .NET SDK、工作负载、NuGet 包、运行时依赖与可选工具 |
| `docs/运行与打包.md` | 运行模式、环境变量、构建、发布、打包签名与验证步骤 |
| `docs/Skills扩展指南.md` | 技能发现与选择规则、`skill.json` 字段、prompt/process 协议、UTF-8 约定、示例 |
| `docs/论文对比分析方法说明.md` | CCFA 改编的模板一/模板二/对比/追问提示词口径 |
| `docs/CCFA提示词与技能包.md` | CCFA-Skills v0.13.0 归因、内置资源清单、默认技能映射、模板迁移与恢复默认 |
| `docs/百度网盘同步与笔记.md` | 笔记/批注数据模型、修订与 outbox、OAuth 授权、同步流程、冲突策略、重试与状态 |
| `docs/工作区与增量更新.md` | 数据目录解析、工作区切换、更新清单与验签、下载暂存、更新器行为与回滚 |
| `docs/Claude风格设计说明.md` | Claude Desktop 暖色设计令牌、字体、布局与交互风格 |
