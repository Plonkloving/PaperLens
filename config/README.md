# 配置示例说明

`config.example.json` 是应用数据目录中 `config.json` 的结构示例（默认值为离线演示 Mock 模式，**不包含任何真实密钥**）。实际使用中并不需要手工复制该文件：在应用「模型配置」「设置」页面保存后，应用会自动在数据目录写入/更新 `config.json`（保留其他未在界面修改的配置段）。

> **密钥安全**：模型 API 密钥与百度网盘 AppSecretKey 不保存在 `config.example.json`，也不以明文写入 `config.json`。应用通过 Windows DPAPI（CurrentUser 范围）加密后分别写入 `model.apiKeyProtected` 与 `sync.appSecretKeyProtected`（形如 `dpapi:...`）。请勿手工编辑这两个字段，也请勿把包含真实密文的 `config.json` 提交到版本库。推荐使用环境变量 `PAPERLENS_API_KEY` 提供模型密钥（优先级低于界面保存的密钥，高于空配置）。百度网盘同步还需自备 AppKey，且**须由用户在“设置 → 百度网盘同步”完成 OAuth 授权**；授权令牌单独经 DPAPI 加密保存在 `%LOCALAPPDATA%\PaperLens\secure\auth.dat`，不随工作区目录迁移。

## 字段说明

### `schemaVersion` 与 `model.*`

| 字段 | 默认值 | 说明 |
|---|---|---|
| `schemaVersion` | `1` | 配置结构版本 |
| `model.presetId` | `mock` | 预设标识：`mock` / `p1`–`p4`（OpenAI、DeepSeek、阿里云百炼兼容模式、智谱 GLM 兼容模式）/ `custom` |
| `model.baseUrl` | `mock://demo` | OpenAI 兼容 API 根地址（如 `https://api.openai.com/v1`）；`mock://` 开头为离线演示模式，不访问网络 |
| `model.model` | `mock-analyst` | 模型名称（如 `gpt-4o-mini`、`deepseek-chat`、`qwen-plus`、`glm-4-flash`） |
| `model.apiKeyProtected` | `""` | 由应用用 DPAPI 加密写入的 API 密钥密文，请勿手工填写 |
| `model.temperature` | `0.2` | 采样温度，允许范围 0–2 |
| `model.maxTokens` | `4096` | 单次回复最大输出 Tokens，允许范围 64–128000 |
| `model.timeoutSeconds` | `180` | 单次请求超时（秒），允许范围 10–900 |
| `model.maxInputChars` | `48000` | 单次直接送入模型的正文最大字符数，允许范围 4000–400000；超出时按章节自动分块并归并 |

### `analysis.*` 与 `skills.*`

| 字段 | 默认值 | 说明 |
|---|---|---|
| `analysis.useSkills` | `true` | 分析时是否调用已启用的论文阅读技能（叠加到 CCFA 默认模板之后） |
| `analysis.maxChunks` | `8` | 长论文分块上限，允许范围 1–32 |
| `analysis.retryCount` | `2` | 对限流/超时/5xx 等可重试错误的额外重试次数，允许范围 0–5（退避 1.5s × 2ⁿ） |
| `skills.enableInstalledSkills` | `true` | 是否扫描本机已安装技能目录（`~/.workbuddy-ai/skills`、`~/.codebuddy/skills`） |
| `skills.disabledSkillIds` | `[]` | 在界面中停用的技能 Id 列表 |
| `skills.extraRoots` | `[]` | 额外技能根目录（绝对路径），每个子目录含 `skill.json` 或 `SKILL.md` 即视为一个技能 |

### `notes.*`（v1.1.0 新增）

| 字段 | 默认值 | 说明 |
|---|---|---|
| `notes.autoSaveResultOnOpen` | `false` | 预留开关（当前版本未接入界面逻辑）：从结果导入笔记仍需在“笔记”视图点击“导入所选结果” |
| `notes.maxTitleChars` | `120` | 笔记标题上限，校验范围 20–400；保存笔记标题时实际去除首尾空白并截断为 200 字符以内 |

### `sync.*`（v1.1.0 新增，百度网盘同步）

