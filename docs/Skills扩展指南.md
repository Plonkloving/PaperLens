# PaperLens Skills 扩展指南

> 相关源码：`src/PaperLens.Core/Services/SkillService.cs`、`src/PaperLens.Core/Services/PromptComposer.cs`
> 可运行示例：`examples/skills/citation-check/`

## 1. 机制概述

PaperLens 在单篇分析与多篇对比前，会自动发现并调用“与论文阅读相关”的技能（Skill），把技能产出的指引或核查结果注入分析提示词，从而让模型在生成模板化报告时遵循额外的核查清单或引用外部工具输出。

- **优先复用已有技能**：自动识别本机已安装的 WorkBuddy / CodeBuddy 论文阅读技能（如 `arxiv-reader`），无需改动；同时内置 3 个论文精读核查技能。
- **不阻断主流程**：技能只是增强项。某个技能未启用、不匹配、执行失败或超时，仅在结果元数据的“调用技能 / 技能提示”中记录“未生效：名称（原因）”，分析仍照常完成。
- **两种模式**：
  - `prompt`：把技能正文（`skill.json` 的 `prompt` 字段，缺省取 `SKILL.md` 正文）注入系统提示词；
  - `process`：以子进程方式运行外部命令（Python / PowerShell / cmd / 可执行文件），通过 stdin 传入任务 JSON，从 stdout 或输出文件读取 Markdown 结果。

```text
分析任务开始
   │
   ├─ SelectSkills：扫描 → 过滤（启用 && 论文阅读 && 匹配当前任务）→ 排序
   │
   ├─ 对每个技能依次 RunSkillAsync
   │     ├─ prompt  ：输出 = PromptText（≤9000 字符）
   │     └─ process ：启动子进程 → 写 stdin JSON → 读取 stdout / outputFile → 截断（≤16000 字符）
   │
   ├─ 成功 → Results（注入提示词“已启用的论文阅读技能”块）
   └─ 失败 → Warnings（仅记录，不抛出）
```

## 2. 技能来源、优先级与覆盖规则

