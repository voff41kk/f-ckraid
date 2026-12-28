#!/usr/bin/env python3
"""Fetch official Escape from Tarkov Telegram news and Wiki changelog into a JSON mirror."""

import argparse
import datetime as dt
import hashlib
import html as html_mod
import json
import os
import re
import sys
import urllib.parse
import urllib.request

UA = (
    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) "
    "AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36"
)

TG_RU_URL = "https://t.me/s/escapefromtarkovRU"
TG_EN_URL = "https://t.me/s/escapefromtarkovEN"
RU_WIKI_API = "https://escapefromtarkov.fandom.com/ru/api.php"
RU_CHANGELOG = "История_изменений"
EN_WIKI_API = "https://escapefromtarkov.fandom.com/api.php"
EN_CHANGELOG = "Changelog"

RAW_IMG_BASE = "https://raw.githubusercontent.com/voff41kk/f-ckraid/news-feed/img/"
SCHEMA_VERSION = 3
MAX_POSTS = 15
MAX_IMAGE_POSTS = 8
MAX_PATCHES = 10
MAX_BLOCKS_PER_PATCH = 220
MAX_IMAGE_BYTES = 4 * 1024 * 1024

POST_SPLIT_RE = re.compile(r'data-post="(escapefromtarkovRU|escapefromtarkovEN)/(\d{1,12})"', re.I)
DATETIME_RE = re.compile(r'datetime="([^"]+)"', re.I)
MSG_TEXT_RE = re.compile(r'tgme_widget_message_text[^>]*>([\s\S]*?)</div>', re.I)
MSG_PHOTO_RE = re.compile(r"tgme_widget_message_photo_wrap[^>]*background-image:url\('([^']+)'\)", re.I)
PATCH_TAG_RE = re.compile(r"патч|обновлен|хотфикс|техническ|исправлен|установк|patch|hotfix|update", re.I)
EVENT_TAG_RE = re.compile(r"ивент|событ|вайп|сезон|event|wipe|untar", re.I)
SERVER_TAG_RE = re.compile(r"сервер|неполадк|работ|server|maintenance", re.I)


def http_get_bytes(url: str, timeout: int = 20, max_bytes: int = 0) -> bytes:
    req = urllib.request.Request(url, headers={"User-Agent": UA})
    with urllib.request.urlopen(req, timeout=timeout) as resp:
        if max_bytes <= 0:
            return resp.read()
        cl = resp.headers.get("Content-Length")
        if cl and cl.isdigit() and int(cl) > max_bytes:
            raise ValueError("Content-Length exceeds limit")
        chunks = []
        total = 0
        while True:
            chunk = resp.read(16384)
            if not chunk:
                break
            total += len(chunk)
            if total > max_bytes:
                raise ValueError("Response exceeds limit")
            chunks.append(chunk)
        return b"".join(chunks)


def http_get_text(url: str, timeout: int = 20) -> str:
    return http_get_bytes(url, timeout=timeout).decode("utf-8", errors="replace")


def strip_tags(s: str) -> str:
    return html_mod.unescape(re.sub(r"<[^>]+>", "", s)).strip()


def clean_tg_html(s: str) -> str:
    s = re.sub(r"<br\s*/?>", "\n", s, flags=re.I)
    s = re.sub(r"</p>", "\n", s, flags=re.I)
    s = re.sub(r"<[^>]+>", "", s)
    s = html_mod.unescape(s)
    s = s.replace("\r\n", "\n").replace("\r", "\n")
    s = re.sub(r"[ \t]+\n", "\n", s)
    s = re.sub(r"\n{3,}", "\n\n", s)
    return s.strip()


def detect_tag(text: str) -> str:
    if PATCH_TAG_RE.search(text):
        return "ПАТЧ"
    if EVENT_TAG_RE.search(text):
        return "ИВЕНТ"
    if SERVER_TAG_RE.search(text):
        return "СЕРВЕРЫ"
    return "НОВОСТЬ"


def is_allowed_tg_image_url(raw: str) -> bool:
    try:
        u = urllib.parse.urlparse(raw.strip())
    except Exception:
        return False
    if u.scheme != "https" or not u.hostname:
        return False
    host = u.hostname.lower()
    return (
        host.endswith(".telesco.pe")
        or host.endswith(".telegram.org")
        or host.endswith(".cdn-telegram.org")
    )


