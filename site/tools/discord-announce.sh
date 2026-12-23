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

# Include a concise player-facing changelog for this release.
previous=$(git describe --tags --abbrev=0 "${tag}^" 2>/dev/null || true)
if [ "$tag" = "v1.8.2" ]; then
  raw=$'Released\nBuffStrap 1.8.2 is now the latest stable version and is available to everyone\nIncludes reliable Settings navigation, custom theme persistence, and stable minimum-graphics Potato mode'
elif [ "$tag" = "v1.8.2-alpha.43" ]; then
  raw=$'Fixed\nSettings navigation tabs remain visible alongside Back to main menu'
elif [ "$tag" = "v1.8.2-alpha.42" ]; then
  raw=$'Improved\nBack to main menu stays available in the Settings navigation sidebar across every tab\nCustom theme panel colors persist when switching Settings tabs'
elif [ "$tag" = "v1.8.2-alpha.41" ]; then
  raw=$'Fixed\nPotato mode now avoids experimental rendering FastFlags that may destabilize or crash Roblox'
elif [ "$tag" = "v1.8.2-alpha.40" ]; then
  raw=$'Fixed\nBack to main menu is always visible throughout Settings, not just Global Settings'
elif [ "$tag" = "v1.8.2-alpha.39" ]; then
  raw=$'Improved\nPotato Mode now forces FastFlag configuration on and reduces graphics, mesh, texture, grass, and post-processing quality\nDisabling Potato Mode restores the previous settings and FastFlag manager state'
elif [ "$tag" = "v1.8.2-alpha.38" ]; then
  raw=$'Fixed\nAnimated GIF theme backgrounds no longer pause when opening or navigating to Themes'
elif [ "$tag" = "v1.8.2-alpha.37" ]; then
  raw=$'Fixed\nMain menu stays responsive when opening Accounts and Favorites\nTheme music stops when BuffStrap exits or launches Roblox\nAdded\nBack to main menu button appears only on Global Settings next to Test Mode\nPotato mode lowers Roblox graphics and mesh detail, restoring prior values when disabled'
elif [ "$tag" = "v1.8.2-alpha.36" ]; then
  raw=$'Added\nTheme background fit, zoom, and focus controls, plus image adjustment preview\nTheme songs, icons, and font assets with import/export support\nImproved window resizing, dragging, and Settings navigation\nFixed\nAnimated GIF backgrounds use their full logical canvas for consistent cropping\nBackground opacity, theme persistence, and startup loading improvements'
elif [ "$tag" = "v1.8.2-alpha.35" ]; then
  raw=$'Added
Back to main menu beside Test Mode in the Settings footer
Image adjustment window opens when choosing a background
F11 fullscreen toggle for windows
Fixed
Glass transparency works without a custom panel colour and retains a faint tint at 100%
Background image fills the window and gradient colours match their selected swatches
Modeless account and favorites windows keep the main menu interactive
Responsive Themes layout, startup theme application, and default centered window placement
Font changes no longer reset the accent colour
New theme starts from clean defaults instead of copying the current theme
Removed
Remembered Settings window position and last-opened page'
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
  mention='<@&1585344446915154053>'
  blurb='BuffStrap 1.8.2 is now available as the latest stable release. Download it below or from the website.'
  allowed='{"roles": ["1585344446915154053"]}'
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