| 来源（`origin`） | 标签 | 扫描位置 | 说明 |
|---|---|---|---|
| `builtin` | 系统内置 | `<数据目录>\builtin-skills\<folder>\`（由内嵌资源释放） | 3 个内置技能；发布包自带 |
| `user-data` | 应用数据目录 | `<数据目录>\skills\<folder>\` | 与内置技能同 Id 时覆盖内置（便于自定义内置技能） |
| `extra` | 自定义目录 | `config.json` → `skills.extraRoots` 中每个根目录的直接子目录 | 与已有技能同 Id 时覆盖；每个子目录含 `skill.json` 或 `SKILL.md` 即被识别 |
| `installed` | 用户已安装 | `%USERPROFILE%\.workbuddy-ai\skills\<folder>\`、`%USERPROFILE%\.codebuddy\skills\<folder>\` | 受 `skills.enableInstalledSkills` 开关控制；**不覆盖**已存在的同 Id 技能 |

- 技能目录中只要存在 `skill.json` 或 `SKILL.md` 之一即被加载；两者同时存在时以 `skill.json` 的字段优先，`SKILL.md` 正文作为 `prompt` 的缺省值。
- 每次分析时重新加载（`LoadSkills`），也可在“系统设置 → 技能扩展”中点击“重新扫描”。
- 单个来源扫描或解析失败只记录警告日志并跳过，不影响其他技能。

## 3. 技能清单：`skill.json` 字段

```json
{
  "id": "local.citation-check",
  "name": "引用元数据完整性核查",
  "version": "1.0.0",
  "description": "一句话说明技能做什么、输出什么。",
  "mode": "process",
  "enabled": true,
  "paperReading": true,
  "appliesTo": ["single:template1", "single:template2", "compare"],
  "priority": 40,
  "timeoutSeconds": 30,
  "tags": ["paper", "citation", "论文", "引用"],
  "prompt": "（prompt 模式）技能指引正文；留空则使用 SKILL.md 正文",
  "command": "check_citations.py",
  "args": [],
  "env": {},
  "passLlmEnv": false,
  "outputFile": ""
}
```

| 字段 | 类型 | 默认值 | 说明 |
|---|---|---|---|
| `id` | string | 由来源与目录名生成：`builtin.<slug>` / `local.<slug>` / `extra.<slug>` / `installed.<slug>` | 技能唯一标识；同 Id 时按来源规则覆盖 |
| `name` | string | 目录名 | 界面与元数据中显示的名称 |
| `version` | string | `""` | 版本号（仅展示） |
| `description` | string | `""` | 描述，显示在设置页并注入技能块 |
| `mode` | string | `prompt` | `prompt` 或 `process`；其他值按 `prompt` 处理 |
| `enabled` | bool | `true` | 是否启用；设置页中用户停用会以 `disabledSkillIds` 覆盖 |
| `paperReading` | bool | 自动判定 | 是否论文阅读技能。缺省时根据 id/name/description/tags/目录名中的关键词判定（`paper`、`arxiv`、`scholar`、`literature`、`citation`、`bibtex`、`abstract`、`manuscript`、`research`、`read`、`pdf`、`latex`、`论文`、`文献`、`精读`、`学术`、`综述`、`读论文`、`引文`、`期刊`、`会议`）。非论文阅读技能不会被分析任务选中 |
| `appliesTo` | string[] | `[]` | 适用任务规则，见第 4 节；**为空时，论文阅读技能默认匹配全部任务** |
| `priority` | int | 内置 10，其他 50 | 数值越小越先执行 |
| `timeoutSeconds` | int | `120` | process 模式超时秒数，范围 3–600（超出自动截断） |
| `tags` | string[] | `[]` | 标签（展示与论文阅读判定用） |
| `prompt` | string | `""` | prompt 模式正文；留空时取 `SKILL.md` 正文。超过 9000 字符时做中段截断 |
| `command` | string | — | process 模式必填。解释见第 6.1 节 |
| `args` | string[] | `[]` | 命令参数；支持占位符 `{skillDir}`、`{templateId}`、`{taskType}` |
| `env` | object | `{}` | 追加到子进程的环境变量（值支持上述占位符） |
| `passLlmEnv` | bool | `false` | 是否向子进程注入 `LLM_API_KEY`、`LLM_BASE_URL`（仅非 mock 时）、`LLM_MODEL` |
| `outputFile` | string | 空 | 若填写，则优先读取该文件（相对路径基于技能目录）作为输出；为空/不存在/为空串时回退 stdout |

### `SKILL.md` 约定

- 文件为 UTF-8 文本；可选以 `---` 包裹的 YAML front matter（仅支持简单的 `key: value` 行）：`name`（或 `display_name`）、`description`（或 `description_zh`）、`version`、`tags`、`id` 可作为 `skill.json` 缺省值的兜底。
- front matter 之后的正文即 `prompt` 模式的技能正文（`skill.json` 中的 `prompt` 字段优先）。
- `process` 模式下 `SKILL.md` 正文不参与提示词，仅作文档用途。

## 4. 适用任务规则（`appliesTo`）

| 规则（大小写不敏感） | 匹配的任务 |
|---|---|
| `*`、`all`、`any` | 任意单篇与多篇任务 |
| `single`、`single:*` | 任意单篇分析（模板一 / 模板二 / 自定义） |
| `single:template1` | 单篇分析 + 模板一 |
| `single:template2` | 单篇分析 + 模板二 |
| `single:custom` | 单篇分析 + 自定义提示词 |
| `template:<模板id>` | 等价于 `single:<模板id>` |
| `compare`、`comparison`、`compare:*` | 多篇对比任务（仅对对比任务生效） |
| 未声明（空数组） | 若 `paperReading` 为真，默认匹配全部任务 |

内置技能的实际配置：

| 技能 | Id | 优先级 | appliesTo |
|---|---|---|---|
| 数据集与基准对齐核查 | `builtin.benchmark-focus` | 10 | `single:template1`、`single:template2`、`compare` |
| 实证核验与开源审查 | `builtin.evidence-audit` | 20 | `single:template1`、`single:template2`、`compare` |
| 架构图与张量流重绘 | `builtin.architecture-mapper` | 30 | `single:template2` |

## 5. 选择、排序与注入

1. **过滤**：`Enabled && IsPaperReading && MatchesTask(skill, taskType, templateId)`；另外任务未开启 `analysis.useSkills` 时全部跳过。
2. **排序**：`Priority` 升序 → 来源顺序（builtin 0 ＜ user-data 1 ＜ extra 2 ＜ installed 3）→ 名称（当前区域文化排序）。
3. **执行**：按排序逐个串行执行；`OperationCanceledException`（任务取消）向外传播，其余异常记为失败警告。
4. **注入**：全部成功结果通过 `PromptComposer.BuildSkillBlock` 拼成如下系统提示词段落，追加在模板正文之后：

```markdown
# 已启用的论文阅读技能（优先遵循；若与本提示的证据纪律冲突，以本提示为准）