def download_image(img_dir: str, post_id: str, raw_url: str) -> str:
    if not is_allowed_tg_image_url(raw_url):
        return ""
    safe_post = "".join(c for c in post_id if c.isalnum() or c == "_")
    if not safe_post:
        return ""
    path = urllib.parse.urlparse(raw_url).path
    ext = os.path.splitext(path)[1].lower()
    if ext not in (".jpg", ".jpeg", ".png", ".webp"):
        ext = ".jpg"
    digest = hashlib.sha1(raw_url.encode("utf-8")).hexdigest()[:10]
    filename = f"{safe_post}_{digest}{ext}"
    full_path = os.path.join(img_dir, filename)
    try:
        data = http_get_bytes(raw_url, timeout=20, max_bytes=MAX_IMAGE_BYTES)
        if len(data) < 1024:
            return ""
        os.makedirs(img_dir, exist_ok=True)
        with open(full_path, "wb") as f:
            f.write(data)
        return RAW_IMG_BASE + filename
    except Exception as ex:
        print(f"WARN: image download failed ({post_id}): {ex}", file=sys.stderr)
        return ""


def fetch_telegram(url: str, source_key: str, channel_name: str, img_dir: str):
    page_html = http_get_text(url, timeout=20)
    matches = list(POST_SPLIT_RE.finditer(page_html))
    if not matches:
        return [], channel_name

    raw_items = []
    for i in range(len(matches) - 1, -1, -1):
        m = matches[i]
        ch = m.group(1)
        post_num = m.group(2)
        start = m.start()
        end = matches[i + 1].start() if i + 1 < len(matches) else len(page_html)
        if end <= start:
            continue
        chunk = page_html[start : min(end, start + 20000)]

        txt_m = MSG_TEXT_RE.search(chunk)
        if not txt_m:
            continue
        clean_text = clean_tg_html(txt_m.group(1))
        if not clean_text:
            continue
        if len(clean_text) > 1800:
            clean_text = clean_text[:1800].rstrip() + "…"

        first_line = next((ln.strip() for ln in clean_text.split("\n") if ln.strip()), clean_text)
        title = first_line[:115].rstrip() + "…" if len(first_line) > 115 else first_line

        dt_m = DATETIME_RE.search(chunk)
        published = dt_m.group(1) if dt_m else ""

        img_m = MSG_PHOTO_RE.search(chunk)
        img_raw = html_mod.unescape(img_m.group(1)) if img_m else ""

        raw_items.append(
            (
                int(post_num),
                {
                    "id": f"{source_key}_{post_num}",
                    "source": source_key,
                    "tag": detect_tag(clean_text),
                    "title": title,
                    "text": clean_text,
                    "publishedUtc": published,
                    "url": f"https://t.me/{ch}/{post_num}",
                    "imageUrl": "",
                },
                img_raw,
            )
        )

    # Strictly newest first by numeric Telegram post ID
    raw_items.sort(key=lambda x: x[0], reverse=True)
    raw_items = raw_items[:MAX_POSTS]

    img_count = 0
    for _, post, img_raw in raw_items:
        if img_count >= MAX_IMAGE_POSTS:
            break
        if not img_raw:
            continue
        mirror_url = download_image(img_dir, post["id"], img_raw)
        if mirror_url:
            post["imageUrl"] = mirror_url
            img_count += 1

    return [x[1] for x in raw_items], channel_name


def parse_patch_html_to_blocks(fragment: str):
    hl_idx = fragment.lower().find('class="mw-headline"')
    if hl_idx >= 0:
        h2_end = fragment.lower().find("</h2>", hl_idx)
        if h2_end >= 0:
            fragment = fragment[h2_end + 5 :]

    fragment = re.sub(r"<!--[\s\S]*?-->", "", fragment)
    fragment = re.sub(r"<(script|style|noscript|table)\b[\s\S]*?</\1>", "", fragment, flags=re.I)
    fragment = re.sub(r"<sup\b[\s\S]*?</sup>", "", fragment, flags=re.I)
    fragment = re.sub(r"<h[34][^>]*>([\s\S]*?)</h[34]>", r"\n@@H@@\1\n", fragment, flags=re.I)
    fragment = re.sub(r"<li[^>]*>", "\n@@L@@", fragment, flags=re.I)
    fragment = re.sub(
        r"</p>|</li>|</ul>|</ol>|</div>|<br\s*/?>|<p[^>]*>|<ul[^>]*>|<ol[^>]*>|<div[^>]*>",
        "\n",
        fragment,
        flags=re.I,
    )

    blocks = []
    for raw_line in fragment.split("\n"):
        if len(blocks) >= MAX_BLOCKS_PER_PATCH:
            break
        line = raw_line.strip()
        if not line:
            continue
        btype = "p"
        if line.startswith("@@H@@"):
            btype = "h"
            line = line[5:]
        elif line.startswith("@@L@@"):
            btype = "li"
            line = line[5:]

        text = strip_tags(line)
        text = re.sub(r"\s+", " ", text).strip()
        text = text.replace("[править]", "").replace("[edit]", "").strip()
        if not text or (btype == "p" and len(text) <= 3):
            continue
        if len(text) > 600:
            text = text[:600].rstrip() + "…"
        blocks.append({"type": btype, "text": text})
    return blocks


