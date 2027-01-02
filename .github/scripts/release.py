#!/usr/bin/env python3
"""Makes a draft release: works out the next version, turns docs/release-notes/next.md into its notes, and commits both.

Run by release.yml, with KIND as Experimental, Preview, Release or Fix. With TRY=true it only shows what it would do.
A draft that is already there for the version is kept as it is, and release.yml puts new downloads on it.
The same file is in rise-player-windows and rise-player-swift. See "Releasing" in docs/BUILD.md.
"""
import datetime
import json
import os
import re
import subprocess
import sys
import tempfile
import urllib.error
import urllib.request
from pathlib import Path
from zoneinfo import ZoneInfo

NOTES = Path("docs/release-notes")
NEXT = NOTES / "next.md"
MANIFEST = Path("apps/Rise.Player.App/Package.appxmanifest")
PROJECT = Path("Rise Player.xcodeproj/project.pbxproj")
BANNERS = "https://github.com/raynedotstudio/github-resources/raw/main/branding/rise/"
FIRST = {"Experimental": 101, "Preview": 201, "Release": 300}
ICONS = {"Experimental": "AppIconExperimental", "Preview": "AppIconPreview", "Release": "AppIcon"}
EMPTY = """## New features

## Fixes

## Known issues
"""


def stop(message):
    print(f"::error::{message}")
    sys.exit(1)


def run(*command):
    done = subprocess.run(command, capture_output=True, text=True)
    if done.returncode != 0:
        stop(f"{' '.join(command[:3])} failed: {' '.join((done.stderr or done.stdout).split())}")
    return done.stdout.strip()


def read(path):
    with open(path, encoding="utf-8", newline="") as file:
        return file.read()


def write(path, text):
    with open(path, "w", encoding="utf-8", newline="") as file:
        file.write(text)


# ---- Versions. See "Versions" in docs/BUILD.md.

def version_place():
    """The file that has the version, and what finds it there."""
    if MANIFEST.exists():
        return MANIFEST, re.compile(r'(?m)^(\s*Version=")(\d+\.\d+\.\d+)(?=\.\d+")')
    if PROJECT.exists():
        return PROJECT, re.compile(r"(\bMARKETING_VERSION = )(\d+\.\d+\.\d+)(?=;)")
    stop("There is no manifest or Xcode project here to read the version from.")


def parts(version):
    return tuple(int(part) for part in version.split("."))


