# CCFA 提示词与技能包

> 对应版本：PaperLens 1.1.0
> 上游来源：<https://github.com/mikubaka88/CCFA-Skills>，版本 **v0.13.0**，commit `1789695887b62e2a04226e26ff5e127ec6212625`
> 许可证：MIT，`Copyright (c) 2026 Chaoyue Li`
> 相关源码：`src/PaperLens.Core/Services/CcfaPackService.cs`、`TemplateService.cs`、`scripts/build-ccfa-pack.py`

## 1. 归因与内置范围

从 v1.1.0 起，PaperLens 的默认提示词（模板一 / 模板二 / 多篇对比 / 3 套追问提示词）全部改编自 **CCFA-Skills v0.13.0** 的审读、证据、表达与复现实验设计编排规则，不再使用 v1.0.0 的自研模板口径。

- 上游仓库共 **18 个技能**、**30 个文件**（含 `SKILL.md` 与 `references/*.md`）及 `LICENSE`。源文件保留在源码仓库 `src/PaperLens.Core/Resources/CcfaSkills/` 作为来源与核对资料；程序集仅嵌入 `ccfa-pack.json` 清单与 `LICENSE`（`EmbeddedResource`），**不联网拉取，也不把 18 个原始技能文件嵌入程序集或释放到数据目录**。
- 归因文本同时写入 `THIRD_PARTY_NOTICES.md`、`LICENSE` 说明与界面“设置 → CCFA 提示词包”卡片。
- 澄清：内置的 CCFA 参考文件**不是**每次请求都注入的技能原文；应用只把改编后的规则编译进 6 份默认模板/提示词文件（`Templates/*.md`、`Prompts/*.md`）。运行时仅在 `<数据目录>\ccfa\` 释放 `ccfa-pack.json` 与 `LICENSE` 供查阅；18 个参考技能源文件保留在仓库，不嵌入、不释放、不注入。

## 2. 内置资源清单

| 路径（`src/PaperLens.Core/Resources/`） | 说明 |
|---|---|
| `Templates/template1.md` | 模板一 · 审读与证据核验（9 节，默认提示词） |
| `Templates/template2.md` | 模板二 · 审读与复现蓝图（12 节，含 Mermaid 架构图、阶段输入输出表、复现实验蓝图） |
| `Templates/compare.md` | 多篇对比报告（9 节） |
| `Prompts/followup-ask.md` | 追问（Ask）提示词 |
| `Prompts/followup-critique.md` | 批判审读（Critique）提示词 |
| `Prompts/followup-repro.md` | 复现实验设计（Repro）提示词（10 节结构，含“不得编造数值”） |
| `CcfaSkills/ccfa-pack.json` | 提示词包清单：版本、来源、commit、许可证、18 个技能、默认技能映射、30 个文件的大小与 SHA-256 |
| `CcfaSkills/LICENSE` | 上游 MIT 许可证原文 |
| `CcfaSkills/ccf-*/SKILL.md`、`ccf-*/references/*.md` | 18 个 CCFA 参考技能源文件（只读资料，保留在源码仓库，不嵌入程序集、不释放到磁盘） |
| `Updates/release_public.pem` | 应用内更新发布公钥（与 CCFA 无关，同处资源目录） |

## 3. 默认提示词与技能映射

`ccfa-pack.json` 的 `usedByDefaults`（`CcfaPackService.GetDefaultSkills(key)`）记录每个默认提示词所依据的 CCFA 技能：

| 默认提示词 | 键 | 使用的 CCFA 技能 | 记录位置 |
|---|---|---|---|
| 模板一 · 审读与证据核验 | `template1` | `ccf-humanization`、`ccf-common`、`ccf-paper-reviewer`、`ccf-integrity-auditor`、`ccf-experiment-designer` | 结果元数据 `ccfaSkills` |
| 模板二 · 审读与复现蓝图 | `template2` | 上述 5 个 + `ccf-research-engineer`、`ccf-visual-composer` | 结果元数据 `ccfaSkills` |
| 多篇对比 | `compare` | `ccf-humanization`、`ccf-common`、`ccf-paper-reviewer`、`ccf-integrity-auditor`、`ccf-experiment-designer` | 结果元数据 `ccfaSkills` |
| 追问 / 批判审读 / 复现设计 | `followup-ask` / `followup-critique` / `followup-repro` | 见上表；复现设计保存为独立结果时 `ccfaSkills` 记录 `followup-repro` 的 5 个技能 | 每轮注入的 `【分析结果元数据】` 含“默认提示词包：CCFA-Skills v0.13.0”；保存为结果时写入 `ccfaSkills` |

所有结果元数据额外记录 `ccfaPackVersion`（`0.13.0`）；导出文档与结果详情显示“默认提示词包：CCFA-Skills v0.13.0”。追问会话（`chat.json`）本身只保存消息与模式，不生成本地提示词副本。

## 4. 默认提示词结构速览

| 提示词 | 结构要点 |
|---|---|
| 模板一 | 共享前置（表达与证据基线）+ 审读视角（论文审读/实验设计）+ 输出格式；9 节：审读范围与材料核验、总体结论与关键理由、摘要/问题与贡献拆解、方法机制与主张—证据矩阵、实验/证明与可复核性、主要问题与严重程度、新颖性与相关工作定位、作者关键问题与复现要点、原文依据索引 |
| 模板二 | 共享前置 + 审读与工程视角（增加研究工程、可视化构图）；12 节：模板一 1–9 节 + **10 模型架构图（Mermaid）**、**11 各阶段输入输出与特征变化表**、**12 复现实验蓝图** |
| 对比 | 证据与表达基线 + 输出格式；9 节：对比范围与冻结的对比契约、总体对比结论、主张/问题与方法机制对齐、证据与实验可比性矩阵、关键差异与不可比项、问题与差异台账、置信度与可比性说明、研究启示与后续核验建议、原文依据索引 |
| 追问 `followup-ask` | 规则（来自 humanization/common/integrity-auditor）+ 输出要求；仅回答用户本轮问题，未联网检索 |
| 批判审读 `followup-critique` | 规则 + 概念/证据审读清单；指出主张、证据与表达上的弱点 |
| 复现实验设计 `followup-repro` | 规则 + 输出结构（“按需覆盖，不适用项写‘不适用’而非删除”）；10 节：复现目标与范围、约束与假设、主张—证据矩阵、代码与实现准备、基线与对照矩阵、主实验与消融、鲁棒性/效率与失败分析、训练配置与执行步骤、结果登记表与缺失值、执行优先级/风险与下一步 |

各文件的完整正文随程序集内嵌（`Templates/*.md` 会释放到数据目录 `templates\` 并可被同名文件覆盖；`Prompts/*.md` 不单独释放为磁盘文件，可在源码或界面模板预览/追问面板说明中查看）。

## 5. 编译与维护流程

`scripts/build-ccfa-pack.py` 用于生成或核对清单：

```powershell
# 核对 ccfa-pack.json 是否与磁盘文件一致（CI 可用，不一致退出码 1）
python scripts\build-ccfa-pack.py --check

# 重新生成清单（更新文件哈希/大小）
python scripts\build-ccfa-pack.py

# 刷新远端版本信息（需网络）
python scripts\build-ccfa-pack.py --refresh-remote
```

升级 CCFA-Skills 版本的步骤：
1. 用新版本文件替换 `src/PaperLens.Core/Resources/CcfaSkills/` 下的 18 个技能目录与 `LICENSE`；
2. 运行 `python scripts\build-ccfa-pack.py --version <新版本> --commit <新sha>`；
3. 按新规则更新 `Resources/Templates/*.md`、`Resources/Prompts/*.md` 与 `CcfaPackService` 常量；
4. 运行冒烟测试（`[9]` 相关断言会核对 `CcfaPackService.Instance.PackLabel` 与资源内容）。

> 清单文件必须保持合法 JSON 并以换行结尾（`--check` 会校验）。

## 6. 运行时释放与目录

| 位置 | 内容 | 写入时机 |
|---|---|---|
| `<数据目录>\ccfa\ccfa-pack.json` | 提示词包清单副本（来源、版本、技能映射、文件哈希） | 每次启动/工作区切换后检查缺失则释放 |
| `<数据目录>\ccfa\LICENSE` | CCFA-Skills MIT 许可证原文 | 同上 |
| `<数据目录>\templates\` | `template1.md`、`template2.md`、`compare.md` 当前生效版本 | 首次启动或缺失时释放内嵌默认；**已存在不覆盖** |
| `<数据目录>\builtin-skills\` | 旧版内置技能释放目录（v1.1.0 起不再写入，旧目录会被清理） | 启动时清理 v1.0.0 遗留目录 |

## 7. 模板迁移、覆盖与恢复默认

### 7.1 v1.0.0 → v1.1.0 自动迁移

`TemplateService.LegacyV1Hashes` 记录了 v1.0.0 三份默认模板（`template1.md` / `template2.md` / `compare.md`）的内容哈希：

- 升级后首次启动时，若数据目录中的同名模板哈希与旧默认一致，自动备份为 `<name>.v1-backup.md` 并替换为 CCFA 新默认。
- 若用户已自行修改过模板（哈希与旧默认不同），**不改动用户文件**，界面“设置 → CCFA 提示词包”会提示当前为自定义内容，可点击“恢复默认”。
- 数据目录中不存在的模板文件直接释放 CCFA 新默认。

### 7.2 用户覆盖

- 直接编辑 `<数据目录>\templates\template1.md` 等文件即覆盖内嵌默认，下次分析生效（无需重启）。
- `TemplateService.GetStatus(id)` 返回 `TemplateStatus`（当前是否默认/自定义、备份文件名等），供设置页显示。

### 7.3 恢复默认

- 在“设置 → CCFA 提示词包”点击各模板旁的“恢复默认”：若当前为自定义内容，先备份为 `<name>.custom-backup-yyyyMMddHHmmss.md`，再写入内嵌 CCFA 默认。
- 其他方式：删除数据目录中的对应 `.md` 文件并重启，会重新释放默认版本。

## 8. 旧 v1.0.0 内置技能的处理

v1.0.0 的 3 个内置技能 `builtin.benchmark-focus`（数据集与基准对齐核查）、`builtin.evidence-audit`（实证核验与开源审查）、`builtin.architecture-mapper`（架构图与张量流重绘）在 v1.1.0 已移除：

- 源码 `Resources/Skills/` 三个目录已删除；
- 启动/扫描时若 `<数据目录>\builtin-skills\` 存在对应旧目录，自动清理（只删除该目录下这三个内置 Id 的旧释放目录，不触碰用户 `skills\` 目录）；
- 原技能承担的核查清单已内置进 CCFA 版默认模板（证据等级、真实性核验、消融对照、Mermaid 架构图与阶段输入输出表等章节）；
- 用户仍可通过 `skills\`、`extraRoots` 或本机已安装技能叠加自己的 prompt / process 技能（见 `docs/Skills扩展指南.md`）。

## 9. 界面入口

“设置 → CCFA 提示词包”卡片显示：

- 包名与版本（`CCFA-Skills v0.13.0`）、来源仓库、commit、许可证与版权行；
- 18 个参考技能列表与默认提示词的技能映射说明；
- 各默认模板当前状态（默认 / 自定义）与“恢复默认”按钮；
- “打开 ccfa 目录”入口。