def fetch_wiki_changelog(api_base: str, page_title: str, lang: str):
    q = urllib.parse.urlencode(
        {"action": "parse", "page": page_title, "prop": "sections", "format": "json", "redirects": "1"}
    )
    data = json.loads(http_get_text(f"{api_base}?{q}", timeout=20))
    sections = data.get("parse", {}).get("sections", [])
    targets = []
    for s in sections:
        if str(s.get("level", "")) != "2":
            continue
        idx = str(s.get("index", "")).strip()
        line = strip_tags(str(s.get("line", "")))
        if idx and line:
            targets.append((idx, line))
        if len(targets) >= MAX_PATCHES:
            break

    patches = []
    for idx, title in targets:
        try:
            sq = urllib.parse.urlencode(
                {
                    "action": "parse",
                    "page": page_title,
                    "section": idx,
                    "prop": "text",
                    "format": "json",
                    "redirects": "1",
                    "disablelimitreport": "1",
                    "disableeditsection": "1",
                }
            )
            sd = json.loads(http_get_text(f"{api_base}?{sq}", timeout=20))
            frag = sd.get("parse", {}).get("text", {}).get("*", "")
            blocks = parse_patch_html_to_blocks(frag)
            if not blocks:
                continue
            patches.append(
                {
                    "version": title,
                    "lang": lang,
                    "blocks": blocks,
                    "items": [b["text"] for b in blocks if b["type"] == "li"],
                    "url": "",
                }
            )
        except Exception as ex:
            print(f"WARN: patch section {idx} ({title}) failed: {ex}", file=sys.stderr)
    return patches


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--out", required=True, help="Output directory for news_feed.json and img/")
    args = parser.parse_args()

    out_dir = args.out
    img_dir = os.path.join(out_dir, "img")
    os.makedirs(out_dir, exist_ok=True)
    os.makedirs(img_dir, exist_ok=True)

    posts = []
    channel = "escapefromtarkovRU"
    try:
        posts, channel = fetch_telegram(TG_RU_URL, "tg_ru", "escapefromtarkovRU", img_dir)
        if not posts:
            posts, channel = fetch_telegram(TG_EN_URL, "tg_en", "escapefromtarkovEN", img_dir)
    except Exception as ex:
        print(f"WARN: Telegram fetch failed: {ex}", file=sys.stderr)

    patches = []
    try:
        patches = fetch_wiki_changelog(RU_WIKI_API, RU_CHANGELOG, "ru")
        if not patches:
            patches = fetch_wiki_changelog(EN_WIKI_API, EN_CHANGELOG, "en")
    except Exception as ex:
        print(f"WARN: Wiki changelog fetch failed: {ex}", file=sys.stderr)

    if not posts and not patches:
        print("ERROR: both Telegram and Wiki fetches returned empty", file=sys.stderr)
        sys.exit(1)

    feed = {
        "schemaVersion": SCHEMA_VERSION,
        "fetchedUtc": dt.datetime.now(dt.timezone.utc).isoformat().replace("+00:00", "Z"),
        "channel": channel,
        "posts": posts,
        "patches": patches,
        "error": "",
    }

    out_json = os.path.join(out_dir, "news_feed.json")
    with open(out_json, "w", encoding="utf-8") as f:
        json.dump(feed, f, ensure_ascii=False, separators=(",", ":"))

    img_files = [fn for fn in os.listdir(img_dir) if os.path.isfile(os.path.join(img_dir, fn))]
    print(f"OK: posts={len(posts)}, patches={len(patches)}, images={len(img_files)}, channel={channel}")


if __name__ == "__main__":
    main()
