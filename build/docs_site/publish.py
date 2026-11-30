"""Project tracked reader documentation without copying source trees into Pages."""
from __future__ import annotations

import base64
import hashlib
import io
import json
import posixpath
import re
import shutil
import subprocess
import sys
import tarfile
from pathlib import Path, PurePosixPath
from urllib.parse import quote, unquote, urlsplit, urlunsplit
from urllib.request import urlopen

from bs4 import BeautifulSoup
from mkdocs.structure.files import File, InclusionLevel
from mkdocs.exceptions import ConfigurationError

sys.path.insert(0, str(Path(__file__).resolve().parent))
from catalog import build_catalog

ROOT = Path(__file__).resolve().parents[2]
MOUNT = "/MS.Microservice/"
IMAGES = {".png", ".jpg", ".jpeg", ".gif", ".svg", ".webp", ".avif", ".bmp", ".ico"}
RELOCATED = {"README.md": "project.md", "docs/README.md": "docs/guide.md"}
HOMES = {"index.md", "docs/index.md"}
MERMAID = "mermaid-11.12.0.tgz"
MERMAID_DIGEST = "ZudVx73BwrMJfCFmSSJT84y6u5brEoV8DOItdHomNLz32uBjNrelm7mg95X7g+C6UoQH/W6mBLGDEDv73JdxBg=="
MERMAID_JS = "assets/vendor/mermaid.min.js"


def tracked_files():
    names = subprocess.check_output(["git", "-C", str(ROOT), "ls-files", "-z"])
    return {item.decode("utf-8") for item in names.split(b"\0") if item}


def reader_document(name):
    parts = PurePosixPath(name).parts
    return (name.lower().endswith(".md") and not any(p.startswith(".") for p in parts)
            and parts[-1].lower() not in {"agents.md", "claude.md"})


def title_of(text, name):
    match = re.search(r"^#\s+(.+?)\s*#*\s*$", text, re.MULTILINE)
    return match.group(1).strip() if match else PurePosixPath(name).stem


def on_config(config):
    global tracked, directories, sources, redirects, titles, homes, assets, revision
    tracked = tracked_files()
    directories = {str(parent) for name in tracked for parent in PurePosixPath(name).parents}
    revision = subprocess.check_output(["git", "-C", str(ROOT), "rev-parse", "HEAD"], text=True).strip()
    sources = {name: (ROOT / name).read_text(encoding="utf-8-sig")
               for name in sorted(tracked) if reader_document(name)}
    titles = {name: title_of(text, name) for name, text in sources.items()}
    homes = {}
    for home in sorted(HOMES):
        homes[home], nav = build_catalog(titles, home)
    config.nav = nav
    redirects = {}
    assets = set()
    return config


def on_files(files, config):
    destinations = {File.generated(config, home, content=text).dest_uri: home for home, text in homes.items()}
    for name, text in sources.items():
        path = RELOCATED.get(name, name)
        file = File.generated(config, path, content=text)
        if file.dest_uri in destinations:
            raise ConfigurationError(f"{name} and {destinations[file.dest_uri]} resolve to {file.dest_uri}")
        destinations[file.dest_uri] = name
        files.append(file)
        redirects[name] = file.dest_uri
    for name, text in homes.items():
        files.append(File.generated(config, name, content=text, inclusion=InclusionLevel.INCLUDED))
    return files


def repository_url(path, original):
    kind = "tree" if path in directories else "blob"
    return urlunsplit(("https", "github.com",
                       f"/MarsonShine/MS.Microservice/{kind}/{revision}/{quote(path)}",
                       original.query, original.fragment))


