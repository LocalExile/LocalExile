# Currency Exchange

Faustus's option (`NPCTalk` `SendOpenScreen( CurrencyExchangeWindow ); FinishNPCChat()`) opens the window with S→C 0x7b **kind 0x5e**: the
value after the name in the screen table at `0x142fd80f0` (24-byte rows: name, 0x16, kind), not the row's index. The window is built by
`0x140b87d10`; `0x140b8ef60` hooks it to the session's lists. Ctrl + click on him is C→S 0x24 with flag 0x0004 (live 2026-11-08: flags 0x040c), and the server opens it at once: the row's shortcut ([17](17-npcs.md) §3).

The window asks for everything it shows. No market lives in the client: it computes only the order's gold from 0x2f7.

| C→S | Bytes | Asks | S→C |
|---|---|---|---|
| 0x2e8 | | the orders, once per area, on opening (`0x140b91400`) | 0x2e9 |
| 0x2f6 | u32 item | the gold fee of the "I Want" item | 0x2f7 |
| 0x2f1 | u32 item | what trades against "I Want", while "I Have" is empty | 0x2f2 |
| 0x2f0 | u32 low, u32 high | the market of the two items | 0x2f4 |
| 0x2ea | u32 want, u32 have, u32 want count, u32 have count | places an order | 0x2f4, 0x2f8 on completion, 0x2f3 |
| 0x2eb | u32 order | the X on an order | 0x2f3 |
| 0x2ed | u32 order, u8 side, u8 pressKind, u8 toCursor, u8 cellX, u8 cellY | claims currency (side 1 bought, 0 sold; toCursor 1 puts one stack on cursor, else pressKind 1 = Ctrl-left 1 stack, 0 = Ctrl-right all) | 0x2f3 |

All u32 are big-endian, and items are `BaseItemTypes` hashes. Counts are under 1,000,000 and the reduced ratio at most 65000 : 65000: the window checks both.

| S→C | Case | Layout |
|---|---|---|
| 0x2e9 | 0xf2 | compact count, orders, **u8 order slots** (0 reads "No Order Slots Left") |
| 0x2f3 | 0xf5 | order, bool just placed (Faustus says `FaustusSettlersPlaceOrder_Random`, `0x141628180`) |
| 0x2f8 | 0xf9 | empty: an order completed, the notification and its sound (`0x140d96cf0`) |
| 0x2fa | 0xfb | empty: the flag 0x2f8 sets (`+0xd6ca`), with no notification; also a state on an object of the area (`0x1416280e0`). Sent on arriving with orders to claim, for Faustus's bag |
| 0x2f2 | 0xf4 | u32 item, compact count, u32 items **little-endian** (copied from memory) |
| 0x2f4 | 0xf6 | u32 low, u32 high, levels of those selling low, levels of those selling high |
| 0x2f5 | 0xf7 | u8: the order slots again |
| 0x2f7 | 0xf8 | u32 item, u32 fee, bool: gold is want count × fee, or with the bool the count ÷ fee rounded up (in 32 bits; a fee of 0 is "not known yet", so a free order is sent as 1e9 items per gold) |
| 0x2f9 | 0xfa | u16 BE `BackendErrors` row: 604 `InvalidRequest`, 608 `MarketDisabled`, 612 `TooManyOrders`, 615 `GenericOrderFailure`, 616 `CouldNotFindSellItems` |
| 0x2ef | 0xf3 | `u32 BE queryId`, `u16 BE status`, `u32 BE bought`, `u32 BE sold` (read `0x1421b80e0`, logs `"CX query order returned …"`) |

Until 0x2e9 arrives the window reads "The Currency Exchange is closed" (`+0x570`, `0x140b92550`).

A **level** (`0x1421c23c0`) is u16 give, u16 get, u64 little-endian stock, best first, of which the window shows 6: those selling low give that many low for that many high. The
window's market ratio is the first level of those selling "I Want", as want : have (`0x140b94550`). A chosen ratio above it is dimmed: it would not fill.