def stage(version):
    build = parts(version)[2]
    return {1: "Experimental", 2: "Preview", 3: "Release"}.get(build // 100)


def shown(version):
    """As `shown_version` in rise-core/src/files.rs."""
    year, month, build = parts(version)
    if stage(version) != "Release":
        return f"{year}.{month} {stage(version)} {build % 100}"
    return f"{year}.{month}" + (f".{build - 300}" if build > 300 else "")


def next_version(current, kind, taken, today):
    year, month, build = parts(current)
    is_new = f"v{current}" not in taken
    this_month = (today.year % 100, today.month)
    if kind == "Fix":
        if stage(current) != "Release" or build < 300:
            stop(f"The app is at {current}, which is not a full release, so there is nothing to fix yet. Choose Release.")
        if is_new and build == 300:
            stop(f"{shown(current)} has not been released yet. Choose Release.")
        if is_new:
            return current
        found = (year, month, build + 1)
    else:
        if (year, month) == this_month and stage(current) == kind and build % 100 <= 99:
            # Already changed by hand, or a run that stopped before its draft was made.
            if is_new and build >= FIRST[kind] and (kind != "Release" or build == 300):
                return current
            if kind == "Release":
                stop(f"{year}.{month} is out already. Choose Fix to release {year}.{month}.{build - 299}.")
            found = (year, month, build + 1)
        else:
            found = (*this_month, FIRST[kind])
    if found <= parts(current):
        stop(f"The app is at {current}, and {'.'.join(map(str, found))} is lower, so nobody would get the update.")
    if stage(".".join(map(str, found))) != ("Release" if kind == "Fix" else kind):
        stop(f"There are no version numbers left after {current}.")
    version = ".".join(map(str, found))
    if f"v{version}" in taken:
        stop(f"There is a release or tag for v{version} already, though the app is at {current}.")
    return version


# ---- Notes.

def without_empty(text):
    """Takes out headings that have nothing under them."""
    kept = []
    for line in reversed(text.split("\n")):
        level = len(re.match(r"#*", line)[0]) if re.match(r"#{2,6} ", line) else 0
        if level:
            below = next((other for other in reversed(kept) if other.strip()), "")
            under = len(re.match(r"#*", below)[0]) if re.match(r"#{2,6} ", below) else 0
            if not below or 0 < under <= level:
                continue
        kept.append(line)
    return re.sub(r"\n{3,}", "\n\n", "\n".join(reversed(kept))).strip()


def section(text, name):
    found = re.search(rf"(?ms)^## {re.escape(name)}[ \t]*\n(.*?)(?=^## |\Z)", text)
    return found[1].strip() if found else ""


def title_and_body(text):
    text = text.strip()
    if text.startswith("# "):
        title, _, body = text.partition("\n")
        return title[2:].strip(), body.strip()
    return "", text


def make_notes(version, text, repository, before, has_banner):
    """The title and notes of the release, and what next.md starts with after it."""
    text = re.sub(r"(?s)<!--.*?-->", "", text.replace("\r\n", "\n"))
    title, body = title_and_body(text)
    known = section(body, "Known issues")
    rest = re.sub(r"(?ms)^## Known issues[ \t]*\n.*?(?=^## |\Z)", "", body)
    if not without_empty(rest):
        stop(f"There is nothing new in {NEXT}. Add what changed, push it, then run this again.")
    banner = ""
    name = banner_name(version)
    if has_banner(BANNERS + name):
        banner = f'<p align="center">\n<img width="1570" height="640" alt="Rise Player {shown(version)} banner" src="{BANNERS}{name}" />\n</p>\n\n'
    else:
        print(f"::warning::There is no banner, as {name} is not in github-resources. Add it to the draft by hand.")
    notes = banner + without_empty(body) + "\n\nIf you find any bugs, glitches, crashes or have anything you'd like to suggest, feel free to " \
        f"[add an issue](https://github.com/{repository}/issues)!\n"
    if before:
        notes += f"\n**Full Changelog**: https://github.com/{repository}/compare/{before}...v{version}\n"
    # What is still wrong stays for the next release. Footnotes at the end do not.
    still = re.sub(r"(?m)^\(\d+\).*$\n?", "", known).strip()
    return title or f"Rise Player {shown(version)}", notes, EMPTY + (f"{still}\n" if still else "")


def banner_name(version):
    year, month, _ = parts(version)
    kind = stage(version)
    return f"{year}.{month}{'' if kind == 'Release' else '_' + kind.lower()}_header_release{'' if MANIFEST.exists() else '_macos'}.png"


def is_online(address):
    try:
        with urllib.request.urlopen(urllib.request.Request(address, method="HEAD"), timeout=20):
            return True
    except urllib.error.HTTPError as problem:
        if problem.code == 404:
            return False
        stop(f"The banner could not be checked: {problem}")
    except OSError as problem:
        stop(f"The banner could not be checked: {problem}")


# ---- Releasing.

def tell(version):
    """Says what release.yml builds."""
    if os.environ.get("GITHUB_OUTPUT"):
        with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as file:
            file.write(f"version={version}\ncommit={run('git', 'rev-parse', 'HEAD')}\n")


def main():
    kind, is_try = os.environ.get("KIND", ""), os.environ.get("TRY") == "true"
    repository, branch = os.environ["GITHUB_REPOSITORY"], os.environ["GITHUB_REF_NAME"]
    if kind not in (*FIRST, "Fix"):
        stop(f'"{kind}" is not Experimental, Preview, Release or Fix.')
    if os.environ.get("GITHUB_REF_TYPE", "branch") != "branch":
        stop("Run this from a branch, not a tag.")

    # Drafts are in this list too. A version is only taken once it is published.
    releases = json.loads(run("gh", "release", "list", "--limit", "1000", "--json", "tagName,isDraft,publishedAt"))
    drafts = {one["tagName"] for one in releases if one["isDraft"]}
    taken = {one["tagName"] for one in releases if not one["isDraft"]}
    taken |= {line.split("refs/tags/")[1] for line in run("git", "ls-remote", "--tags", "--refs", "origin").splitlines()}
    out = sorted((one for one in releases if not one["isDraft"]), key=lambda one: one["publishedAt"])

    place, pattern = version_place()
    source = read(place)
    found = {match[2] for match in pattern.finditer(source)}
    if len(found) != 1:
        stop(f"{place} should have one version, and has {', '.join(sorted(found)) or 'none'}.")
    current = found.pop()
    today = datetime.datetime.now(ZoneInfo("Europe/London")).date()
    version = next_version(current, kind, taken, today)

    kept = NOTES / f"{version}.md"
    after = None
    is_drafted = f"v{version}" in drafts
    if is_drafted:
        title, notes = f"v{version}", "There is a draft of this already. Its notes stay as they are, and it gets new downloads.\n"
        if NEXT.exists() and without_empty(re.sub(r"(?ms)^## Known issues[ \t]*\n.*?(?=^## |\Z)", "", read(NEXT).replace("\r\n", "\n"))):
            print(f"::warning::What is in {NEXT} is not added to the draft for v{version}. Add it there by hand, or delete the draft first.")
    elif kept.exists():
        # From a run that stopped before its draft was made.
        title, notes = title_and_body(read(kept).replace("\r\n", "\n"))
        title, notes = title or f"Rise Player {shown(version)}", notes + "\n"
    else:
        if not NEXT.exists():
            stop(f"There is no {NEXT}.")
        title, notes, after = make_notes(version, read(NEXT), repository, out[-1]["tagName"] if out else "", is_online)

    summary = f"## {title}\n\n`v{version}`, {'not made, as this was only a try' if is_try else 'as a draft'}. The app was at `{current}`.\n\n---\n\n{notes}"
    print(summary)
    if os.environ.get("GITHUB_STEP_SUMMARY"):
        with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as file:
            file.write(summary)
    if is_try:
        # What is built is the app as it is now.
        tell(current)
        return

    changed = pattern.sub(lambda match: match[1] + version, source)
    if place == PROJECT:
        changed = re.sub(r"(ASSETCATALOG_COMPILER_APPICON_NAME = )AppIcon\w*(?=;)", lambda match: match[1] + ICONS[stage(version)], changed)
    write(place, changed)
    if after is not None:
        write(kept, f"# {title}\n\n{notes}")
        write(NEXT, after)
    run("git", "add", "--", str(place), str(NOTES))
    if run("git", "status", "--porcelain", "--untracked-files=no"):
        run("git", "-c", "user.name=github-actions[bot]", "-c", "user.email=41898282+github-actions[bot]@users.noreply.github.com",
            "commit", "-m", f"Release {shown(version)}")
        run("git", "push", "origin", f"HEAD:refs/heads/{branch}")

    tell(version)
    commit = run("git", "rev-parse", "HEAD")
    if is_drafted:
        run("gh", "release", "edit", f"v{version}", "--draft", "--target", commit)
        print(f"::notice::{shown(version)} has a draft already, which gets new downloads when they are built.")
        return
    with tempfile.NamedTemporaryFile("w", encoding="utf-8", suffix=".md") as file:
        file.write(notes)
        file.flush()
        link = run("gh", "release", "create", f"v{version}", "--draft", *(["--prerelease"] if stage(version) == "Experimental" else []),
                   "--target", commit, "--title", title, "--notes-file", file.name)
    print(f"::notice::Made a draft for {shown(version)}. Wait for the downloads, check it, then publish it: {link}")


if __name__ == "__main__":
    main()
