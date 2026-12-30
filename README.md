# US30 Intraday Range Breakout Strategy

A cTrader cBot (C#, cAlgo API) that trades one range breakout a day on the US30 (Dow Jones) index CFD, with an optional recovery
trade and a large set of optional day-skip rules.

**Release 0.1 is the bot as it is today.** It works, but it has known issues, listed below under
[Known issues in release 0.1](#known-issues-in-release-01). Read them before you use it, and use it on a demo account first.

> **The settings are intentionally blank.** Every number is zero, every switch is off and every text field is empty. This repository
> shows how the strategy is built, not tuned values. Nothing in it is a recommended setting. Enter your own values and test them
> thoroughly before any use.

> **Run only one copy of this bot per account and symbol, and do not trade that symbol on the same account in any other way while it
> runs.** At the session close, at its safety close shortly after, at the next day's first price after a normal session close, and
> when you stop it, the bot closes every position and cancels every pending order of its chart's symbol on the account - not only
> its own. Use a separate account (a separate demo account for testing) for each copy.

> **Not financial advice.** For education and research only. Trading leveraged products such as CFDs carries a high risk of losing
> money. Use it entirely at your own risk.

## The idea

Each trading day the bot measures the highest and the lowest price during a morning window that you choose (the *zone*). When the
window has closed, at your order time, it places a buy stop above the zone and a sell stop below it. The first order to fill becomes
the day's trade and the other order is cancelled. If the price is already past one of the entry levels at the order time, the bot
enters in that direction at once and places no order on the other side (past both: the day is skipped).

Each trade's stop loss sits beyond the other side of the zone, and its take-profit is a chosen multiple (the *TP K* settings) of the
stop distance - the zone's height plus the entry and stop offsets - so both grow with the zone.

When the day's trade opens, the bot also places a *recovery order*: a stop order in the opposite direction, at or just beyond the
trade's stop loss (the recovery entry offset sets where), sized as the normal trade's lots times the *Recovery Multiplier*. If the
trade is stopped out and the price keeps going, that order opens as the recovery trade, with its own stop loss and take-profit, and tries to win the loss back. If the normal trade
reaches its take-profit, the bot cancels the recovery order. A recovery larger than *Max Recovery Lots Per Order* is split into two
orders at the same price.

At the session close hour, trades still open are closed and pending orders are cancelled. On days when the market closes before
that hour (US early-close days), no price arrives at the close hour, so an open trade stays open overnight. What happens at the next
day's first price depends on *Allow Position Carry-Over on Early-Close Days*: off (as the file comes), the leftover trade is closed
and the leftover orders are cancelled, at whatever that first price is; on, the bot cancels the leftover entry orders and lets the
carried trade run on its own stop loss, take-profit and recovery order, until the next session close at the latest.

On top of this, dozens of optional skip rules (the *D-rules*) can keep the bot out of the market on chosen days, for example around:

- economic releases and central-bank events;
- holidays and the turn of the year;
- volatility spikes;
- bond-yield and other macro moves;
- moves in other markets (the Nasdaq, sector funds, oil, gold);
- unusual zones and streaks.

Each D-rule has its own switch and its own settings. All of them are off in this file.

## Installing it in cTrader

1. In cTrader open **Algo**, then **cBots**, and click **New**. Name the cBot "US30 Intraday Range Breakout Strategy".
2. Select all the template code, delete it, and paste the whole content of `US30IntradayRangeBreakoutStrategy.cs` in its place.
3. Click **Build**. You should see "Build succeeded". The bot asks for full access, because its optional data downloads and alerts
   use the internet.
4. Add an instance on a US30 chart (any timeframe), fill in your settings, and run a backtest first.

## The bot's clock

All times in the settings are in the bot's own time zone, **GTB Standard Time**: Finnish time, UTC+2 in winter and UTC+3 in summer
(it follows the European daylight-saving change). The settings say "EET" for it. Convert your times to this clock before you enter
them.

## The symbol

The bot trades the symbol of the chart it runs on. Nothing is fixed to the name "US30", so it works whatever your broker calls the
Dow. The strategy was built on the Dow; other symbols are untested.

## The settings

**What "blank" means.** cTrader cannot leave a number or a drop-down empty, so in this file numbers are `0`, switches are off and
text fields are empty. The one timeframe setting shows whatever cTrader puts there; it is a placeholder, not a suggestion, and it is
not used while its own switch is off.

**The start-up check.** At start the bot checks its core settings: the zone window, the order time, the session close, the risk
settings, the two take-profit factors, the recovery multiplier and the recovery size cap. While one of them is blank or impossible
(for example a zone that ends after the order time), the bot writes each problem in the log, sends an alert by every alert channel
you have set up, and places no orders. It keeps running so that you see the message.

**Settings where 0 is a real choice.** For most mode settings 0 means *Off*. For some, 0 selects a real option, and the label says so
(for example "0=uncapped"). The ones that matter even when everything else is blank:

| Setting | What 0 does |
|---|---|
| Bar UTC Offset — WINTER and — SUMMER | 0 means "the broker's bars are in UTC+0" and moves every bar time by two or three hours, so the zone is measured at the wrong time. cTrader gives the bars in the bot's own time zone, so the usual choice is **99** ("auto": no adjustment) for both. Check it once: the log prints the zone the bot measured. |
| Max Normal Lots Per Trade | no cap on the normal trade's size |
| Max Recovery Lots Per Order | no cap: the recovery is one order however large |
| Recovery Placement Mode | the recovery order is placed when the normal trade opens |
| Slippage Recovery Mode | the bot does not change the recovery's take-profit after a slipped fill |
| Margin-Aware Sizing Mode | Off: orders are not resized to the free margin |
| D68 — On/Off | its meaning is inverted on purpose: 0 skips every triple-witching day (the third Friday of March, June, September and December). 1 lets the bot trade on those days and -1 switches the rule off. 2 (ListDays) reads the private version's list, which is empty here, so it skips them all as well. |

**Descriptions.** Many settings have a description in cTrader's settings panel. In this release 274 of the 689 settings have none
yet; later releases add them. Until then, this README explains the main ones.

**Built-in lists.** The private version's own trading-days list and its market-data back-up tables are empty in this file.
*Use Trading Days List* would therefore trade no day at all; leave it off. The ten public event calendars are kept, because the
calendar rules need them:

| Calendar | Dates in it |
|---|---|
| FOMC meetings | 39, from January 2020 to September 2024 |
| FOMC meetings with a rate change | 14, from March 2020 to September 2024 |
| CPI releases | 57, from January 2020 to September 2024 |
| PCE releases | 57, from January 2020 to September 2024 |
| Jackson Hole symposiums | 5, from August 2020 to August 2024 |
| Fed chair testimonies | 16, from February 2020 to July 2024 |
| US presidential debates | 10, from September 2016 to October 2024 |
| Big tech earnings days | 29, from January 2020 to October 2024 |
| UK one-off bank holidays added | 5, from May 2020 to May 2023 |
| UK one-off bank holidays moved away | 2, from May 2020 to May 2022 |

After a calendar's last date, a rule that uses it finds no new events in it. For FOMC and CPI dates the bot can also use the live
economic calendar that it downloads in live trading (with your own Finnhub key), and a few rules have their own settings or live
sources for future dates. In a backtest after a calendar's last date, the rules that use it see no events from it.

## A first test

These values only make the bot trade so that you can see it work. They are an illustration, not a recommendation, and a past
backtest promises nothing. Leave every other setting as it comes (blank). Every D-rule is then off except D68, which at 0 skips the
triple-witching days (see *Settings where 0 is a real choice*); set it to -1 if you want no skip at all.

| Setting | Value |
|---|---|
| Zone Start Hour (EET) / Zone Start Minute (EET) | 8 / 0 |
| Zone End Hour (EET) / Zone End Minute (EET) | 11 / 59 |
| Order Placement Hour (EET) / Order Placement Minute (EET) | 12 / 0 |
| Session Close Hour (EET) | 21 |
| Bar UTC Offset — WINTER / — SUMMER | 99 / 99 |
| Risk Mode | 3 (a fixed lot size) |
| Min Normal Lots Per Trade | 1 |
| Normal TP K / Recovery TP K | 0.6 / 0.3 |
| Recovery Multiplier | 3 |
| Max Recovery Lots Per Order | 0 (no cap) |
| Normal Entry Offset / Normal SL Offset (pts) | 1 / 1 |
| Recovery Entry Offset / Recovery SL Offset (pts) | 1 / 1 |

Two short checks are worth doing once:

- **The start-up check:** run a backtest of a few days with every setting blank. The log shows the start-up check's message and
  there are no trades.
- **It trades:** run a backtest of one month with the values above. The log shows the zone, the orders and what the bot does with
  them, and no "Crashed" line. Trades that end at their own stop-loss or take-profit are not printed in the log; the backtest's
  History tab shows them. On a triple-witching Friday the log says that D68 skipped the day.

With the recovery entry offset equal to the stop offset, the recovery order sits at the same price as the normal trade's stop loss,
so both trigger together (apart from slippage - see known issue 5).

## Safety settings

- **Save State To Disk** keeps the bot's day (orders, levels, carried trades) in a file, so that it can rebuild the day after a
  restart. Read the restart issues below before you rely on it.
- **Keep Open Trade When the Bot Is Stopped**: Off - stopping the bot closes every position and cancels every pending order of the
  chart's symbol. On - it cancels the pending orders but leaves the open positions at the broker under their own stop loss and
  take-profit, and sends an alert. Nothing manages those positions until the bot is started again.
- **Allow Position Carry-Over on Early-Close Days**: On - a trade left open by an early market close runs on the next day (see "The
  idea"). Off - leftovers are closed at the next day's first price.
- **Margin-Aware Sizing Mode**: On (1) checks every order against the free margin before it is sent and makes it smaller if needed.

## Alerts

The bot can send its alerts (start-up problems, missing data, errors, and in live trading a daily health report) by Telegram, ntfy,
Discord and e-mail. Every channel is off until you switch it on and fill in your own token, topic, webhook or addresses; nothing is sent before
that.

- Telegram, ntfy and Discord messages are sent in the background with a time limit for each channel, so they never hold up an
  order. From one minute before the order time until the day's orders are placed, messages wait.
- E-mail uses cTrader's own e-mail function, which runs on the bot's own thread: while an e-mail is sent, the bot waits. If you want
  the fastest reactions, leave e-mail off. (A later version is planned to send e-mail only outside the trading hours.)
- ntfy topic names are public - anyone who knows a topic can read it, so the topic name works like a password. Use a long random
  one (ntfy's web app has a "Generate name" button). The daily health report includes your account number.

## Known issues in release 0.1

These are found by reading the bot's own code and are not yet fixed. Some are still to be confirmed by tests. Each will be fixed in a
later release, and the fixes will be listed in the release notes.

1. **Closes act on the whole symbol.** At the session close, at the safety close shortly after it, at the next day's first price
   after a normal session close, and when the bot is stopped, it closes every position and cancels every pending order of the
   chart's symbol on the account - including other bots' and your own. Run it on an account with no other trading in that symbol.
2. **Restarts during the trading day.** After a start, the bot rebuilds its day from its saved file and the broker, but the first
   price after the start resets the day's stage. Until the next day:
   - if the entry orders were waiting, a fill no longer cancels the other entry order or places the recovery order;
   - if a trade was open, its take-profit no longer cancels the recovery order (it waits until the session close);
   - a start inside the few minutes of the order window, while the day's entry orders are still at the broker (after a crash or a
     power cut), places the day's orders a second time - two normal trades of the same size can open, with one recovery sized for one;
   - a start on a later day than the saved file (the bot was down through the session close) leaves the earlier day's trades and
     orders as they are, and the bot can take them for the new day's own;
   - while a trade is carried from an early-close day, its check stops working.

   Do not restart the bot during the trading day. If it restarts by itself (a crash, a power cut, a computer or VPS restart), check
   its orders and trades by hand at once.
3. **Orders sent again after a refusal lack their take-profit.** When the broker refuses an order for lack of money, the bot sends it
   again with half the lots - a stop order without a take-profit, and a market order without a stop loss and take-profit (its stop
   loss is added within about a minute). When the broker cancels an order it had accepted, the bot sends it again, also without a
   take-profit. Keep enough free margin, or switch on Margin-Aware Sizing.
4. **The day after an early close.** While a trade carried from an early-close day is still open, the next day's steps can act on it:
   the day's fill closes a carried trade in the other direction; the day's take-profit cancels the carried trade's recovery order; a
   recovery that opens later from the carried trade's order is taken for the day's own. If the recovery entry offset is larger than
   the stop offset, a carried trade that is stopped out can lose its recovery when the price turns between the two levels. All of
   this needs *Allow Position Carry-Over on Early-Close Days* on; it is off as the file comes.
5. **Slippage moves the stop loss away from the recovery order** (to be confirmed by a test). The stop loss and take-profit of each
   order are set as distances, which cTrader measures from the actual fill price, while the recovery order is placed at its planned
   price. When an entry fills with slippage, its stop loss moves with the fill, so the stop loss and the recovery order are no longer
   at one price.
6. **The recovery decision reads the broker's trade history.** When the normal trade closes, the bot reads the history to see
   whether it lost. In live trading the history can update a moment late; the bot then decides on old information (rare).
7. **A restart near the order time makes the orders late.** After a start the bot downloads the day's data again before it places
   the orders. Do not restart it from fifteen minutes before the order time until the end of the order window.
8. **Some data downloads make the bot wait.** A few of the D-rules' downloads run on the bot's own thread, and the bot waits while
   one runs (each has a time limit of up to twenty seconds). This is being studied.
9. **Many D-rules need outside data.** They read FRED, Finnhub, Twelve Data, FMP, EODHD, Cboe and other services with your own keys,
   and most of them read it only in live trading. In a backtest such a rule cannot act; it passes the day or alerts.
10. **Dates written into the code.** Prices are rounded to one decimal before 12 February 2024 and to two decimals from that date.
    The "Jan 2 2020" zone settings apply only on 2 January 2020.

## License

MIT - see the `LICENSE` file.