An **order** (`0x1429adaf0`, 0x58 bytes in memory; offsets are the row's):

| Wire | Offset | Is |
|---|---|---|
| u64 LE | +0x00 | local placement time in Unix seconds (opaque to the 3.29 window) |
| u32 | +0x28 | order id, the key of 0x2eb and 0x2ed |
| wstr | +0x08 | its league, shown when the next bool is false ("Order in a different League") |
| u32 LE | +0x44 | nothing reads it |
| bool | +0x51 | placed in this league |
| u32 | +0x2c | the item sold, with +0x38 |
| u32 | +0x30 | the item bought, with +0x3c |
| u32 | +0x34 | how many sold in all; the row shows (this ÷ +0x48) × +0x4a as bought in all |
| u32 | +0x38, +0x3c | claimable of each |
| u32 | +0x40 | charged gold on instant fills, zero after claiming (3.30 captures). Listed orders keep the local outstanding count |
| u16 × 2 | +0x48, +0x4a | its ratio, sold : bought |
| u16 × 2 | +0x4c, +0x4e | the cheapest competing order, sold : bought; 0 hides it |
| u8 | +0x50 | 0 listed, 1 and 2 completed, 3 cancelled, 4 with all three counts 0 removes the row |

The 3.29 client keeps a partially claimed state-4 row until +0x38, +0x3c and +0x40 all reach zero (`0x140b86970`).
The last claim sends only the order id and state 4 in an otherwise empty row, before the inventory change.

A status string's id in the client is its `ClientStrings` row + 1. `FaustusSettlersOrderFilled_Random` is named nowhere in the client: the server says it (S→C 0x1c7, [17](17-npcs.md)).

## Troubleshooting

- **Unknown `/exchange`:** check the character's effective [module list](../dev/modules.md).
  If Currency Exchange is absent, enable it for that league in Waypoint's **Leagues**, select
  **Save module choices**, then restart the servers. If it is still unavailable, check module-load errors.
- **Window opens without quotes:** without a rates file, the exchange uses built-in prices.
  With [Live Economy](https://github.com/LocalExile/LocalExile-Mods/tree/main/mods/liveeconomy),
  a stale feed can leave the whole market empty. If only one pair is empty, check whether the
  selected feed prices both items. **Current league** uses the official challenge league's feed
  even when the local league is Phrecia. See [Rates](#rates).

## Rates

GGG's public `GET https://web.poecdn.com/api/currency-exchange/<hour>` has hourly digests per league and pair, none of the current hour. A digest's lowest and
highest ratios swing widely in one hour (Standard, one hour: 555 to 738 chaos a divine), and an average by chaos follows the dear trades (The Forward Gaze: 4 at 1 chaos, 4 at about 133), so a price is the median by items traded, each hour's chaos and divine trades at their own price. Prices of direct pairs
contradict each other (8 of 133 loops chaos → divine → X → chaos paid over 20% in one hour), so everything is priced in chaos and a trade goes at the two items'
values less the spread, which leaves no loop to profit from. Over a day about half of the 461 divination cards trade at all, so a rare item takes its price from the last
week; the rest show no stock.

Faustus trades at those prices less a spread by the item's weekly volume, 1% to 10%. Hourly prices cannot drive the orders: a week's replay filled 75% of orders to sell a divine at 20% above
the market within a day when any trade touching the price counted, because stray trades reach every price, so buying low and selling high would pay for nothing. Against the 24-hour median, none did.
An hour offers about 10% of the item's average hourly volume on 6 steps, each worse than the last and each with room for at least one of the dearer item, and an order buys down them as far as its ratio allows. Every hour after an order was placed counts, whether or not the player was there: the file
has each hour's price, and the server replays the hours it missed when the player returns.

An order between the two sides' prices fills at its own price after a wait, as someone comes to it: none at the market's price, up to 5 minutes for a busy item at the other side's, 12 hours for
a rare one. A player can earn the spread that way, as in a live market; gold pays for it (a round of a divine, about 9 chaos, costs some 7000 gold).

The Gateway itself contacts nothing for them: a mod, LocalExile-Mods' `liveeconomy`, gets the rates and hands them over with `ExchangeRateStore.Publish`, and says how to trade with `ExchangeRateStore.Use`, among it the official league:
Standard or the current challenge league, the one with the most priced items among the others. Hardcore leagues have too few markets to price on their own.
When no `data/currency-exchange-rates.json` file is present, `CurrencyExchangeModule` falls back to built-in baseline chaos ratios derived from `CurrencyExchange.GoldPurchaseFee` so Faustus stays usable without mods, while `liveeconomy` overrides take priority.
