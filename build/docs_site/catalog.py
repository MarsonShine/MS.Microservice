"""Build the reader's catalog from the publisher's canonical Markdown inventory."""

from collections import Counter, defaultdict
from html import escape
from pathlib import PurePosixPath
import posixpath
import re
from urllib.parse import quote


SECTIONS = {
    "start": "入门与示例",
    "modules": "模块手册",
    "topics": "架构与技术专题",
    "engineering": "工程维护",
    "archive": "验收归档",
}
HOME_LINKS = {
    "docs/Getting-Started.md": "运行参考服务",
    "docs/Architecture-Overview.md": "了解项目架构",
    "docs/labs/README.md": "从六个实验入手",
    "docs/README.md": "按学习路径阅读",
}
READING_ORDER = {
    "阅读与运行": 0, "递进实验": 1, "生产参考服务": 2, "Lab 宿主示例": 3, "AI 示例": 4,
    "组件接入与跨模块使用": 0,
}
PUBLISHED_PATHS = {"README.md": "project.md", "docs/README.md": "docs/guide.md"}
FOLDER_TOPICS = {
    "basic-concept": "领域建模与应用层",
    "bigdata": "数据库与存储",
    "consul": "服务通信与治理",
    "diagnosis": "可观测与诊断",
    "distribution-database": "数据库与存储",
    "distribution-lock": "分布式协调",
    "grpc": "服务通信与治理",
    "k8s": "云原生与部署",
    "load-balance": "服务通信与治理",
    "mq": "消息队列",
    "observable-system": "可观测与诊断",
    "patterns-of-distributed-systems": "分布式系统模式",
    "postgresql": "数据库与存储",
    "service-mesh": "服务通信与治理",
}
# Older topical articles live directly in docs/; newer subject directories group automatically.
ARTICLE_GROUPS = {
    "领域建模与应用层": (
        "Anemic-Domain-Model", "Context-Bounded", "Domain-Command-Patterns-Handlers",
        "Domain-Command-Validation", "Enumeration", "Infrastructure-Ignorance",
        "Persistence-Ignorance", "Replace-Throw-Exception-With-Notification",
        "SeedWork", "Separated-Interface", "ValueObject",
    ),
    "分布式协调": ("CAP-Theorem", "Eventual-Consistency", "How-To-Do-Distributed-Locking"),
    "数据库与存储": ("Data-Partition", "Data-Volume-And-Latency-Unit", "Erasure-Coding",
                 "PostgreSQL-EF-Core-Baseline-Migrations", "Reporting-Database"),
    "云原生与部署": ("Clos-Topology", "Container-VMs-Docker", "Deployment-Stratege", "Serverless Architectures"),
    "消息队列": ("Messaging-Inbox-Outbox-With-Wolverine", "MassTransit-QuicklyStart"),
    "身份与访问控制": ("LDAP", "Password-Hashing-With-IPasswordHasher"),
}
ARTICLE_TOPICS = {stem: topic for topic, stems in ARTICLE_GROUPS.items() for stem in stems}


def _archive_group(task: str) -> str:
    dated = re.match(r"T-(\d{4})(\d{2})\d{2}-", task)
    if dated:
        return f"专项验收 · {dated[1]} 年 {dated[2]} 月"
    batch = re.match(r"T-B(\d+)-", task)
    if batch:
        return f"模块审查 · 第 {batch[1]} 批"
    if task.startswith("CODE-"):
        return "代码审查与优化切片"
    if task.startswith(("DOTNET", "NET11", "PROJECT-")):
        return "运行时升级与工程布局"
    if task.startswith(("ARRAY-", "CORE-", "THREADING-", "PROCESS-", "EXECUTION-")):
        return "基础库、并发与进程"
    if task.startswith(("CACHING-", "IDEMPOTENCY-", "MESSAGING-", "PERSISTENCE-", "TASKS-", "EVENTBUS-")):
        return "缓存、持久化与消息"
    if task.startswith(("AUDIO-", "CSV-", "DOCUMENTS-", "EVENTSOURCING-EXCEL-", "MEDIA-", "NOTIFICATIONS-")):
        return "文档、多媒体与检索"
    return "服务集成与其他验收"


