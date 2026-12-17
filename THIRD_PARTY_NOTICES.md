# Third-Party Notices

PaperLens 自身以 MIT 许可证发布（见根目录 `LICENSE`）。以下为随源码或发布包分发的第三方组件与内容的许可证说明。

## CCFA-Skills（默认提示词与技能编排来源）

- 项目：CCFA-Skills v0.13.0
- 来源：<https://github.com/mikubaka88/CCFA-Skills>
- 引用提交：`1789695887b62e2a04226e26ff5e127ec6212625`
- 许可证：MIT，`Copyright (c) 2026 Chaoyue Li`
- 随源码保留的原文与许可证：`src/PaperLens.Core/Resources/CcfaSkills/`（含 `LICENSE` 与 `ccfa-pack.json` 清单）
- 使用方式：PaperLens 将 CCFA-Skills 的审读、证据核验、实验设计与复现编排规则**改编编译**为内置默认模板（`Resources/Templates/*.md`）与默认追问/复现提示词（`Resources/Prompts/*.md`），并在分析结果中记录所用技能 ID；不把整个仓库原文注入每次模型请求。用户自定义模板/提示词保存在本地工作区，不会覆盖内置默认值。

## .NET 与 .NET MAUI / Windows App SDK

- 运行时与框架：.NET 8、.NET MAUI 8、Windows App SDK（MIT / Apache-2.0 等，详见各自发布包许可证）。

## PdfPig

- 用途：PDF 文本与版面解析（NU 包 `PdfPig` 0.1.8）。
- 许可证：Apache License 2.0。

## 其他 NuGet 依赖

- `System.Security.Cryptography.ProtectedData`、`System.Text.Encoding.CodePages`（MIT，Microsoft）。
- 完整依赖清单见 `docs/依赖清单.md`。