def rewrite(link, output):
    original = urlsplit(link)
    path = unquote(original.path)
    if not path or link.startswith("//"):
        return link
    repo_prefix = "/MarsonShine/MS.Microservice/"
    if original.netloc.lower() == "github.com" and path.lower().startswith(repo_prefix.lower()):
        kind, _, tail = path[len(repo_prefix):].partition("/")
        branch, _, candidate = tail.partition("/")
        if kind not in {"blob", "tree"} or branch != "master" or candidate not in sources:
            return link
    elif ((original.netloc.lower() == "marsonshine.github.io" or not original.netloc)
          and path.startswith(MOUNT)):
        candidate = path[len(MOUNT):]
        if candidate in {"", "index.html", "docs/", "docs/index.html"}:
            target = "docs/index.html" if candidate.startswith("docs/") else "index.html"
            return urlunsplit(("", "", posixpath.relpath(target, posixpath.dirname(output) or "."),
                               original.query, original.fragment))
    elif original.scheme or original.netloc or path.startswith("/"):
        return link
    else:
        candidate = posixpath.normpath(posixpath.join(posixpath.dirname(output), path))

    if candidate in redirects:
        target = redirects[candidate]
    elif candidate in tracked and PurePosixPath(candidate).suffix.lower() in IMAGES:
        assets.add(candidate)
        target = candidate
    elif candidate.rstrip("/") + "/README.md" in redirects:
        target = redirects[candidate.rstrip("/") + "/README.md"]
    elif candidate in tracked or candidate in directories:
        return repository_url(candidate, original)
    else:
        # MkDocs has already converted regular Markdown links to their final HTML URLs.
        return link
    return urlunsplit(("", "", quote(posixpath.relpath(target, posixpath.dirname(output) or ".")),
                       original.query, original.fragment))


def on_page_content(html, page, **kwargs):
    document = BeautifulSoup(html, "html.parser")
    for tag, attribute in (("a", "href"), ("img", "src"), ("source", "src")):
        for element in document.find_all(tag, attrs={attribute: True}):
            element[attribute] = rewrite(element[attribute], page.file.dest_uri)
    if page.file.src_uri == "docs/guide.md":
        diagram = document.select_one("pre.mermaid")
        if diagram:
            region = document.new_tag("div", attrs={"class": "knowledge-map", "role": "region",
                                      "aria-label": "可滚动的微服务知识图谱", "tabindex": "0"})
            diagram.wrap(region)
            caption = document.new_tag("p")
            caption.string = "可在图中上下和左右滚动，查看各主题下的文章。"
            region.insert_before(caption)
    if document.select_one(".mermaid"):
        # Load before Material's bundle, which would otherwise fetch Mermaid from a CDN.
        script = document.new_tag("script", src=posixpath.relpath(MERMAID_JS, posixpath.dirname(page.file.dest_uri) or "."))
        document.append(script)
    return str(document)


def publish_mermaid(destination):
    cache = ROOT / "artifacts/docs-deps" / MERMAID
    if cache.is_file():
        data = cache.read_bytes()
    else:
        with urlopen("https://registry.npmjs.org/mermaid/-/" + MERMAID, timeout=90) as response:
            data = response.read()
    if hashlib.sha512(data).digest() != base64.b64decode(MERMAID_DIGEST):
        raise ConfigurationError(f"Mermaid package checksum mismatch: {cache}")
    if not cache.is_file():
        cache.parent.mkdir(parents=True, exist_ok=True)
        cache.write_bytes(data)
    (destination / MERMAID_JS).parent.mkdir(parents=True, exist_ok=True)
    with tarfile.open(fileobj=io.BytesIO(data), mode="r:gz") as package:
        for source, target in (("package/dist/mermaid.min.js", MERMAID_JS),
                               ("package/LICENSE", "assets/vendor/mermaid-LICENSE.txt")):
            (destination / target).write_bytes(package.extractfile(source).read())


def on_post_build(config):
    destination = Path(config.site_dir)
    # Existing .md bookmarks still download the original Markdown, while site links
    # always lead to the rendered article. Publish only images used by the articles.
    for name in sorted(assets | sources.keys()):
        target = destination / name
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(ROOT / name, target)
    (destination / ".nojekyll").touch()
    publish_mermaid(destination)
    (destination / "publication.json").write_text(
        json.dumps({"revision": revision, "pages": redirects}, ensure_ascii=False) + "\n", encoding="utf-8")
