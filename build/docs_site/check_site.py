"""Check the rendered Pages site against the repository's independent document inventory."""

import argparse
import json
import posixpath
import re
import subprocess
import sys
from html.parser import HTMLParser
from pathlib import Path, PurePosixPath
from urllib.parse import quote, unquote, urljoin, urlsplit


ROOT = Path(__file__).resolve().parents[2]
SITE = "https://marsonshine.github.io/MS.Microservice/"
BASE = urlsplit(SITE)
HOME_PAGES = ("index.html", "docs/index.html")
LINE_NUMBER = re.compile(r"L\d+(?:-L?\d+)?", re.IGNORECASE)
REFRESH = re.compile(r"\s*[\d.]+\s*;\s*url\s*=\s*(.+?)\s*$", re.IGNORECASE)


def document_routes():
    tracked = subprocess.check_output(["git", "ls-files", "-z", "--", "*.md"], cwd=ROOT)
    routes = {}
    for name in tracked.decode("utf-8").split("\0"):
        if not name:
            continue
        path = PurePosixPath(name)
        if any(part.startswith(".") for part in path.parts) or path.name in {"AGENTS.md", "CLAUDE.md"}:
            continue
        if name == "README.md":
            route = "project.html"
        elif name == "docs/README.md":
            route = "docs/guide.html"
        elif path.name == "README.md":
            route = str(path.with_name("index.html"))
        else:
            route = str(path.with_suffix(".html"))
        if route in routes or route in HOME_PAGES:
            raise ValueError(f"document route collision: {name} -> {route}")
        routes[route] = name
    return routes


class RenderedPage(HTMLParser):
    def __init__(self):
        super().__init__(convert_charrefs=True)
        self.anchors = set()
        self.links = set()
        self.article_links = set()
        self.has_article = False
        self.articles = []
        self.redirect = None

    def handle_starttag(self, tag, attributes):
        attrs = dict(attributes)
        if tag == "article":
            content = "md-content__inner" in (attrs.get("class") or "").split()
            self.articles.append(content)
            self.has_article |= content
        for key in ("id", "name") if tag == "a" else ("id",):
            if attrs.get(key):
                self.anchors.add(attrs[key])
        for key in ("href", "src"):
            if attrs.get(key) is not None:
                self.links.add((tag, key, attrs[key]))
        if tag == "a" and any(self.articles) and "download" not in attrs and attrs.get("href") is not None:
            self.article_links.add(attrs["href"])
        if tag == "meta" and (attrs.get("http-equiv") or "").lower() == "refresh":
            match = REFRESH.fullmatch(attrs.get("content") or "")
            self.redirect = match[1].strip("\"'") if match else ""

    def handle_endtag(self, tag):
        if tag == "article" and self.articles:
            self.articles.pop()


def local_target(source, raw, files):
    """Return (site file, decoded fragment), or None for an off-site/non-HTTP reference."""
    address = urlsplit(raw)
    if address.scheme and address.scheme.lower() not in {"http", "https"}:
        return None
    target = urlsplit(urljoin(SITE + quote(source), raw))
    if target.netloc.lower() != BASE.netloc:
        return None
    path = unquote(target.path)
    if path == BASE.path.rstrip("/"):
        path += "/"
    path = posixpath.normpath(path) + ("/" if path.endswith("/") else "")
    if not path.startswith(BASE.path):
        if address.netloc:
            # An absolute link can intentionally visit the author's blog or another Pages project.
            return None
        raise ValueError("relative link leaves the project site")
    relative = path[len(BASE.path):]
    if not relative or relative.endswith("/"):
        relative += "index.html"
    elif relative not in files and relative + "/index.html" in files:
        relative += "/index.html"
    return relative, unquote(target.fragment).partition(":~:text=")[0]