def _group(path: PurePosixPath) -> tuple[str, str]:
    parts = path.parts
    root, folder = parts[0], parts[1] if len(parts) > 1 else ""
    if root == "docs" and folder == "labs":
        return "start", "递进实验"
    if str(path) in HOME_LINKS or str(path) == "README.md":
        return "start", "阅读与运行"
    if root == "samples":
        return "start", {"Reference": "生产参考服务", "Lab": "Lab 宿主示例", "AI": "AI 示例"}.get(folder, folder)
    if root.startswith("MS.Microservice.") or root == "src":
        project = folder if root == "src" else root
        return "modules", project.removeprefix("MS.Microservice.").split(".")[0]
    if root == "benchmarks":
        return "engineering", "性能基准"
    if root != "docs":
        return "engineering", "构建与仓库工具"
    if folder == "validation":
        return "archive", _archive_group(parts[2]) if len(parts) >= 4 else "验收索引"
    if folder == "history":
        return "archive", "历史快照"
    if folder == "components":
        return "modules", "组件接入与跨模块使用"
    if folder == "decisions":
        return "engineering", "架构决策"
    if folder == "tasks" or path.stem in {"status", "worktree-handoff", "harness", "framework-optimization-roadmap", "Files-DataTransfer-TODO"}:
        return "engineering", "任务、路线图与维护流程"
    if path.stem.startswith(("NET11-", "Dependency-Baseline")) or "performance-review-" in path.stem:
        return "engineering", "升级与性能评估"
    if path.stem == "array-buffer-writer":
        return "topics", ".NET 运行时与性能"
    return "topics", FOLDER_TOPICS.get(folder, ARTICLE_TOPICS.get(path.stem, "微服务架构与工程实践"))


def _title(path: PurePosixPath, heading: str) -> str:
    title = " ".join(heading.split()) or path.stem
    if path.parts[:2] == ("docs", "validation") and len(path.parts) >= 4:
        task = path.parts[2]
        if title.casefold() in {"summary", "task", "readme", "当前任务"}:
            title = "任务记录" if path.stem == "task" else "验收记录"
        return f"{task} · {title}"
    if path.name.casefold() == "readme.md":
        if str(path) == "README.md":
            return "项目说明与构建方式"
        if str(path) == "docs/README.md":
            return "知识图谱与推荐学习路径"
        owner = path.parent.name.removeprefix("MS.Microservice.")
        if title.casefold() in {"readme", "index", "概述", "说明"}:
            return f"{owner} 使用说明"
        if path.parts[0] in {"src", "samples", "benchmarks"} or path.parts[0].startswith("MS.Microservice."):
            return title if owner.casefold() in title.casefold() else f"{owner} · {title}"
    return title


def _link(label: str, target: str, home_dir: str) -> str:
    # Markdown labels may themselves contain brackets or literal HTML from an article heading.
    text = escape(label, quote=False).replace("\\", "\\\\").replace("[", r"\[").replace("]", r"\]")
    return f"[{text}]({quote(posixpath.relpath(target, home_dir or '.'), safe='/')})"


def build_catalog(pages: dict[str, str], home_source: str) -> tuple[str, list]:
    if home_source not in {"index.md", "docs/index.md"}:
        raise ValueError(f"Unexpected catalog source: {home_source}")
    home_dir = posixpath.dirname(home_source)
    groups = {section: defaultdict(list) for section in SECTIONS}
    for source, heading in sorted(pages.items()):
        if source in {"index.md", "docs/index.md"}:
            continue
        page = PurePosixPath(source)
        section, group = _group(page)
        groups[section][group].append((page, _title(page, heading)))

    lines = ["# MS.Microservice 文档中心", "",
             "从参考服务和 Lab 开始，按组件查接入方式，或按主题阅读架构与工程笔记。", ""]
    shortcuts = [_link(label, PUBLISHED_PATHS.get(source, source), home_dir)
                 for source, label in HOME_LINKS.items() if source in pages]
    if shortcuts:
        lines.extend([" · ".join(shortcuts), ""])
    lines.extend(['<label for="__search" class="md-button">搜索文档</label>', "",
                  " · ".join(f"[{label}](#{key})" for key, label in SECTIONS.items() if groups[key]), ""])
    nav = [{"首页": "index.md"}]
    for section, title in SECTIONS.items():
        if not groups[section]:
            continue
        lines.extend([f"## {title} {{#{section}}}", ""])
        section_nav = []
        for group in sorted(groups[section], key=lambda name: (READING_ORDER.get(name, 99), name)):
            entries = groups[section][group]
            entries.sort(key=lambda item: (item[0].name.casefold() != "readme.md", str(item[0]).casefold()))
            counts = Counter(label for _, label in entries)
            lines.extend(['<details markdown="1">', f"<summary>{escape(group)}（{len(entries)} 篇）</summary>", ""])
            articles = []
            for page, label in entries:
                if counts[label] > 1:
                    label = f"{label}（{page}）"
                target = PUBLISHED_PATHS.get(str(page), str(page))
                articles.append({label: target})
                lines.append("- " + _link(label, target, home_dir))
            lines.extend(["", "</details>", ""])
            section_nav.append({group: articles})
        nav.append({title: section_nav})
    return "\n".join(lines), nav
