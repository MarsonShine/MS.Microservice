# 文档站如何收录和发布文章

[项目首页](https://marsonshine.github.io/MS.Microservice/) 和 [文档中心](https://marsonshine.github.io/MS.Microservice/docs/) 都提供按主题展开的完整目录。搜索可以直接定位正文标题。原来的[项目说明](../README.md)和[知识图谱与学习路径](README.md)各有独立入口。

## 从 Jekyll 手工索引到全仓目录

| 环节 | 本项目原站 | Books 的做法 | 本项目当前构建 |
| --- | --- | --- | --- |
| 发现文章 | GitHub Pages 从 master 根目录运行 Jekyll，目录和文章间的关系依赖作者手写的索引 | 从 README 里的主题声明和主题目录发现文章，保留人工安排的阅读顺序 | 从 Git 跟踪清单发现读者文档，涵盖知识文章、组件包、Lab、示例、决策和验收记录 |
| 首页与导航 | `README.md` 与 `docs/README.md` 分别维护入口，模块目录里的新笔记容易遗漏 | MkDocs Material 的首页、侧栏和搜索共用投影结果 | 两个首页与侧栏共用同一分类，归档按主题分组，所有文章进入全文索引 |
| 链接 | 网页保留源码相对路径时，行号、大小写或更名都可能使链接失效 | 保留主题相对路径，检查首页指向的产物 | 文档指向 Pages 的 HTML，源码指向对应提交的 GitHub 文件及行号，图片按正文引用发布 |
| 发布 | GitHub 的分支型 Pages 构建 | PR 上构建验收，master 上部署 Actions artifact | PR 运行全站验收，master 或手动运行部署通过验收的同一份产物 |

## 新增或移动一篇文章

把 Markdown 放在内容所属目录，并加入 Git。文件的第一个一级标题用作文章名称。目录、模块名和少量专题规则决定分类；新增文件会在下一次构建中出现。独立模块的技术说明留在模块内，无需再复制进根 `docs/`。仓库自动化指令、隐藏工具目录和未跟踪的构建输出不进入读者目录。[分类规则](../build/docs_site/catalog.py) · [源文件投影与链接处理](../build/docs_site/publish.py)

正文使用相对于 Markdown 原文件的链接。指向另一个 Markdown 时使用它的文件路径，指向源码时可以保留 `#L行号`。仓库里应同时保留被引用的本地图片。移动文件时也要更新引用它的正文。历史提交的 GitHub 链接仍指向该历史版本。

## 本地构建与发布验收

在仓库根目录运行：

```shell
python -m pip install -r build/docs_site/requirements.txt
python -m mkdocs build --strict
python build/docs_site/check_site.py artifacts/docs-site
```

本地可以用 `python -m mkdocs serve` 预览。生产目录位于 `artifacts/docs-site/`，站点挂载前缀为 `/MS.Microservice/`。验收脚本独立读取 Git 清单，检查两个首页的正文是否直接链接每篇文章，搜索是否收录它们，以及所有渲染页面的本地链接、片段和图片能否解析。[验收脚本](../build/docs_site/check_site.py)

首次构建会从 npm 获取固定版本的 Mermaid，校验 SHA-512 后缓存至 `artifacts/docs-deps/`。有图的页面从本站加载脚本，阅读时无需访问外部 CDN。发布产物中的 `publication.json` 记录源提交和文章路由，可用来确认线上版本。

GitHub 的 **Settings → Pages → Source** 选择 **GitHub Actions**。合入 master 后，工作流先构建并验收，再上传静态站点。也可以在 Actions 的 **Publish documentation** 中手动运行。个人博客和 Books 各自独立部署。[发布工作流](../.github/workflows/pages.yml)