## 技能：技能名称（技能 Id，来源标签）
> 技能描述（若有）
技能输出正文（prompt 正文 / process stdout）
```

5. **记录**：结果元数据 `ResultRecord` 中保存 `SkillsUsed`（是否有任一技能生效）、`UsedSkills`（生效技能名称）、`SkillNotes`（“已调用：…｜未生效：名称（原因）…”）；导出文档的“调用技能”元信息与“注意”会体现这些内容。

## 6. process 模式协议

### 6.1 命令解析（`ResolveCommand`）

| `command` 形式 | 实际启动方式 |
|---|---|
| 以 `.py` 结尾 | `%PAPERLENS_PYTHON%`（未设置则 `python`）+ 脚本路径 + `args` |
| 以 `.ps1` 结尾 | `powershell -NoProfile -ExecutionPolicy Bypass -File <脚本> <args>` |
| 以 `.cmd` / `.bat` 结尾 | `cmd.exe /c <脚本> <args>` |
| 其他 | 直接作为可执行文件名或路径启动，附加 `args` |

- 含路径分隔符（`/` 或 `\`）的相对 `command` 基于技能所在目录解析；不含分隔符的命令（如 `python`、`node`、`my-tool.exe`）从 PATH 查找。
- 工作目录：技能所在目录（不存在时回退到数据目录根）。
- 参数以 `ProcessStartInfo.ArgumentList` 逐项传递（不拼接 shell 字符串）；`args` 与 `env` 值中的 `{skillDir}`、`{templateId}`、`{taskType}` 占位符会被替换。
- 子进程标准输入/输出/错误均重定向为 UTF-8，且强制设置 `PYTHONIOENCODING=utf-8`、`PYTHONUTF8=1`。

### 6.2 stdin 任务 JSON

```json
{
  "skill": { "id": "local.citation-check", "name": "引用元数据完整性核查", "mode": "process" },
  "taskType": "single",
  "templateId": "template1",
  "templateName": "模板一 · 深度精读与实证核验",
  "prompt": "用户补充要求或自定义提示词（无则为空串）",
  "paperIds": ["32位hex"],
  "paperTitles": ["论文标题"],
  "papers": [
    {
      "id": "32位hex",
      "title": "论文标题",
      "authors": ["作者1", "作者2"],
      "year": "2024",
      "doi": "10.xxxx/xxxx",
      "arxivId": "2401.00000",
      "abstract": "摘要文本或 null"
    }
  ]
}
```

- `taskType`：`single`（单篇）或 `compare`（多篇对比）。
- 单篇任务：`papers` 为 1 篇论文记录，`paperIds`/`paperTitles` 与之对应。
- 对比任务：`papers` 与 `paperIds` 为空数组，`paperTitles` 为来源单篇结果涉及的论文标题（去重）；`templateId` 为 `compare`。外部技能在对比任务中可据 `paperTitles` 提供通用核查清单，`papers` 为空时脚本不应报错。
- `authors` 为字符串数组；`year`、`doi`、`arxivId`、`abstract` 可能为 `null`。
- 写入后立即关闭 stdin。

### 6.3 环境变量

| 变量 | 何时设置 |
|---|---|
| `PYTHONIOENCODING=utf-8`、`PYTHONUTF8=1` | 始终 |
| `skill.json` 的 `env` 自定义变量 | 始终（覆盖同名系统变量） |
| `LLM_API_KEY` | `passLlmEnv=true` 且当前模型配置了密钥 |
| `LLM_BASE_URL` | `passLlmEnv=true` 且当前不是 mock 模式且 BaseUrl 非空 |
| `LLM_MODEL` | `passLlmEnv=true` 且模型名非空 |

> 安全提示：`passLlmEnv=true` 会把真实 API 密钥暴露给外部进程，仅应对可信技能启用。

### 6.4 stdout、输出文件与失败判定

| 项目 | 规则 |
|---|---|
| 输出读取 | 若配置了 `outputFile`：优先读取该文件（相对技能目录）的 UTF-8 内容；文件不存在或为空时回退 stdout。未配置 `outputFile`：读取 stdout |
| 成功条件 | 进程退出码为 0，且输出（去空白后）非空 |
| 输出长度 | 超过 16000 字符时做中段截断（`…`） |
| 超时 | 超过 `timeoutSeconds`（3–600）会杀掉进程树，判定失败并提示“执行超时” |
| 失败提示 | 非零退出码/异常/空输出/输出文件缺失均只生成一段警告信息（含 stderr 尾部摘要，最多约 300 字符），写入 `Warnings` 与日志，不影响分析 |
| 取消 | 主任务取消时子进程被结束，取消异常继续向上传播 |

## 7. 编写一个 process 技能（以 citation-check 为例）

目录：`examples/skills/citation-check/`

```text
citation-check/
├─ skill.json           技能清单（mode=process，command=check_citations.py）
├─ check_citations.py   仅用标准库；读 stdin JSON，输出 Markdown
└─ SKILL.md             说明与安装方法
```

`check_citations.py` 核心逻辑：

```python
import json, sys