| 字段 | 默认值 | 说明 |
|---|---|---|
| `sync.enabled` | `false` | 同步总开关；关闭时状态摘要显示“同步未启用”，同步调用直接跳过 |
| `sync.provider` | `baidunetdisk` | 同步提供方（当前固定为 `baidunetdisk`） |
| `sync.appName` | `PaperLens` | 1–40 位字母、数字、点、下划线或连字符；决定远端目录 `/apps/{appName}/paperlens/v1` |
| `sync.appKey` | `""` | 百度网盘开放平台应用的 AppKey（用户自备；启用同步时必填，≤128 字符） |
| `sync.appSecretKeyProtected` | `""` | AppSecretKey 的 DPAPI 密文，请勿手工填写；启用同步时需已填写或已有密文 |
| `sync.redirectUri` | `oob` | OAuth 回调地址：`oob`（默认）或本机 http/https 回环地址 |
| `sync.conflictPolicy` | `keepBoth` | 冲突策略：`keepBoth`（默认，远端版本另存冲突副本）或 `latestWins`（修改时间较新者胜出） |
| `sync.autoSync` | `true` | 是否允许应用自动触发同步（关闭后仅可手动点击“立即全量同步 / 增量同步”） |
| `sync.maxRetries` | `4` | 网络/限流/5xx 等瞬时失败的最大重试次数，允许范围 0–10（退避 1.5s × 2ⁿ，上限 60s，±20% 抖动） |
| `sync.syncAfterAnalysis` | `false` | 单篇/对比分析成功后是否自动尝试同步（仍需 `enabled && autoSync`） |

> 百度网盘授权令牌（`access_token` / `refresh_token`）不在 `config.json` 中，固定保存在 `%LOCALAPPDATA%\PaperLens\secure\auth.dat`（DPAPI `dpapi:` 密文，按 Windows 用户隔离）；详见 `docs/百度网盘同步与笔记.md`。

### `update.*`（v1.1.0 新增，应用内增量更新）

| 字段 | 默认值 | 说明 |
|---|---|---|
| `update.checkOnStartup` | `true` | 应用启动后是否在后台检查更新 |
| `update.repository` | `Plonkloving/PaperLens` | GitHub 发布仓库，`owner/name` 格式；默认清单地址为 `https://github.com/{repository}/releases/latest/download/manifest.json` |
| `update.manifestUrl` | `""` | 自定义清单 URL（http/https）；非空时覆盖默认地址（例如内网镜像），但仍须通过内嵌公钥验签 |

## 预设模型服务

| 预设 | Base URL | 默认模型 |
|---|---|---|
| 离线演示（Mock） | `mock://demo` | `mock-analyst` |
| OpenAI 官方 | `https://api.openai.com/v1` | `gpt-4o-mini` |
| DeepSeek 官方 | `https://api.deepseek.com/v1` | `deepseek-chat` |
| 阿里云百炼 · 通义千问（兼容模式） | `https://dashscope.aliyuncs.com/compatible-mode/v1` | `qwen-plus` |
| 智谱 AI · GLM（兼容模式） | `https://open.bigmodel.cn/api/paas/v4` | `glm-4-flash` |
| 自定义 | 手填 | 手填 |

## 相关环境变量

| 变量 | 作用 |
|---|---|
| `PAPERLENS_DATA_DIR` | 指定数据目录（优先级低于命令行 `--data-dir`，高于 `portable.flag`、工作区引导文件与 `%LOCALAPPDATA%\PaperLens`） |
| `PAPERLENS_WORKSPACE_GUIDE` | 重定向工作区引导文件的路径（默认 `%LOCALAPPDATA%\PaperLens\workspace.json`），用于测试或多套配置隔离 |
| `PAPERLENS_API_KEY` | 未在界面保存密钥时使用的 API 密钥（不落盘） |
| `PAPERLENS_BASE_URL` | 当配置中 `baseUrl` 为空时作为兜底 API 地址 |
| `PAPERLENS_PYTHON` | process 模式技能执行 `.py` 脚本时使用的 Python 可执行文件路径（默认 `python`） |
| `PAPERLENS_BROWSER` | PDF 导出使用的 Edge/Chrome 可执行文件路径（默认自动探测） |
| `PAPERLENS_UPDATER_PATH` | 覆盖应用内更新启动的更新器路径（默认 `<应用所在目录>\PaperLens.Updater.exe`），主要用于测试 |

## 损坏恢复

- `config.json` 解析失败时：自动备份为 `config.json.corrupt-yyyyMMddHHmmss`，并以默认配置启动（界面与日志会给出提示）。
- `tasks.json` 解析失败时：同样备份为 `tasks.json.corrupt-yyyyMMddHHmmss` 并忽略损坏队列；上次退出时仍处于“运行中”的任务会恢复为“失败（已中断）”，可点击“重试”。
- `results/<id>/chat.json` 解析失败时：备份为 `chat.json.corrupt-yyyyMMddHHmmss`，按空会话重新开始（不影响分析结果正文）。
- `notes/index.json` 解析失败时：备份为 `index.json.corrupt-yyyyMMddHHmmss`，从 `notes/cache/` 中的修订文件自动重建索引。
- `workspace.meta.json` 解析失败时：备份为 `workspace.meta.json.corrupt-yyyyMMddHHmmss` 并重建工作区元数据。
- 密钥密文无法解密（如换了 Windows 用户或计算机）：自动忽略该密文并提示重新填写，不影响其他配置段。
