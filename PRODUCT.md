# Product

<!-- impeccable:product-schema 1 -->

## Platform

web

## Stack

Plain static HTML, CSS and JavaScript, served by the launcher itself. No build step, no packages, no external requests.

## Users

People who run a local Lunaria server for themselves: the author and other Lunaria users from GitHub. The page usually stays
open at full size on a second monitor next to the game. Sometimes it is opened briefly with alt-tab for one action.
Not everyone built the launcher, so labels and errors must make sense without knowing the code.

## Product Purpose

Start and stop the local server and client, and change the running game without editing files: give items by name, collect
chests, and see what the servers are doing. Success is testing something in the game in seconds instead of minutes.

## Positioning

It acts through the running server, so rewards, saves and the client's own state stay consistent. It knows why every chest is
sealed and leaves enigma, patrol and lock chests alone.

## Operating Context

Runs on the user's own Windows PC at 127.0.0.1. The user's own client files are moved aside while the game runs and put back
after it closes. Item names come from the installed client, about 3,000 of 3,500 items have one.

## Capabilities and Constraints

- Give items: search by name or id, choose a count, send several at once. Needs a player who is in the world.
- Chests: list by region and type, collect the selected unsealed ones. Sealed ones are listed with their reason only.
- Logs: GameServer, SdkServer, QueryGateway and client, with search and an errors-only filter.
- Start, stop and status of the servers, the client and the player.
- Advanced: save backups, chest reset and rebuilding the server. The user wants these out of the main flow.
- Terms: the game says "Mini Enigma" for the small puzzles that seal some chests.

## Evidence on Hand

Real item names, types, rarity and region names from the client. No item icons are extracted, so the page must not fake them.

## Product Principles

1. Never touch a sealed chest, and say why it was left alone.
2. Show the real state, and say what to do next when something is not possible.
3. The common actions take one or two clicks, the risky ones are in Advanced.
4. The user's own files and save come first.
