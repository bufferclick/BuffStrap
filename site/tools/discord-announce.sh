#!/usr/bin/env bash
# Builds the Components V2 announcement body for a BuffStrap release and prints
# it as JSON on stdout. Used by the release workflow and by the manual Discord
# test workflow, so both always produce the same card.
#
# usage: discord-announce.sh <alpha|stable> <tag> <primary-url> [zip-url]
set -euo pipefail

channel="${1:?channel (alpha or stable) required}"
tag="${2:?tag required}"
primary="${3:?url required}"
zip="${4:-}"

# Alpha.33 announcement: concise, categorized, and limited to player-facing changes.
if [ "$tag" = "v1.8.2-alpha.33" ]; then
  raw=$'Added
Custom theme editor with live colour, gradient, panel, and background controls
Background image editor with fit, zoom, focal positioning, and GIF support
Theme asset import/export for icons, fonts, and looping music
Back-to-main-menu action on Settings → Themes
Alpha debug console and shareable diagnostic log
Fixed
Theme background rendering and opacity control
Settings-to-menu navigation and window resizing
Removed
Manual title-bar window dragging that conflicted with native resize'
else
  raw=""
fi

# Merge subjects and version bumps tell a player nothing, so they never appear.
unnoise() {
  grep -Ev '^Merge (pull request|branch|remote-tracking)' \
    | grep -Ev '^BuffStrap [0-9]+\.[0-9]+\.[0-9]+( \(pre-release\))?$' \
    | grep -Ev '^Alpha page for ' \
    || true
}

if [ -z "$raw" ] && [ -n "$previous" ]; then
  raw=$(git log --no-merges --pretty='%s' "${previous}..${tag}" | unnoise | head -10)
elif [ -z "$raw" ]; then
  # No earlier tag is reachable from this build (or it is the first one), so the
  # most recent real work stands in for it instead of a single merge line.
  raw=$(git log -n 15 --no-merges --pretty='%s' "$tag" | unnoise | head -10)
fi

if [ -z "$raw" ]; then
  raw='Small fixes and polish'
fi

changes=$(printf '%s\n' "$raw" | sed 's/^/+ /')

released=$(date -u +"%A, %-d. %B %Y %H:%M UTC")

if [ "$channel" = "alpha" ]; then
  mention='<@&1575803182431342686>'
  blurb='Download it, unzip it to a folder you keep, and run BuffStrap.exe. Setup and the automatic updater only ever install stable releases.'
  allowed='{"roles": ["1575803182431342686"]}'
  buttons=$(jq -n --arg page "$primary" --arg zip "$zip" \
    '[{type: 2, style: 5, label: "Download", url: $zip}, {type: 2, style: 5, label: "Build page", url: $page}]')
else
  mention=''
  blurb='Restart BuffStrap to pick up the update, or use the download button below.'
  allowed='{}'
  buttons=$(jq -n --arg url "$primary" \
    '[{type: 2, style: 5, label: "Download", url: $url}, {type: 2, style: 5, label: "Website", url: "https://buff.is-cool.dev"}]')
fi

jq -n \
  --arg mention "$mention" \
  --arg tag "$tag" \
  --arg blurb "$blurb" \
  --arg changes "$changes" \
  --arg released "$released" \
  --argjson buttons "$buttons" \
  --argjson allowed "$allowed" \
  '{
    content: "",
    username: "BuffStrap",
    avatar_url: "https://cdn.discordapp.com/avatars/1575898063023898715/23ec769d106bf45bf678baa7b050e5c6.webp?size=1024",
    tts: false,
    flags: 32772,
    allowed_mentions: $allowed,
    embeds: [],
    components: [{
      type: 17,
      components: (
        (if $mention == "" then [] else [{type: 10, content: $mention}] end) + [
          {type: 10, content: ("## BuffStrap " + $tag + "\n" + $blurb)},
          {type: 14, divider: true, spacing: 1},
          {type: 10, content: ("**Changelog:**\n```diff\n" + $changes + "\n```")},
          {type: 14, divider: true, spacing: 1},
          {type: 10, content: ("Released: " + $released)},
          {type: 1, components: $buttons}
        ]
      )
    }]
  }'
