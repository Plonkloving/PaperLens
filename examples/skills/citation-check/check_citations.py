#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""PaperLens process 模式示例技能：引用元数据完整性核查。

协议：
  - 从 stdin 读取 UTF-8 编码的任务 JSON（见 docs/Skills扩展指南.md）；
  - 向 stdout 输出 Markdown 文本（由 PaperLens 注入分析提示词）；
  - 退出码 0 表示成功，非 0 表示失败（stderr 摘要会记录到任务/结果的“技能未生效”提示中）。

本脚本仅依赖 Python 3 标准库，不读取网络、不写入任何文件。
"""

import json
import sys


def has_value(v):
    return bool(str(v).strip()) if v is not None else False


def cell(v, limit=48):
    s = str(v).strip() if v is not None else ""
    if not s:
        return "缺失"
    s = s.replace("|", "\\|").replace("\r", " ").replace("\n", " ")
    return s if len(s) <= limit else s[: limit - 1] + "…"


def main():
    raw = sys.stdin.buffer.read().decode("utf-8", errors="replace").strip()
    if not raw:
        print("未从 stdin 读取到任务 JSON。", file=sys.stderr)
        return 2
    try:
        payload = json.loads(raw)
    except json.JSONDecodeError as exc:
        print("任务 JSON 解析失败：%s" % exc, file=sys.stderr)
        return 2

    papers = payload.get("papers") or []
    if not papers:
        titles = payload.get("paperTitles") or []
        if not titles:
            print("任务中不包含任何论文信息。", file=sys.stderr)
            return 2
        papers = [{"title": t} for t in titles]

    task = payload.get("taskType", "single")
    lines = [
        "### 引用元数据完整性核查（process 技能示例）",
        "",
        "任务类型：`%s`；涉及论文 %d 篇。下表仅依据导入解析得到的元数据，不替代对原文首页与出版页面的核对。" % (task, len(papers)),
        "",
        "| # | 标题 | 作者 | 年份 | DOI | arXiv | 摘要 | 完整度 |",
        "|---|---|---|---|---|---|---|---|",
    ]

    gaps = []
    for i, p in enumerate(papers, 1):
        title = p.get("title") or ""
        authors = p.get("authors") or []
        if isinstance(authors, list):
            authors_text = ", ".join(str(a).strip() for a in authors if str(a).strip())
        else:
            authors_text = str(authors)
        year = p.get("year") or ""
        doi = p.get("doi") or ""
        arxiv = p.get("arxivId") or ""
        abstract = p.get("abstract") or ""

        flags = [has_value(title), has_value(authors_text), has_value(year), has_value(doi) or has_value(arxiv), has_value(abstract)]
        score = sum(1 for f in flags if f)

        missing = []
        if not flags[0]:
            missing.append("标题")
        if not flags[1]:
            missing.append("作者")
        if not flags[2]:
            missing.append("年份")
        if not flags[3]:
            missing.append("DOI/arXiv")
        if not flags[4]:
            missing.append("摘要")
        if missing:
            gaps.append("- 第 %d 篇（%s）缺少：%s" % (i, cell(title, 30), "、".join(missing)))

        lines.append(
            "| %d | %s | %s | %s | %s | %s | %s | %d/5 |"
            % (i, cell(title), cell(authors_text), cell(year), cell(doi), cell(arxiv), cell(abstract), score)
        )

    lines.append("")
    if gaps:
        lines.append("#### 需在原文或出版页面补充核验的元数据")
        lines.extend(gaps)
    else:
        lines.append("全部论文的引用元数据均已在导入解析阶段识别；仍建议对照原文首页复核 DOI/arXiv 编号与作者顺序。")
    lines.append("")
    lines.append("> 说明：本输出由 `examples/skills/citation-check/check_citations.py` 生成，用于演示 PaperLens process 模式技能的 stdin/stdout 调用协议。")

    sys.stdout.write("\n".join(lines) + "\n")
    return 0


if __name__ == "__main__":
    sys.exit(main())