def main():
    payload = json.loads(sys.stdin.buffer.read().decode("utf-8"))
    # 遍历 payload["papers"]，核查 title / authors / year / doi / arxivId / abstract
    # 向 stdout 输出 Markdown 表格与缺失项列表
    sys.stdout.write("### 引用元数据完整性核查\n...")
    return 0

if __name__ == "__main__":
    sys.exit(main())
```

安装与验证：

```powershell
# 1) 复制到数据目录（默认 %LOCALAPPDATA%\PaperLens，按实际数据目录调整）
Copy-Item -Recurse .\examples\skills\citation-check "$env:LOCALAPPDATA\PaperLens\skills\"

# 2) 在“系统设置 → 技能扩展”点击“重新扫描”，应看到来源为“应用数据目录”的“引用元数据完整性核查”

# 3) 单独测试脚本协议
'{"taskType":"single","papers":[{"title":"示例","authors":["张三"],"year":"2024","doi":"10.1000/x","abstract":"摘要"}]}' | python .\examples\skills\citation-check\check_citations.py
```

运行一次单篇分析后，结果详情或导出文档的“调用技能”中应包含“引用元数据完整性核查”，正文中的“原文依据索引/证据缺口”部分会参考其核对表。

## 8. prompt 模式技能编写要点

- 在 `SKILL.md` 正文（或 `prompt` 字段）中直接写“要模型额外执行的核查清单/输出要求”，如内置的 `benchmark-focus`、`evidence-audit`、`architecture-mapper`。
- 正文应简洁、可执行、与模板证据纪律一致（`[A]/[B]/[C]/[D]` 证据等级与原文位置）；超过 9000 字符会截断中段。
- 适合作为固定检查表的技能用 prompt 模式；需要读取外部文件、调用脚本、检索或做确定性计算的场景用 process 模式。

## 9. 与已安装 WorkBuddy skills 的兼容

- 应用会扫描 `%USERPROFILE%\.workbuddy-ai\skills\<folder>\` 与 `%USERPROFILE%\.codebuddy\skills\<folder>\`；只要目录含 `SKILL.md`（带 `---` front matter 的 `name`/`description`/`version`）或 `skill.json` 即被加载，来源标记为“用户已安装”。
- 已安装技能的 `name`/`description`/`tags` 或目录名命中论文阅读关键词时自动判定为论文阅读技能；未声明 `appliesTo` 时默认参与全部单篇与对比任务（按 `priority` 默认 50 排在内置技能之后）。
- 本机已验证可识别 `arxiv-reader`；如某个已安装技能并非论文阅读用途（例如写作、表格类），可在“系统设置”中关闭其开关（写入 `disabledSkillIds`），或关闭 `enableInstalledSkills`。

## 10. 故障排查

| 现象 | 排查 |
|---|---|
| 设置页看不到某技能 | 目录中需有 `skill.json` 或 `SKILL.md`；额外目录需加入“额外技能目录”后重新扫描；检查 `skill.json` 是否为合法 JSON（解析失败只记日志并跳过） |
| 技能未被调用 | 检查 `analysis.useSkills`、技能开关、`paperReading` 判定与 `appliesTo` 是否匹配当前模板（例如 `architecture-mapper` 仅模板二） |
| 结果中显示“未生效：xxx（…）” | 查看 `<数据目录>\logs\app-*.log` 中“技能未生效”一行；常见原因：未安装 Python、脚本抛异常（看 stderr 摘要）、超时、输出为空、未配置 command |
| 中文输出乱码 | process 模式已强制 UTF-8；脚本内部请使用 `sys.stdin.buffer`/UTF-8 读写文件 |
| 技能输出过长 | 单技能输出上限 16000 字符，中段截断；请让脚本输出精炼的核查表 |
