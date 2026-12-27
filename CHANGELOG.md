# Changelog

<!-- LATEST-START -->
## v0.1.2

- Other plugins can ask Plutus for home-world prices: the cheapest NQ and HQ listings per item. Charon uses it to price the gear it suggests for your retainers

## v0.1.1

- Fixed: right after login your own character could show as a number in Listings, with no home world. That also left your own listings out of the undercut check and kept them from being shared over the LAN. The name and world are now filled in as soon as the game has them

## v0.1.0 — first public release

- Listings: every character's retainer listings with your price, the cheapest other seller (and how old that price is), your fleet's lowest, the median sale and a status (OK / UNDERCUT / FLEET-HOLDS / STALE)
- Undercut alerts in chat, checked against Universalis on your home world every 10 minutes (or "Check now"); only the character that owns the listing posts the alert
- Sale lines from chat are recorded per character
- Price panel beside the game's sell dialog: Split / Median / Undercut / Custom, never below twice the vendor price and never below another of your retainers. "Confirm on click" lists with one click; nothing is listed without your click. "Retainer sells to vendor" for items not worth listing
- Item tooltips show how many you own and where (bags, saddlebag, retainers, FC chest, listings) across all your characters on this PC
- Item window: sources (crafting, gathering, fishing, vendors, currency shops, quest rewards, drops, ventures, submarines, lockboxes), what it gives, what it buys and what it is used in, with market prices for NQ and HQ
- Market Board from anywhere: listings and recent sales from Universalis for your world or data centre, charts, favourites and the board's category tree
- Item Search: every item in the game, filtered by category, rarity, class, levels, patch and more; right-click to try on, compare, link or search the market
- Gear Compare: your equipped piece beside up to six others, stat by stat
- An edge tab to keep the window out of the way
- Fleet sharing over the LAN through Daedalus (first try: not yet tested between two PCs)
- New installs start without the debug logging switches on
