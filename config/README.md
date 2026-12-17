# 配置示例说明

`config.example.json` 是应用数据目录中 `config.json` 的结构示例（默认值为离线演示 Mock 模式，**不包含任何真实密钥**）。实际使用中并不需要手工复制该文件：在应用「模型配置」「设置」页面保存后，应用会自动在数据目录写入/更新 `config.json`。

> **密钥安全**：API 密钥不保存在 `config.example.json`，也不以明文写入 `config.json`。应用通过 Windows DPAPI（CurrentUser 范围）加密后写入 `model.apiKeyProtected`（形如 `dpapi:...`）。请勿手工编辑 `apiKeyProtected`，也请勿把包含真实密文的 `config.json` 提交到版本库。推荐使用环境变量 `PAPERLENS_API_KEY` 提供密钥（优先级低于界面保存的密钥，高于空配置）。

## 字段说明

| 字段 | 默认值 | 说明 |
|---|---|---|
| `schemaVersion` | `1` | 配置结构版本 |
| `model.presetId` | `mock` | 预设标识：`mock` / `p1`–`p4`（OpenAI、DeepSeek、阿里云百炼兼容模式、智谱 GLM 兼容模式）/ `custom` |
| `model.baseUrl` | `mock://demo` | OpenAI 兼容 API 根地址（如 `https://api.openai.com/v1`）；`mock://` 开头为离线演示模式，不访问网络 |
| `model.model` | `mock-analyst` | 模型名称（如 `gpt-4o-mini`、`deepseek-chat`、`qwen-plus`、`glm-4-flash`） |
| `model.apiKeyProtected` | `""` | 由应用用 DPAPI 加密写入的密文，请勿手工填写 |
| `model.temperature` | `0.2` | 采样温度，允许范围 0–2 |
| `model.maxTokens` | `4096` | 单次回复最大输出 Tokens，允许范围 64–128000 |
| `model.timeoutSeconds` | `180` | 单次请求超时（秒），允许范围 10–900 |
| `model.maxInputChars` | `48000` | 单次直接送入模型的正文最大字符数，允许范围 4000–400000；超出时按章节自动分块并归并 |
| `analysis.useSkills` | `true` | 分析时是否调用已启用的论文阅读技能 |
| `analysis.maxChunks` | `8` | 长论文分块上限，允许范围 1–32 |
| `analysis.retryCount` | `2` | 对限流/超时/5xx 等可重试错误的额外重试次数，允许范围 0–5（退避 1.5s × 2ⁿ） |
| `skills.enableInstalledSkills` | `true` | 是否扫描本机已安装技能目录（`~/.workbuddy-ai/skills`、`~/.codebuddy/skills`） |
| `skills.disabledSkillIds` | `[]` | 在界面中停用的技能 Id 列表 |
| `skills.extraRoots` | `[]` | 额外技能根目录（绝对路径），每个子目录含 `skill.json` 或 `SKILL.md` 即视为一个技能 |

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
| `PAPERLENS_DATA_DIR` | 指定数据目录（优先级低于命令行 `--data-dir`，高于 `portable.flag` 与 `%LOCALAPPDATA%\PaperLens`） |
| `PAPERLENS_API_KEY` | 未在界面保存密钥时使用的 API 密钥（不落盘） |
| `PAPERLENS_BASE_URL` | 当配置中 `baseUrl` 为空时作为兜底 API 地址 |
| `PAPERLENS_PYTHON` | process 模式技能执行 `.py` 脚本时使用的 Python 可执行文件路径（默认 `python`） |
| `PAPERLENS_BROWSER` | PDF 导出使用的 Edge/Chrome 可执行文件路径（默认自动探测） |

## 损坏恢复

- `config.json` 解析失败时：自动备份为 `config.json.corrupt-yyyyMMddHHmmss`，并以默认配置启动（界面与日志会给出提示）。
- `tasks.json` 解析失败时：同样备份为 `tasks.json.corrupt-yyyyMMddHHmmss` 并忽略损坏队列；上次退出时仍处于“运行中”的任务会恢复为“失败（已中断）”，可点击“重试”。
