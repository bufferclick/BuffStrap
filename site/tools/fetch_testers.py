"""Writes site/data/testers.json from the Discord members holding the tester role.

Reads BOT_TOKEN, ROLE_ID and INVITE_CODE from the environment. The server id is
resolved from the public invite, so the workflow never needs it hard coded.
"""

import json
import os
import urllib.request

BASE = "https://discord.com/api/v10"
OUTPUT = os.path.join(os.path.dirname(__file__), "..", "data", "testers.json")


def api(path: str, token: str):
    request = urllib.request.Request(BASE + path)
    request.add_header("Authorization", "Bot " + token)
    request.add_header("User-Agent", "BuffStrapSite/1.0")
    with urllib.request.urlopen(request) as response:
        return json.load(response)


def main() -> None:
    token = os.environ["BOT_TOKEN"]
    role = os.environ["ROLE_ID"]

    invite = api("/invites/" + os.environ["INVITE_CODE"], token)
    guild = (invite.get("guild") or {}).get("id")
    if not guild:
        raise SystemExit("Could not resolve the server from the invite.")

    members = []
    after = None
    while True:
        query = f"/guilds/{guild}/members?limit=1000"
        if after:
            query += f"&after={after}"
        page = api(query, token)
        if not page:
            break
        members.extend(page)
        after = page[-1]["user"]["id"]
        if len(page) < 1000:
            break

    testers = []
    for member in members:
        if role not in member.get("roles", []):
            continue

        user = member.get("user", {})
        name = member.get("nick") or user.get("global_name") or user.get("username") or "Tester"
        avatar = ""
        if user.get("avatar"):
            avatar = f"https://cdn.discordapp.com/avatars/{user['id']}/{user['avatar']}.png?size=64"

        testers.append({
            "name": name,
            "avatar": avatar,
            "url": f"https://discord.com/users/{user['id']}",
        })

    testers.sort(key=lambda item: item["name"].casefold())

    os.makedirs(os.path.dirname(OUTPUT), exist_ok=True)
    with open(OUTPUT, "w", encoding="utf-8") as handle:
        json.dump({"updated": "auto", "testers": testers[:100]}, handle, indent=2, ensure_ascii=False)
        handle.write("\n")

    count = min(len(testers), 100)
    print(f"{count} tester(s) written.")
    print(f"::notice title=Tester credits::{count} member(s) hold the tester role in {guild}.")


if __name__ == "__main__":
    main()
