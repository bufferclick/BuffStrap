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

# Changelog: everything since the previous tag, as green "+ " lines in an ANSI
# code block, the way a changelog is usually shown in Discord.
previous=$(git describe --tags --abbrev=0 "${tag}^" 2>/dev/null || true)
if [ -n "$previous" ]; then
  raw=$(git log --no-merges --pretty='%s' "${previous}..${tag}" | head -12)
else
  raw=$(git log -1 --pretty='%s')
fi

esc=$(printf '\033')
changes=$(printf '%s\n' "$raw" | sed "s/^/${esc}[0;32m+${esc}[0m /")

# The Roblox client the build runs against. If the lookup fails, say so rather
# than invent a version.
roblox=$(curl -fsS --max-time 10 https://clientsettingscdn.roblox.com/v2/client-version/WindowsPlayer 2>/dev/null \
  | jq -r '.clientVersionUpload // empty' || true)
if [ -z "${roblox:-}" ]; then
  roblox="not reported"
fi

released=$(date -u +"%A, %-d. %B %Y %H:%M UTC")

if [ "$channel" = "alpha" ]; then
  mention='<@&1575803182431342686>'
  blurb='Download it, unzip it to a folder you keep, and run **BuffStrap.exe**. Setup and the automatic updater only ever install stable releases.'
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
  --arg roblox "$roblox" \
  --arg changes "$changes" \
  --arg released "$released" \
  --argjson buttons "$buttons" \
  --argjson allowed "$allowed" \
  '{
    username: "BuffStrap",
    avatar_url: "https://buff.is-cool.dev/site/assets/buffstrap-logo.png",
    flags: 32768,
    allowed_mentions: $allowed,
    components: [{
      type: 17,
      accent_color: 10702164,
      components: [
        {type: 10, content: ((if $mention == "" then "" else $mention + "\n" end) + "# U P D A T E")},
        {type: 10, content: ("🟢 **BuffStrap " + $tag + "**")},
        {type: 10, content: $blurb},
        {type: 10, content: ("**Roblox Version:** `" + $roblox + "`")},
        {type: 14, divider: true, spacing: 1},
        {type: 10, content: ("**Changelog:**\n```ansi\n" + $changes + "\n```")},
        {type: 14, divider: true, spacing: 1},
        {type: 10, content: ("**Released:** " + $released)},
        {type: 1, components: $buttons}
      ]
    }]
  }'
