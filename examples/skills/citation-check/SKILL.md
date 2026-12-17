# citation-check（process 模式示例技能）

本目录是 PaperLens「技能扩展机制」的可运行示例：`mode: "process"` 的外部进程技能。

## 文件说明

| 文件 | 作用 |
|---|---|
| `skill.json` | 技能清单：id、名称、适用范围、超时、命令入口等 |
| `check_citations.py` | 外部技能脚本：从 stdin 读取任务 JSON，向 stdout 输出 Markdown |
| `SKILL.md` | 本文档（process 模式不读取正文作为提示词，仅用于查看与维护说明） |

## 安装方法

任选其一：

1. **数据目录方式（推荐）**：把整个 `citation-check` 文件夹复制到数据目录的 `skills\` 下（默认 `%LOCALAPPDATA%\PaperLens\skills\`），例如
   `%LOCALAPPDATA%\PaperLens\skills\citation-check\`。
2. **额外目录方式**：把文件夹放到任意位置，在应用「设置 → 技能扩展 → 额外技能目录」中填入其上级目录路径（或直接编辑 `config.json` 的 `skills.extraRoots`）。

随后在「设置 → 技能扩展」点击「重新扫描」，列表中应出现来源为「应用数据目录」或「自定义目录」的 **引用元数据完整性核查**。

## 行为

- 匹配任务：`single:template1`、`single:template2`、`compare`；优先级 40，排在三个内置技能之后。
- 运行前提：系统 PATH 中存在 `python`（或设置环境变量 `PAPERLENS_PYTHON` 指向 python.exe）。缺少 Python 时该技能会记为“未生效”，不会阻断分析任务。
- 输出内容：逐篇列出标题、作者、年份、DOI、arXiv、摘要的识别情况（缺失项标注“缺失”），并给出 5 项元数据完整度评分。输出会被注入分析提示词，供模型在“原文依据索引 / 证据缺口”等章节引用。
- 若脚本非零退出、超时（30 秒）或输出为空，PaperLens 仅在结果元数据中记录“未生效：引用元数据完整性核查（原因）”，其余技能与主分析照常进行。

## 本地单独测试

```powershell
'{"taskType":"single","templateId":"template1","papers":[{"title":"示例论文","authors":["张三","李四"],"year":"2024","doi":"10.1000/xyz","arxivId":"","abstract":"示例摘要"}]}' | python check_citations.py
```
