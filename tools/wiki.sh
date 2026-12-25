#!/bin/bash
# Puts the pages in wiki/ on the repository's wiki. usage: wiki.sh <wiki's git address> <event>
set -e
pages="$(cd "$(dirname "$0")/../wiki" && pwd)"
to="$(mktemp -d)"
if ! GIT_TERMINAL_PROMPT=0 git clone -q "$1" "$to" 2> /dev/null; then
  echo "::notice::The wiki has no page yet. Its first page is made on the website"
  exit 0
fi
cd "$to"
if [ -f _Sidebar.md ]; then      # the pages are there already
  [ "$2" = gollum ] && exit 0
  if [ "$(git log -1 --format=%ae)" != ci@dropdeck ]; then
    echo "::error::The wiki was edited on the website. Bring that into wiki/ first, or it would be lost"
    exit 1
  fi
fi
cp "$pages"/*.md .
git add -A
git diff --cached --quiet && exit 0
git -c user.name=ci -c user.email=ci@dropdeck commit -q -m "Pages from wiki/"
git push -q origin HEAD
echo "The wiki is up to date"