def audit(directory):
    documents = document_routes()
    if not documents:
        raise ValueError("the Git document inventory is empty")
    files = {p.relative_to(directory).as_posix() for p in directory.rglob("*") if p.is_file()}
    pages = {}
    for name in sorted(files):
        if name.lower().endswith((".html", ".htm")):
            page = RenderedPage()
            page.feed((directory / name).read_text(encoding="utf-8"))
            page.close()
            pages[name] = page

    errors = set()
    markdown_files = set(documents.values())
    for missing in markdown_files - files:
        errors.add(f"missing legacy Markdown download: {missing}")
    for route in documents.keys() | set(HOME_PAGES):
        if route not in pages or not pages[route].has_article or pages[route].redirect is not None:
            errors.add(f"missing rendered Material article: {route}")

    # Search, sidebar and footer links are ordinary links, but do not count as homepage body navigation.
    for home in HOME_PAGES:
        reached = set()
        if home in pages:
            for raw in pages[home].article_links:
                try:
                    link = local_target(home, raw, files)
                except ValueError:
                    continue  # The full link check below reports the source and address.
                if link:
                    reached.add(link[0])
        for missing in documents.keys() - reached:
            errors.add(f"{home} article lacks a direct link to {missing}")

    redirects = {}
    for source, page in pages.items():
        for tag, attr, raw in page.links:
            try:
                target = local_target(source, raw, files)
                if target is None:
                    continue
                name, fragment = target
                if attr == "src" and not raw.strip():
                    raise ValueError("empty resource URL")
                if LINE_NUMBER.fullmatch(fragment) and name not in pages:
                    raise ValueError("source line links must use a GitHub blob URL")
                if name not in files:
                    raise ValueError(f"missing file {name}")
                if tag == "a" and raw in page.article_links and name in markdown_files:
                    raise ValueError("article link opens raw Markdown instead of the rendered page")
                if tag == "img" and attr == "src" and name in pages:
                    raise ValueError("image source points to an HTML page")
                if name in pages and fragment and fragment.lower() != "top" and fragment not in pages[name].anchors:
                    raise ValueError(f"missing HTML anchor {name}#{fragment}")
            except ValueError as exc:
                errors.add(f"{source}: <{tag} {attr}={raw!r}>: {exc}")
        if page.redirect is not None:
            try:
                target = local_target(source, page.redirect, files)
                if not page.redirect or not target or target[0] not in pages:
                    raise ValueError("redirect must name an existing site page")
                redirects[source] = target[0]
                if target[1] and target[1] not in pages[target[0]].anchors:
                    raise ValueError("missing redirect fragment")
            except ValueError as exc:
                errors.add(f"{source}: meta refresh {page.redirect!r}: {exc}")
    for source in redirects:
        seen = set()
        target = source
        while target in redirects and target not in seen:
            seen.add(target)
            target = redirects[target]
        if target in seen or not pages[target].has_article:
            errors.add(f"{source}: redirect chain does not reach a rendered article")

    indexed = set()
    index = directory / "search" / "search_index.json"
    if not index.is_file():
        errors.add("missing search/search_index.json")
    else:
        entries = json.loads(index.read_text(encoding="utf-8"))["docs"]
        for entry in entries:
            location = entry["location"]
            try:
                target = local_target("index.html", location, files)
                if not target or target[0] not in pages:
                    raise ValueError("search result must name a site page")
                name, fragment = target
                if fragment and fragment not in pages[name].anchors:
                    raise ValueError("search result fragment is missing")
                indexed.add(name)
            except ValueError as exc:
                errors.add(f"search index: {location!r}: {exc}")
        for missing in documents.keys() - indexed:
            errors.add(f"search index lacks {missing}")

    print(f"{len(documents)} Git documents, {len(pages)} HTML files, {len(redirects)} redirects, "
          f"{len(documents.keys() & indexed)} documents indexed, {len(errors)} errors")
    for error in sorted(errors):
        print(error, file=sys.stderr)
    return int(bool(errors))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path, help="built site directory")
    args = parser.parse_args()
    if not args.directory.is_dir():
        parser.error(f"missing site directory: {args.directory}")
    sys.exit(audit(args.directory))
